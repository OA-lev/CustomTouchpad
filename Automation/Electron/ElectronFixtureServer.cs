using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;

namespace CustomTouchpad.Electron;

// Test-only, two loopback origins; no HttpListener reservation or administrator rights.
internal sealed class FixtureServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _root;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly ConcurrentDictionary<int, Task> _clients = new();
    private int _clientId;
    public Uri Origin { get; }
    internal FixtureServer(string root)
    {
        _root = Path.GetFullPath(root); _listener.Start();
        Origin = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        _loop = LoopAsync();
    }
    private async Task LoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                if (_clients.Count >= 16) { client.Dispose(); continue; }
                int id = Interlocked.Increment(ref _clientId);
                var work = ServeAsync(client); _clients[id] = work;
                _ = work.ContinueWith(completed => _clients.TryRemove(id, out var ignored), TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }
    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); deadline.CancelAfter(2000);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                string line = await reader.ReadLineAsync(deadline.Token) ?? "";
                string? header; do { header = await reader.ReadLineAsync(deadline.Token); } while (!string.IsNullOrEmpty(header));
                string path = line.Split(' ').ElementAtOrDefault(1)?.Split('?')[0] ?? "";
                string? file = path switch { "/" or "/index.html" => "index.html", "/frame.html" => "frame.html", _ => null };
                byte[] body = file == null ? Array.Empty<byte>() : await File.ReadAllBytesAsync(Path.Combine(_root, file), deadline.Token);
                string headers = $"HTTP/1.1 {(file == null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), deadline.Token); await stream.WriteAsync(body, deadline.Token);
            }
            catch (IOException) { } // Chromium may cancel speculative/preconnect requests.
            catch (SocketException) { }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }
    }
    public async ValueTask DisposeAsync() { _stop.Cancel(); _listener.Stop(); await _loop; await Task.WhenAll(_clients.Values); _stop.Dispose(); }
}
