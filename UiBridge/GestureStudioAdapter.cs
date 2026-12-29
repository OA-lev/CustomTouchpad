#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace CustomTouchpad;

internal sealed class GestureStudioAdapter
{
    private static bool _trainingHooked;
    private static readonly object HookLock = new();

    private readonly Func<JsonVeriModeli> _settingsFactory;
    private readonly Func<ProfileStore> _storeFactory;
    private readonly Func<WindowsMacroService> _serviceFactory;
    private readonly Func<CanvasForm?> _canvasFactory;

    public GestureStudioAdapter(
        Func<JsonVeriModeli>? settingsFactory = null,
        Func<ProfileStore>? storeFactory = null,
        Func<WindowsMacroService>? serviceFactory = null,
        Func<CanvasForm?>? canvasFactory = null)
    {
        _settingsFactory = settingsFactory ?? AyarlarYoneticisi.KopyaAl;
        _storeFactory = storeFactory ?? (() => WindowsMacroRuntime.Profile);
        _serviceFactory = serviceFactory ?? (() => WindowsMacroRuntime.Service);
        _canvasFactory = canvasFactory ?? (() => Program.Tuval);

        lock (HookLock)
        {
            if (!_trainingHooked)
            {
                _trainingHooked = true;
                CanvasForm.TrainingStateChanged += OnTrainingStateChanged;
            }
        }
    }

    private static void OnTrainingStateChanged(TrainingStateSnapshot snapshot)
    {
        Program.SettingsHost?.PostEvent("training.updated", ToTrainingDto(snapshot));
        if (snapshot.Finished)
            Program.SettingsHost?.NotifyStateChanged();
    }

    public object BuildSnapshot()
    {
        var model = _settingsFactory();
        var bindingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            var store = _storeFactory();
            var service = _serviceFactory();
            if (service.LoadError == null)
                store.Synchronize(model, service.AutomationDefinitions);
            var doc = store.Snapshot();
            var namesById = doc.Gestures.ToDictionary(g => g.Id, g => g.Name, StringComparer.Ordinal);
            foreach (var b in doc.Bindings)
            {
                if (b.TriggerRef.Kind == TriggerKind.Gesture && namesById.TryGetValue(b.TriggerRef.GestureId, out var gName))
                {
                    bindingCounts[gName] = bindingCounts.TryGetValue(gName, out int prev) ? prev + 1 : 1;
                }
            }
        }
        catch
        {
            // Profil göçü veya disk hatası olsa bile jest listesi gösterilmeye devam edilir.
        }

        var items = model.ozel_sablonlar
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                bool oriented = model.jest_profilleri.TryGetValue(kv.Key, out var profile) && profile.yon_duyarli;
                bindingCounts.TryGetValue(kv.Key, out int count);
                return new
                {
                    name = kv.Key,
                    orientationSensitive = oriented,
                    bindingCount = count,
                    points = (kv.Value ?? new List<PointF2D>()).Select(p => new { x = p.X, y = p.Y, id = p.ID }).ToArray()
                };
            })
            .ToArray();

        var canvas = _canvasFactory();
        var training = canvas != null && !canvas.IsDisposed
            ? ToTrainingDto(canvas.GetTrainingSnapshot())
            : EmptyTrainingDto();

        return new
        {
            gestures = items,
            training
        };
    }

    public Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        return method switch
        {
            "gesture.list" => Task.FromResult<object?>(BuildSnapshot()),
            "gesture.startTraining" => StartTrainingAsync(payload),
            "gesture.cancelTraining" => CancelTrainingAsync(),
            "gesture.confirmFirst" => ConfirmFirstAsync(),
            "gesture.retryFirst" => RetryFirstAsync(),
            "gesture.confirmConflict" => ConfirmConflictAsync(),
            "gesture.discardConflict" => DiscardConflictAsync(),
            "gesture.rename" => RenameAsync(payload),
            "gesture.delete" => DeleteAsync(payload),
            _ => throw new InvalidOperationException("Bilinmeyen jest metodu: " + method)
        };
    }

    private Task<object?> StartTrainingAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Training details are required.");
        string rawName = (GetString(obj, "name") ?? "").Trim().ToUpperInvariant();
        if (rawName.Length is < 1 or > 128)
            throw new InvalidOperationException("Enter a valid gesture name (1–128 characters).");

        bool oriented = !(obj.TryGetProperty("orientationSensitive", out var oEl) && oEl.ValueKind == JsonValueKind.False);
        bool retrain = obj.TryGetProperty("retrain", out var rEl) && rEl.ValueKind == JsonValueKind.True;

        var settings = _settingsFactory();
        if (!retrain && settings.ozel_sablonlar.ContainsKey(rawName))
            throw new InvalidOperationException("This name is already taken; choose another name or use 'Retrain'.");

        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.EgitimModunuBaslat(rawName, oriented));
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> CancelTrainingAsync()
    {
        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.EgitimiIptalEt());
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> ConfirmFirstAsync()
    {
        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.IlkCizimiOnayla());
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> RetryFirstAsync()
    {
        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.IlkCizimiTekrarCiz());
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> ConfirmConflictAsync()
    {
        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.CakismayaRagmenKaydet());
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> DiscardConflictAsync()
    {
        var canvas = RequireCanvas();
        RunOnCanvasThread(canvas, () => canvas.CakismaliKaydiReddet());
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> RenameAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Rename details are required.");
        string oldName = (GetString(obj, "oldName") ?? "").Trim();
        string newName = (GetString(obj, "newName") ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(oldName))
            throw new InvalidOperationException("Current gesture name is missing.");
        if (newName.Length is < 1 or > 128)
            throw new InvalidOperationException("Enter a valid gesture name (1–128 characters).");
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
            return Task.FromResult<object?>(BuildSnapshot());

        var settings = _settingsFactory();
        if (!settings.ozel_sablonlar.ContainsKey(oldName))
            throw new InvalidOperationException("Gesture to rename was not found.");
        if (settings.ozel_sablonlar.ContainsKey(newName))
            throw new InvalidOperationException("This name is already used by another gesture.");

        var store = _storeFactory();
        var service = _serviceFactory();
        store.Synchronize(settings, service.AutomationDefinitions);
        var gesture = store.Snapshot().Gestures.SingleOrDefault(g => string.Equals(g.Name, oldName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Gesture not found in profile; reload Settings.");

        store.RenameGesture(gesture.Id, newName);
        var result = AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            if (!model.ozel_sablonlar.TryGetValue(oldName, out var pts))
                throw new InvalidOperationException("Gesture template not found in settings.");
            model.ozel_sablonlar[newName] = pts;
            model.ozel_sablonlar.Remove(oldName);
            if (model.jest_profilleri.Remove(oldName, out var profile))
                model.jest_profilleri[newName] = profile;
        });

        if (!result.Basarili)
        {
            try { store.RenameGesture(gesture.Id, oldName); } catch { }
            throw new InvalidOperationException(result.Hata ?? "Could not save gesture name.");
        }

        try { _canvasFactory()?.SablonlariYenidenYukle(); } catch { }
        Program.SetStatus("Gesture renamed; its ID and bindings were preserved.");
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private Task<object?> DeleteAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Gesture name to delete is required.");
        string name = (GetString(obj, "name") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Select a gesture to delete.");

        var result = AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            model.ozel_sablonlar.Remove(name);
            model.jest_profilleri?.Remove(name);
        });
        if (!result.Basarili)
            throw new InvalidOperationException(result.Hata ?? "Jest silinemedi.");

        try { _canvasFactory()?.SablonlariYenidenYukle(); } catch { }
        Program.RefreshClickGuard();
        Program.SetStatus("Jest silindi.");
        return Task.FromResult<object?>(BuildSnapshot());
    }

    private CanvasForm RequireCanvas()
    {
        var canvas = _canvasFactory();
        if (canvas == null || canvas.IsDisposed)
            throw new InvalidOperationException("Touchpad input canvas is not ready.");
        return canvas;
    }

    private static void RunOnCanvasThread(CanvasForm canvas, Action action)
    {
        if (canvas.IsHandleCreated && canvas.InvokeRequired)
            canvas.Invoke(action);
        else
            action();
    }

    internal static object ToTrainingDto(TrainingStateSnapshot s) => new
    {
        active = s.Active,
        gestureName = s.GestureName,
        orientationSensitive = s.OrientationSensitive,
        stage = s.Stage,
        acceptedCount = s.AcceptedCount,
        message = s.Message,
        finished = s.Finished,
        awaitingFirstConfirm = s.AwaitingFirstConfirm,
        awaitingConflictConfirm = s.AwaitingConflictConfirm,
        conflictGestureName = s.ConflictGestureName,
        conflictScore = s.ConflictScore,
        firstDrawingPoints = (s.FirstDrawing ?? Array.Empty<PointF2D>()).Select(p => new { x = p.X, y = p.Y, id = p.ID }).ToArray()
    };

    private static object EmptyTrainingDto() => new
    {
        active = false,
        gestureName = "",
        orientationSensitive = false,
        stage = "Idle",
        acceptedCount = 0,
        message = "",
        finished = false,
        awaitingFirstConfirm = false,
        awaitingConflictConfirm = false,
        conflictGestureName = (string?)null,
        conflictScore = 0f,
        firstDrawingPoints = Array.Empty<object>()
    };

    private static JsonElement RequireObject(JsonElement? payload, string message)
    {
        if (!payload.HasValue || payload.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(message);
        return payload.Value;
    }

    private static string? GetString(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
