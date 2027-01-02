#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed partial class MacroEditorAdapter
{
    private readonly Func<WindowsMacroService> _serviceFactory;
    private readonly Func<ProfileStore> _storeFactory;
    private readonly Action<string, object> _emitEvent;
    private readonly WindowsDraft _draft = new();
    private readonly object _pickerGate = new();
    private AltGrWindowPicker? _picker;
    private bool _pickerActive;
    private string _pickerMode = "element";
    private int _pickerInsertion;
    private int? _pickerReplace;
    private bool _dirtyAfterMutation;
    private WindowsInspection? _hoverInspection;
    private WindowsInspection? _menuHoverInspection;
    private int _hoverLayerIndex;
    private Point _hoverLayerPoint;
    private Point? _frozenPoint;
    private IntPtr _frozenWindow;
    private WindowsInspection? _frozenInspection;
    private RontgenLayerPopupForm? _rontgenPopup;
    private CancellationTokenSource? _hoverOperation;
    private long _hoverTime;
    private (WindowsWindowTarget Target, WindowsElementInfo Candidate, string Mode, int Insertion, string Label, int Ordinal)? _pendingAmbiguousPick;
    internal sealed record StepTrialState(
        bool Ok,
        WindowsActionMethod UsedMethod,
        string UsedMethodLabel,
        IReadOnlyList<WindowsActionMethod> TriedMethods,
        IReadOnlyList<WindowsActionMethod> CandidateMethods,
        string Message);

    private bool _isPickingElement;
    private int? _applyingStepIndex;
    private readonly Dictionary<int, StepTrialState> _stepTrials = new();
    private readonly RepeatedPickTracker _pickTracker = new();
    private string? _pickerStatusText;
    private bool _pickerStatusError;
    private string? _pendingCapturedTemplateId;
    private string? _pendingCapturedTemplateName;
    private CapturedFrame? _pendingCapturedFrame;
    private System.Drawing.Rectangle _pendingCapturedRect;

    private void ClearPendingCapturedArea()
    {
        _pendingCapturedTemplateId = null;
        _pendingCapturedTemplateName = null;
        _pendingCapturedFrame = null;
        _pendingCapturedRect = System.Drawing.Rectangle.Empty;
    }
    private ContextCondition _draftScope = new(ContextKind.Global);
    private bool _draftScopeDirty;
    private bool _draftScopeApplyToBindings;
    private (AutomationTechnology Tech, string Id)? _draftOrigin;

    public MacroEditorAdapter(
        Func<WindowsMacroService>? serviceFactory = null,
        Func<ProfileStore>? storeFactory = null,
        Action<string, object>? eventSink = null)
    {
        _serviceFactory = serviceFactory ?? (() => WindowsMacroRuntime.Service);
        _storeFactory = storeFactory ?? (() => WindowsMacroRuntime.Profile);
        _emitEvent = eventSink ?? ((ev, data) => Program.SettingsHost?.PostEvent(ev, data));
    }

    public async Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        var body = payload ?? default;
        return method switch
        {
            "macro.list" => BuildListSnapshot(),
            "macro.getCatalog" => BuildCatalogDto(),
            "macro.getDraft" => BuildDraftDto(),
            "macro.newDraft" => NewDraft(),
            "macro.openDraft" => OpenDraft(body),
            "macro.previewShowcase" => PreviewShowcaseExample(body),
            "macro.loadShowcase" => LoadShowcaseExample(body),
            "macro.saveDraft" => await SaveDraftAsync(),
            "macro.delete" => DeleteMacro(body),
            "macro.runDraft" => await RunAsync(body),
            "macro.mutateDraft" => await MutateDraftAsync(body),
            _ => throw new InvalidOperationException("Unknown macro method: " + method)
        };
    }

    private static string TechnologyLabel(AutomationTechnology tech) => tech switch
    {
        AutomationTechnology.Windows => "Windows UI",
        AutomationTechnology.Electron => "Electron",
        AutomationTechnology.System => "System",
        _ => tech.ToString()
    };

    private static string RequireString(JsonElement payload, string name)
        => GetString(payload, name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Missing required field: {name}");

    private static string? GetString(JsonElement payload, string name)
        => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int GetInt(JsonElement payload, string name, int fallback = 0)
        => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number
            ? prop.GetInt32()
            : fallback;

    private static void RunOnUiThread(Action action)
    {
        Control? anchor = Application.OpenForms.Cast<Control?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        if (anchor != null && anchor.InvokeRequired)
        {
            anchor.BeginInvoke(action);
            return;
        }
        action();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);

}
