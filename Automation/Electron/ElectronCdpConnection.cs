using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad.Electron;

// One bounded connection, one receive loop; events never accumulate in a queue.
internal sealed class CdpConnection : IAsyncDisposable
{
    internal const int MaxMessageBytes = 1_048_576;
    private readonly ClientWebSocket _socket = new();
    private readonly HttpMessageInvoker _handshake = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly SemaphoreSlim _slots = new(32, 32);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _reader;
    private int _next;
    private int _disposed;
    private static readonly JsonSerializerOptions WireJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    internal Action? AfterMutationSentForTest { get; set; }
    internal void AbortForTest() => _socket.Abort();
    private int _droppedOversized;
    private volatile string? _closedReason;
    internal int DroppedOversizedForTest => Volatile.Read(ref _droppedOversized);
    // Unsolicited events (method, sessionId, params). Handlers run on the receive loop and must not block.
    internal event Action<string, string?, JsonElement>? EventReceived;

    internal static void ValidateLoopback(Uri uri, params string[] schemes)
    {
        if (!uri.IsAbsoluteUri) throw new MotorException("CDP uç noktası mutlak bir adres olmalıdır.");
        string host = uri.IdnHost.Trim('[', ']');
        if (!schemes.Contains(uri.Scheme) || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0 || !IPAddress.TryParse(host, out var ip)
            || !(ip.Equals(IPAddress.Loopback) || ip.Equals(IPAddress.IPv6Loopback)))
            throw new MotorException("Yalnız 127.0.0.1 veya ::1 üzerindeki yerel CDP uç noktası kullanılabilir.");
    }

    internal async Task ConnectAsync(Uri uri, CancellationToken token)
    {
        MacroTrace.Info("cdp", "connect.begin", "CDP bağlantısı açılıyor.", new { url = MacroTrace.CleanUrl(uri.ToString()) });
        ValidateLoopback(uri, "ws");
        _socket.Options.Proxy = null;
        await _socket.ConnectAsync(uri, _handshake, token);
        MacroTrace.Info("cdp", "connect.end", "CDP taşıma bağlantısı açıldı.");
        _reader = ReceiveLoopAsync();
    }

    internal async Task<JsonElement> SendAsync(string method, object? parameters = null,
        string? sessionId = null, CancellationToken token = default, Action? beforeSend = null)
    {
        MacroTrace.Stage("cdp:" + method);
        var traceWatch = System.Diagnostics.Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(30_000); token = deadline.Token;
        token.ThrowIfCancellationRequested();
        if (_disposed != 0 || _socket.State != WebSocketState.Open)
            throw new MotorException("CDP bağlantısı kapalı." + (_closedReason is { } why ? " Neden: " + why : ""));
        int id = Interlocked.Increment(ref _next);
        var message = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters ?? new { }, sessionId }, WireJson);
        if (message.Length > MaxMessageBytes) throw new MotorException("CDP mesaj boyutu sınırı aşıldı.");
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Public operations are serialized; this cap is a second transport boundary.
        if (!_slots.Wait(0)) throw new MotorException("CDP komut kuyruğu dolu.");
        if (!_pending.TryAdd(id, completion)) { _slots.Release(); throw new MotorException("CDP komut kimliği çakıştı."); }
        try
        {
            await _send.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if (_socket.State != WebSocketState.Open) throw new MotorException("CDP bağlantısı koptu.");
                beforeSend?.Invoke();
                // Never hand a caller token to the socket: ClientWebSocket aborts the whole shared connection when a token
                // cancels an in-flight send. Cancellation is checked just above; a loopback frame write is short.
                await _socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None);
                if (beforeSend != null) AfterMutationSentForTest?.Invoke();
            }
            finally { _send.Release(); }
            return await completion.Task.WaitAsync(token);
        }
        catch (Exception ex) {
            MacroTrace.Error("cdp", ex is OperationCanceledException ? "command.timeout-or-cancel" : "command.fail", "CDP komutu tamamlanamadı.",
                new { method, code = ex.Data["trace.code"], reason = ex.Data["trace.message"], elapsedMs = traceWatch.ElapsedMilliseconds }, ex);
            throw;
        }
        finally { _pending.TryRemove(id, out _); _slots.Release(); }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[16_384];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using var stream = new MemoryStream();
                ValueWebSocketReceiveResult part;
                byte[]? oversizedHead = null;
                do
                {
                    part = await _socket.ReceiveAsync(buffer.AsMemory(), _stop.Token);
                    if (part.MessageType == WebSocketMessageType.Close) throw new MotorException("CDP WebSocket bağlantısı kapandı.");
                    if (part.MessageType != WebSocketMessageType.Text) throw new MotorException("Beklenmeyen CDP mesajı.");
                    // Over the limit: keep only the head (to identify a command id) and drain the rest without storing it.
                    // Framing stays intact, so one oversized message never kills the connection (audit: 53/65 flaky run —
                    // a DOM.setChildNodes event for a 10001-child tree used to abort every later command).
                    if (oversizedHead == null && stream.Length + part.Count > MaxMessageBytes)
                    { stream.Write(buffer, 0, Math.Min(part.Count, 64)); oversizedHead = stream.ToArray()[..(int)Math.Min(stream.Length, 64)]; stream.SetLength(0); continue; }
                    if (oversizedHead == null) stream.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);
                if (oversizedHead != null) { Interlocked.Increment(ref _droppedOversized); FailIfResponse(oversizedHead, "CDP yanıt boyutu sınırı aşıldı."); continue; }
                JsonDocument json;
                try { json = JsonDocument.Parse(stream.ToArray(), new JsonDocumentOptions { MaxDepth = 64 }); }
                catch (JsonException) { FailIfResponse(stream.ToArray()[..(int)Math.Min(stream.Length, 64)], "CDP yanıtı çözümlenemedi (derinlik/biçim sınırı)."); continue; }
                using var parsed = json;
                if (!json.RootElement.TryGetProperty("id", out var id))
                {
                    if (EventReceived is { } handler && json.RootElement.TryGetProperty("method", out var method))
                    {
                        string? session = json.RootElement.TryGetProperty("sessionId", out var sid) ? sid.GetString() : null;
                        var parameters = json.RootElement.TryGetProperty("params", out var p) ? p.Clone() : default;
                        try { handler(method.GetString()!, session, parameters); } catch (Exception ex) { MacroTrace.Warn("cdp", "event-handler.fail", "CDP olay işleyicisi hata verdi; döngü sürüyor.", new { method = method.GetString() }, ex); }
                    }
                    continue;
                }
                if (!_pending.TryGetValue(id.GetInt32(), out var promise)) continue;
                if (json.RootElement.TryGetProperty("error", out var error)) {
                    var failure = new MotorException("CDP komutu reddedildi: " + error.ToString());
                    try { failure.Data["trace.code"] = error.TryGetProperty("code", out var code) ? code.ToString() : "";
                    failure.Data["trace.message"] = error.TryGetProperty("message", out var message) ? MacroTrace.Safe(message.GetString()) : ""; } catch { }
                    promise.TrySetException(failure);
                }
                else promise.TrySetResult(json.RootElement.GetProperty("result").Clone());
            }
        }
        catch (Exception ex)
        {
            MacroTrace.Warn("cdp", "receive.fail", "CDP okuma döngüsü kapandı.", error: ex);
            _closedReason ??= ex.GetType().Name + ": " + ex.Message;
            foreach (var item in _pending.Values) item.TrySetException(new MotorException("CDP bağlantısı okunamadı: " + ex.Message));
            _socket.Abort();
        }
    }

    // A dropped message is an event (ignored) unless its head proves it is the response to a pending command,
    // in which case only that command fails. Chromium writes responses as {"id":N,...} and events as {"method":...}.
    private void FailIfResponse(byte[] head, string reason)
    {
        var match = System.Text.RegularExpressions.Regex.Match(System.Text.Encoding.UTF8.GetString(head), "^\\s*\\{\\s*\"id\"\\s*:\\s*(\\d{1,9})");
        if (match.Success && _pending.TryGetValue(int.Parse(match.Groups[1].Value), out var promise))
            promise.TrySetException(new MotorException(reason));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel(); _socket.Abort();
        if (_reader != null) await _reader;
        _socket.Dispose(); _handshake.Dispose(); _stop.Dispose();
    }
}
