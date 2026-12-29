using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using UIA = Interop.UIAutomationClient;

namespace CustomTouchpad;

internal readonly record struct CachedUiaSnapshot(
    int ProcessId,
    int ControlTypeId,
    string ControlType,
    string Name,
    string AutomationId,
    string ClassName,
    string FrameworkId,
    Rectangle Bounds,
    bool IsOffscreen,
    string AriaRole,
    string AriaProperties,
    string HelpText,
    string FullDescription,
    int LandmarkType,
    string RuntimeId)
{
    public bool HasCoreIdentity => ProcessId > 0 && ControlTypeId != 0 && ControlType.Length > 0;
}

internal readonly record struct CachedUiaCandidate(AutomationElement Element, CachedUiaSnapshot Snapshot, bool HasCachedSnapshot);

internal readonly record struct AriaMetadata(
    string? AriaRole,
    string? AriaProperties,
    string? HelpText,
    string? FullDescription,
    int? LandmarkType);

/// <summary>
/// Tek-IPC toplu önbellekli UIA3 (IUIAutomation6) tarayıcısı.
/// COM kuralları (AR-GE PoC doğrulamalı):
/// 1) IUIAutomationCacheRequest.TreeScope içine asla TreeScope_Parent eklenmez (ArgumentException).
/// 2) Toplu salt-okuma taramalarında AutomationElementMode_None; canlı eylem/ebeveyn yürüyüşünde Mode_Full kullanılır.
/// </summary>
internal static class FastUia3Scanner
{
    internal const int PropRuntimeId = 30000;
    internal const int PropBoundingRectangle = 30001;
    internal const int PropProcessId = 30002;
    internal const int PropControlType = 30003;
    internal const int PropName = 30005;
    internal const int PropAutomationId = 30011;
    internal const int PropClassName = 30012;
    internal const int PropHelpText = 30013;
    internal const int PropIsPassword = 30019;
    internal const int PropIsOffscreen = 30022;
    internal const int PropFrameworkId = 30024;
    internal const int PropAriaRole = 30101;
    internal const int PropAriaProperties = 30102;
    internal const int PropLandmarkType = 30157;
    internal const int PropFullDescription = 30159;

    private static readonly int[] FullSnapshotProps =
    {
        PropRuntimeId, PropBoundingRectangle, PropProcessId, PropControlType,
        PropName, PropAutomationId, PropClassName, PropHelpText,
        PropIsOffscreen, PropFrameworkId, PropAriaRole, PropAriaProperties,
        PropLandmarkType, PropFullDescription
    };

    private static readonly int[] LightGear1Props =
    {
        PropRuntimeId, PropBoundingRectangle, PropProcessId, PropControlType,
        PropName, PropAutomationId, PropClassName, PropIsOffscreen, PropFrameworkId
    };

    private static readonly Dictionary<int, string> IdToControlTypeName = new()
    {
        [50000] = "Button",
        [50001] = "Calendar",
        [50002] = "CheckBox",
        [50003] = "ComboBox",
        [50004] = "Edit",
        [50005] = "Hyperlink",
        [50006] = "Image",
        [50007] = "ListItem",
        [50008] = "List",
        [50009] = "Menu",
        [50010] = "MenuBar",
        [50011] = "MenuItem",
        [50012] = "ProgressBar",
        [50013] = "RadioButton",
        [50014] = "ScrollBar",
        [50015] = "Slider",
        [50016] = "Spinner",
        [50017] = "StatusBar",
        [50018] = "Tab",
        [50019] = "TabItem",
        [50020] = "Text",
        [50021] = "ToolBar",
        [50022] = "ToolTip",
        [50023] = "Tree",
        [50024] = "TreeItem",
        [50025] = "Custom",
        [50026] = "Group",
        [50027] = "Thumb",
        [50028] = "DataGrid",
        [50029] = "DataItem",
        [50030] = "Document",
        [50031] = "SplitButton",
        [50032] = "Window",
        [50033] = "Pane",
        [50034] = "Header",
        [50035] = "HeaderItem",
        [50036] = "Table",
        [50037] = "TitleBar",
        [50038] = "Separator",
        [50039] = "SemanticZoom",
        [50040] = "AppBar"
    };

    private static readonly Dictionary<string, int> ControlTypeNameToId = BuildReverseMap();

    private static Dictionary<string, int> BuildReverseMap()
    {
        var map = new Dictionary<string, int>(IdToControlTypeName.Count, StringComparer.Ordinal);
        foreach (var kv in IdToControlTypeName) map[kv.Value] = kv.Key;
        return map;
    }

    internal static string ControlTypeName(int controlTypeId)
        => IdToControlTypeName.TryGetValue(controlTypeId, out var name) ? name : "";

    internal static bool TryGetControlTypeId(string controlTypeName, out int controlTypeId)
        => ControlTypeNameToId.TryGetValue(controlTypeName, out controlTypeId);

    internal static void ConfigureTimeouts(UIA3Automation automation, uint connectionMs = 1000, uint transactionMs = 3000)
    {
        if (automation.NativeAutomation is UIA.IUIAutomation6 uia6)
        {
            uia6.ConnectionTimeout = connectionMs;
            uia6.TransactionTimeout = transactionMs;
        }
    }

    /// <summary>
    /// Toplu salt-okuma taraması (AutomationElementMode_None — canlı COM vekili oluşturmaz).
    /// </summary>
    internal static IReadOnlyList<CachedUiaSnapshot> FindSnapshotsOnly(
        UIA3Automation automation,
        UIA.IUIAutomationElement scopeRoot,
        int controlTypeId,
        bool filterOffscreen,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var uia = automation.NativeAutomation;
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UIA.TreeScope.TreeScope_Element; // TreeScope_Parent GEÇERSİZDİR!
        cache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_None;
        foreach (int pid in FullSnapshotProps) cache.AddProperty(pid);

        UIA.IUIAutomationCondition cond = uia.CreatePropertyCondition(PropControlType, controlTypeId);
        if (filterOffscreen)
            cond = uia.CreateAndCondition(cond, uia.CreatePropertyCondition(PropIsOffscreen, false));

        var arr = scopeRoot.FindAllBuildCache(UIA.TreeScope.TreeScope_Subtree, cond, cache);
        token.ThrowIfCancellationRequested();
        int count = arr?.Length ?? 0;
        var list = new List<CachedUiaSnapshot>(count);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            list.Add(ReadSnapshot(arr!.GetElement(i)));
        }
        return list;
    }

    /// <summary>
    /// Tek COM IPC ile alt ağaçtaki tüm adayları önbellekli özellikleriyle birlikte döner.
    /// </summary>
    internal static IReadOnlyList<CachedUiaCandidate> FindAllCached(
        UIA3Automation automation,
        AutomationElement root,
        WindowsScopedSearch.Query query,
        bool filterOffscreen,
        bool lightweightCache,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var nativeRoot = (root.FrameworkAutomationElement as UIA3FrameworkAutomationElement)?.NativeElement;
        if (nativeRoot == null)
        {
            var fallback = FindViaFlaUi(automation, root, query, token);
            var wrapped = new List<CachedUiaCandidate>(fallback.Count);
            foreach (var el in fallback) wrapped.Add(new CachedUiaCandidate(el, default, false));
            return wrapped;
        }

        var uia = automation.NativeAutomation;
        UIA.IUIAutomationCondition cond = BuildNativeCondition(uia, root, query, filterOffscreen);
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UIA.TreeScope.TreeScope_Element; // TreeScope_Parent GEÇERSİZDİR!
        cache.AutomationElementMode = UIA.AutomationElementMode.AutomationElementMode_Full;
        foreach (int pid in lightweightCache ? LightGear1Props : FullSnapshotProps)
            cache.AddProperty(pid);

        var arr = nativeRoot.FindAllBuildCache(UIA.TreeScope.TreeScope_Subtree, cond, cache);
        token.ThrowIfCancellationRequested();
        int count = arr?.Length ?? 0;
        var results = new List<CachedUiaCandidate>(count);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var nativeEl = arr!.GetElement(i);
            var snap = ReadSnapshot(nativeEl);
            var wrappedEl = automation.WrapNativeElement(nativeEl);
            results.Add(new CachedUiaCandidate(wrappedEl, snap, true));
        }
        return results;
    }

    internal static CachedUiaSnapshot ReadSnapshot(UIA.IUIAutomationElement el)
    {
        int pid = SafeCached(el, PropProcessId) is int p ? p : 0;
        int ctId = SafeCached(el, PropControlType) is int ct ? ct : 0;
        string name = SafeCached(el, PropName) as string ?? "";
        string aid = SafeCached(el, PropAutomationId) as string ?? "";
        string cls = SafeCached(el, PropClassName) as string ?? "";
        string fw = SafeCached(el, PropFrameworkId) as string ?? "";
        bool offscreen = SafeCached(el, PropIsOffscreen) is bool off && off;
        string ariaRole = SafeCached(el, PropAriaRole) as string ?? "";
        string ariaProps = SafeCached(el, PropAriaProperties) as string ?? "";
        string helpText = SafeCached(el, PropHelpText) as string ?? "";
        string fullDesc = SafeCached(el, PropFullDescription) as string ?? "";
        int landmark = SafeCached(el, PropLandmarkType) is int lm ? lm : 0;
        string runtimeId = SafeCached(el, PropRuntimeId) is int[] rid && rid.Length > 0 ? string.Join(".", rid) : "";
        var bounds = SafeCached(el, PropBoundingRectangle) is double[] r && r.Length == 4
            ? new Rectangle((int)Math.Round(r[0]), (int)Math.Round(r[1]),
                Math.Max(0, (int)Math.Round(r[2])), Math.Max(0, (int)Math.Round(r[3])))
            : Rectangle.Empty;

        return new CachedUiaSnapshot(
            pid, ctId, ControlTypeName(ctId), name, aid, cls, fw, bounds,
            offscreen, ariaRole, ariaProps, helpText, fullDesc, landmark, runtimeId);
    }

    /// <summary>
    /// Bellek-içi (0 COM IPC) ön eleme. Okunamayan/eksik anlık görüntüler asla sessizce elenmez (true döner),
    /// böylece WindowsObservation.Classify "Possible" ikiz korumasını sürdürür.
    /// </summary>
    internal static bool PassesFastPrefilter(WindowsElementSelector selector, int scopeProcessId, in CachedUiaSnapshot snap)
    {
        if (!snap.HasCoreIdentity) return true;
        if (snap.ProcessId != scopeProcessId) return false;
        if (selector.ControlType.Length > 0 && !string.Equals(snap.ControlType, selector.ControlType, StringComparison.Ordinal))
            return false;

        bool stableId = selector.AutomationId.Length > 0
            && (!WindowsSelectorMatching.AppliesUnstableId(selector) || !WindowsSelectorMatching.UnstableWebId(selector.AutomationId));
        if (stableId && !string.Equals(snap.AutomationId, selector.AutomationId, StringComparison.Ordinal))
            return false;

        if (selector.Web && selector.ControlType != "Document" && !stableId && !string.IsNullOrWhiteSpace(selector.Name))
        {
            if (WindowsNameRule.Matches(selector, snap.Name)) return true;
            if (selector.NameMatch == WindowsNameMatch.Exact
                && selector.Name.Trim().Length >= 2
                && WindowsSelectorMatching.DynamicNameSuffixMatches(selector.Name, snap.Name))
                return true;
            return false;
        }
        return true;
    }

    internal static AriaMetadata ReadAriaMetadata(AutomationElement element)
    {
        var nativeEl = (element.FrameworkAutomationElement as UIA3FrameworkAutomationElement)?.NativeElement;
        if (nativeEl == null) return default;
        string? role = TrimOrNull(SafeCurrent(nativeEl, PropAriaRole) as string);
        string? props = TrimOrNull(SafeCurrent(nativeEl, PropAriaProperties) as string);
        string? help = TrimOrNull(SafeCurrent(nativeEl, PropHelpText) as string);
        string? desc = TrimOrNull(SafeCurrent(nativeEl, PropFullDescription) as string);
        int? landmark = SafeCurrent(nativeEl, PropLandmarkType) is int lm && lm != 0 ? lm : null;
        return new AriaMetadata(role, props, help, desc, landmark);
    }

    private static string? TrimOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object? SafeCached(UIA.IUIAutomationElement el, int propertyId)
    {
        try { return el.GetCachedPropertyValue(propertyId); }
        catch { return null; }
    }

    private static object? SafeCurrent(UIA.IUIAutomationElement el, int propertyId)
    {
        try { return el.GetCurrentPropertyValue(propertyId); }
        catch { return null; }
    }

    private static UIA.IUIAutomationCondition BuildNativeCondition(
        UIA.IUIAutomation uia,
        AutomationElement root,
        WindowsScopedSearch.Query query,
        bool filterOffscreen)
    {
        UIA.IUIAutomationCondition cond;
        if (query.ControlType.Length == 0)
        {
            cond = uia.CreatePropertyCondition(PropProcessId, root.Properties.ProcessId.Value);
        }
        else if (TryGetControlTypeId(query.ControlType, out int ctId))
        {
            cond = uia.CreatePropertyCondition(PropControlType, ctId);
        }
        else
        {
            throw new WindowsOperationException("Öğe türü desteklenmiyor.");
        }

        if (query.AutomationId.Length > 0)
            cond = uia.CreateAndCondition(cond, uia.CreatePropertyCondition(PropAutomationId, query.AutomationId));
        else if (query.Name.Length > 0 && !WindowsNameRule.HasNormalizedDifference(query.Name))
            cond = uia.CreateAndCondition(cond, uia.CreatePropertyCondition(PropName, query.Name));

        if (filterOffscreen)
            cond = uia.CreateAndCondition(cond, uia.CreatePropertyCondition(PropIsOffscreen, false));

        return cond;
    }

    private static IReadOnlyList<AutomationElement> FindViaFlaUi(
        UIA3Automation automation,
        AutomationElement root,
        WindowsScopedSearch.Query query,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FlaUI.Core.Conditions.ConditionBase condition;
        if (query.ControlType.Length == 0)
            condition = automation.ConditionFactory.ByProcessId(root.Properties.ProcessId.Value);
        else if (Enum.TryParse<ControlType>(query.ControlType, out var type))
            condition = automation.ConditionFactory.ByControlType(type);
        else
            throw new WindowsOperationException("Öğe türü desteklenmiyor.");
        if (query.AutomationId.Length > 0) condition = condition.And(automation.ConditionFactory.ByAutomationId(query.AutomationId));
        else if (query.Name.Length > 0) condition = condition.And(automation.ConditionFactory.ByName(query.Name));
        var found = root.FindAll(TreeScope.Subtree, condition);
        token.ThrowIfCancellationRequested();
        return found;
    }
}
