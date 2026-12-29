#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed class SliderAdapter
{
    private readonly Func<SliderTargetStore> _storeFactory;
    private readonly Func<ImageTemplateStore> _templateStoreFactory;
    private readonly Func<SliderExecutionEngine> _engineFactory;

    public SliderAdapter(
        Func<SliderTargetStore>? storeFactory = null,
        Func<ImageTemplateStore>? templateStoreFactory = null,
        Func<SliderExecutionEngine>? engineFactory = null)
    {
        _storeFactory = storeFactory ?? SliderTargetStore.DefaultStore;
        _templateStoreFactory = templateStoreFactory ?? (() => ImageMacroEngine.Current.GetStore());
        _engineFactory = engineFactory ?? (() => SliderExecutionEngine.Current);
    }

    public async Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        return method switch
        {
            "slider.list" => BuildListPayload(),
            "slider.capture" => await CaptureAsync(payload),
            "slider.delete" => Delete(payload),
            "slider.test" => await TestAsync(payload),
            "slider.assignEdge" => AssignEdge(payload),
            _ => throw new InvalidOperationException($"Unknown slider command: {method}")
        };
    }

    public object BuildListPayload()
    {
        var sliders = _storeFactory().List().Select(ToDto).ToArray();
        var edges = AyarlarYoneticisi.AktifAyarlar.kenar_cubuklari != null
            ? new Dictionary<string, string>(AyarlarYoneticisi.AktifAyarlar.kenar_cubuklari, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new { sliders, edgeAssignments = edges };
    }

    internal static object ToDto(SliderTargetSpec s) => new
    {
        id = s.Id,
        name = s.Name,
        processName = s.ProcessName,
        orientation = s.Orientation.ToString(),
        preferredBackend = s.PreferredBackend.ToString(),
        hasUia = s.Uia != null,
        hasVisualAnchor = s.VisualTrack != null,
        hasWakeHint = s.HoverWake != null,
        uiaWriteVerified = s.UiaWriteVerified,
        uiaWriteBroken = s.UiaWriteBroken
    };

    private async Task<object?> CaptureAsync(JsonElement? payload)
    {
        string? defaultName = null;
        string? assignEdge = null;
        if (payload is { ValueKind: JsonValueKind.Object } obj)
        {
            if (obj.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                defaultName = n.GetString();
            if (obj.TryGetProperty("assignEdge", out var e) && e.ValueKind == JsonValueKind.String)
                assignEdge = e.GetString();
        }

        await RunOnUiThreadAsync(() =>
        {
            Program.SettingsHost?.SuspendForElementPicker(true);
            PickerMiniHudForm.UpdateSimple(
                "Select window for slider capture",
                "Switch to the target app (Alt+Tab) and Ctrl+Click (or AltGr+Click) its window · Esc: Cancel");
            return true;
        });
        try
        {
            Form? anchor = Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
            IntPtr? pickedHwnd = await ImageTemplateAdapter.PickWindowWithAltGrAsync(
                anchor,
                "Switch to the target app and Ctrl+Click (or AltGr+Click) its window; Esc to cancel.");
            if (pickedHwnd is not { } targetHwnd || targetHwnd == IntPtr.Zero)
            {
                return new
                {
                    cancelled = true,
                    slider = (object?)null,
                    sliders = _storeFactory().List().Select(ToDto).ToArray()
                };
            }

            await Task.Delay(60);
            var captureResult = await RunOnUiThreadAsync(() =>
                FreezeCaptureOverlayForm.CaptureSliderTrack(
                    ImageMacroEngine.Current.CaptureProvider,
                    targetHwnd,
                    string.IsNullOrWhiteSpace(defaultName) ? "Slider" : defaultName.Trim(),
                    owner: null));

            if (captureResult == null)
            {
                return new
                {
                    cancelled = true,
                    slider = (object?)null,
                    sliders = _storeFactory().List().Select(ToDto).ToArray()
                };
            }

            var spec = SliderAnchorExtractor.BuildSpecFromCapture(captureResult, _templateStoreFactory(), probeUia: true);
            var saved = _storeFactory().Save(spec);

            if (!string.IsNullOrWhiteSpace(assignEdge) && assignEdge is "Left" or "Right" or "Top" or "Bottom")
                SaveEdgeAssignment(assignEdge, saved.Id);

            return new
            {
                cancelled = false,
                slider = ToDto(saved),
                sliders = _storeFactory().List().Select(ToDto).ToArray(),
                edgeAssignments = AyarlarYoneticisi.AktifAyarlar.kenar_cubuklari ?? new Dictionary<string, string>()
            };
        }
        finally
        {
            await RunOnUiThreadAsync(() =>
            {
                PickerMiniHudForm.CurrentForm?.Hide();
                Program.SettingsHost?.SuspendForElementPicker(false);
                return true;
            });
        }
    }

    private object Delete(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty("id", out var idEl)
            || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Slider ID to delete is required.");

        string id = idEl.GetString() ?? "";
        bool deleted = _storeFactory().Delete(id);
        if (deleted)
        {
            AyarlarYoneticisi.GuncelleVeKaydet(model =>
            {
                if (model.kenar_cubuklari == null) return;
                var keysToRemove = model.kenar_cubuklari
                    .Where(kv => string.Equals(kv.Value, id, StringComparison.Ordinal))
                    .Select(kv => kv.Key)
                    .ToArray();
                if (keysToRemove.Length == 0) return;
                foreach (var k in keysToRemove) model.kenar_cubuklari.Remove(k);
                if (model.kenar_cubuklari.Count == 0) model.kenar_cubuklari = null;
            });
        }
        return new
        {
            deleted,
            sliders = _storeFactory().List().Select(ToDto).ToArray(),
            edgeAssignments = AyarlarYoneticisi.AktifAyarlar.kenar_cubuklari ?? new Dictionary<string, string>()
        };
    }

    private async Task<object?> TestAsync(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty("id", out var idEl)
            || idEl.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Slider ID to test is required.");

        string id = idEl.GetString() ?? "";
        double percent = 50.0;
        if (obj.TryGetProperty("percent", out var pEl) && pEl.ValueKind == JsonValueKind.Number && pEl.TryGetDouble(out double p))
            percent = Math.Clamp(p, 0.0, 100.0);

        var spec = _storeFactory().Get(id) ?? throw new InvalidOperationException("Slider not found.");
        var res = await _engineFactory().ExecuteAsync(spec, SliderActionMode.SetAbsolute, percent, restoreCursor: true, allowBlindFallback: false, CancellationToken.None);
        return new
        {
            ok = res.Success,
            message = res.Message,
            appliedPercent = res.AppliedPercent,
            usedPhysicalInput = res.UsedPhysicalInput,
            uiaWriteMarkedBroken = res.UiaWriteMarkedBroken
        };
    }

    private object AssignEdge(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } obj)
            throw new InvalidOperationException("Kenar atama verisi bekleniyor.");
        string edge = obj.TryGetProperty("edge", out var eEl) && eEl.ValueKind == JsonValueKind.String ? eEl.GetString() ?? "" : "";
        if (edge is not ("Left" or "Right" or "Top" or "Bottom"))
            throw new InvalidOperationException("Invalid edge name.");
        string sliderId = obj.TryGetProperty("sliderId", out var sEl) && sEl.ValueKind == JsonValueKind.String ? sEl.GetString() ?? "auto" : "auto";
        if (string.IsNullOrWhiteSpace(sliderId)) sliderId = "auto";
        SaveEdgeAssignment(edge, sliderId);
        return new
        {
            edge,
            sliderId,
            edgeAssignments = AyarlarYoneticisi.AktifAyarlar.kenar_cubuklari ?? new Dictionary<string, string>()
        };
    }

    private static void SaveEdgeAssignment(string edge, string sliderId)
    {
        AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            model.kenar_cubuklari ??= new Dictionary<string, string>(StringComparer.Ordinal);
            model.kenar_cubuklari[edge] = sliderId;
        });
        Program.SettingsHost?.NotifyStateChanged();
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static Task<T> RunOnUiThreadAsync<T>(Func<T> action)
    {
        var tuval = Program.Tuval;
        if (tuval == null || tuval.IsDisposed || !tuval.IsHandleCreated || !tuval.InvokeRequired)
            return Task.FromResult(action());
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        tuval.BeginInvoke(() =>
        {
            try { tcs.SetResult(action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
