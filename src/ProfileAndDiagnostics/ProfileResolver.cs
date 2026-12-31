namespace CustomTouchpad;

public enum IdentityReadState { Known, Absent, Unknown }
public sealed record TriggerContext(long Window, int ProcessId, long ProcessStartTicks, string ExecutablePath, string Aumid,
    IdentityReadState ExecutableState, IdentityReadState AumidState, string Reason = "")
{
    public bool Readable => Window != 0 && ProcessId > 0 && ProcessStartTicks > 0
        && (ExecutableState == IdentityReadState.Known || AumidState == IdentityReadState.Known);
    public static TriggerContext Unknown(string reason) => new(0, 0, 0, "", "", IdentityReadState.Unknown, IdentityReadState.Unknown, reason);
    internal bool? Matches(ApplicationIdentity application)
    {
        if (application.Kind == ApplicationIdentityKind.ExecutablePath && ExecutableState == IdentityReadState.Known
            && !string.Equals(ExecutablePath, application.Value, StringComparison.OrdinalIgnoreCase)) return false;
        if (application.Kind == ApplicationIdentityKind.ExecutablePath && AumidState != IdentityReadState.Absent)
            return AumidState == IdentityReadState.Unknown ? null : false; // packaged apps are identified by AUMID
        var state = application.Kind == ApplicationIdentityKind.Aumid ? AumidState : ExecutableState;
        return state == IdentityReadState.Unknown ? null : state == IdentityReadState.Known
            && string.Equals(application.Value, application.Kind == ApplicationIdentityKind.Aumid ? Aumid : ExecutablePath, StringComparison.OrdinalIgnoreCase);
    }
}
public enum BindingResolutionKind { NoMatch, Selected, Ambiguous, ContextUnknown, InvalidProfile }
public sealed record BindingResolution(BindingResolutionKind Kind, string Message, BindingDefinition? Binding = null, ProfileMacroReference? Macro = null);

public static class ProfileResolver
{
    public static BindingResolution Resolve(ProfileDocument profile, TriggerRef trigger, TriggerContext context, IReadOnlySet<string> availableGestures)
    {
        MacroTrace.Info("resolve", "context", "Foreground context captured.", new { trigger, exe = context.ExecutablePath, pid = context.ProcessId,
            hwnd = $"0x{context.Window:X}", identityState = context.ExecutableState.ToString(), aumidState = context.AumidState.ToString(),
            window = MacroTrace.WindowState((IntPtr)context.Window) });
        BindingResolution Result(BindingResolutionKind kind, string message) {
            MacroTrace.Warn("resolve", kind.ToString(), message); return new(kind, message);
        }
        try { ProfileStore.Validate(profile, checkConflicts: false); }
        catch (Exception ex) { return Result(BindingResolutionKind.InvalidProfile, "Invalid profile: " + ex.Message); }
        if (!trigger.IsValid) return Result(BindingResolutionKind.InvalidProfile, "Invalid trigger.");
        var candidates = profile.Bindings.Where(b => b.Enabled && b.TriggerRef == trigger).ToArray();
        if (candidates.Length == 0 && profile.Bindings.Any(b => b.TriggerRef == trigger && !b.Enabled))
            MacroTrace.Warn("resolve", "disabled", "Bindings for this trigger are disabled.");
        if (candidates.Length == 0) return Result(BindingResolutionKind.NoMatch, "No active binding for this trigger.");
        if (!context.Readable && !candidates.Any(b => b.ContextCondition.Kind == ContextKind.Global)) return Result(BindingResolutionKind.ContextUnknown, "Could not read active window; skipped. " + context.Reason);
        if (trigger.Kind == TriggerKind.Gesture && !availableGestures.Contains(trigger.GestureId))
            return Result(BindingResolutionKind.InvalidProfile, "Gesture is deleted or unresolved; binding kept, skipped.");
        int Specificity(BindingDefinition b) => b.ContextCondition.Kind switch {
            ContextKind.ForegroundApplication => 2,
            ContextKind.ForegroundApplicationClass => 1,
            _ => 0
        };
        int Compare(BindingDefinition a, BindingDefinition b) => Specificity(a) != Specificity(b) ? Specificity(a).CompareTo(Specificity(b)) : a.Priority.CompareTo(b.Priority);
        var known = new List<BindingDefinition>(); var unknown = new List<BindingDefinition>();
        foreach (var b in candidates)
        {
            bool? match;
            if (b.ContextCondition.Kind == ContextKind.Global)
            {
                match = true;
            }
            else if (!context.Readable) { match = null; }
            else if (b.ContextCondition.Kind == ContextKind.ForegroundApplication)
            {
                match = context.Matches(b.ContextCondition.Application!);
            }
            else if (b.ContextCondition.Kind == ContextKind.ForegroundApplicationClass)
            {
                var appClass = profile.Classes.SingleOrDefault(c => c.Id == b.ContextCondition.ClassId);
                if (appClass == null || appClass.Members.Count == 0)
                {
                    match = false;
                }
                else
                {
                    bool hasNull = false;
                    match = false;
                    foreach (var member in appClass.Members)
                    {
                        var m = context.Matches(member);
                        if (m == true) { match = true; break; }
                        if (m == null) hasNull = true;
                    }
                    if (match != true && hasNull) match = null;
                }
            }
            else
            {
                match = false;
            }
            if (match == true) known.Add(b); else if (match == null) unknown.Add(b);
        }
        var ranked = known.OrderByDescending(Specificity).ThenByDescending(b => b.Priority).ToArray();
        if ((ranked.Length == 0 || ranked[0].ContextCondition.Kind != ContextKind.Global)
            && unknown.Any(b => ranked.Length == 0 || Compare(b, ranked[0]) >= 0))
            return Result(BindingResolutionKind.ContextUnknown, "Unreadable app context could change the winner; skipped.");
        if (ranked.Length == 0) return Result(BindingResolutionKind.NoMatch, "Active app does not match any binding condition; skipped.");
        if (ranked.Length > 1 && Compare(ranked[0], ranked[1]) == 0)
            return Result(BindingResolutionKind.Ambiguous, "Multiple bindings share the same specificity and priority; skipped.");
        var selected = ranked[0]; var macro = profile.Macros.SingleOrDefault(m => m.Id == selected.MacroId);
        if (macro == null) return Result(BindingResolutionKind.InvalidProfile, "Bound macro could not be found; binding kept, skipped.");
        if (macro.Kind == ProfileMacroKind.LegacyShortcut || selected.ReviewRequired)
            return Result(BindingResolutionKind.InvalidProfile, "Legacy binding requires review before running.");
        string conditionDisplay = selected.ContextCondition.Kind == ContextKind.ForegroundApplicationClass
            ? "When app group is in front: " + (profile.Classes.SingleOrDefault(c => c.Id == selected.ContextCondition.ClassId)?.Name ?? selected.ContextCondition.ClassId)
            : selected.ContextCondition.ToString();
        MacroTrace.Info("resolve", "selected", "Binding selected.", new { bindingId = selected.Id, macroId = macro.Id, name = MacroTrace.Short(macro.Name),
            technology = macro.Kind.ToString(), scope = selected.ContextCondition.Kind.ToString(), selected.Priority });
        return new(BindingResolutionKind.Selected, $"Selected: {macro.Name} • {conditionDisplay} • priority {selected.Priority}.", selected, macro);
    }
}

public sealed record ProfileDispatchResult(BindingResolution Resolution, AutomationRunResult? Run = null, bool Denied = false);
public static class ProfileDispatcher
{
    public static async Task<ProfileDispatchResult> DispatchAsync(ProfileDocument profile, TriggerRef trigger, TriggerContext context,
        IReadOnlySet<string> gestures, IReadOnlyList<AutomationMacroDefinition> macros, Func<AutomationMacroDefinition, Task<AutomationRunResult>> run,
        Func<AutomationMacroDefinition, bool>? allow = null, Action<BindingResolution>? onResolved = null)
    {
        var selection = ProfileResolver.Resolve(profile, trigger, context, gestures);
        onResolved?.Invoke(selection);
        if (selection.Kind != BindingResolutionKind.Selected) return new(selection);
        var reference = selection.Macro!;
        var found = macros.Where(m => m.Id == reference.StoreId && MacroKindMapping.KindOf(m.Target.Technology) == reference.Kind).ToArray();
        if (found.Length != 1) { MacroTrace.Warn("resolve", "macro-missing-or-ambiguous", "Selected macro is missing or ambiguous.", new { count = found.Length, reference.Id, reference.StoreId }); return new(new(BindingResolutionKind.InvalidProfile, "Selected macro is missing or ambiguous; binding kept.")); }
        // Optional gate (e.g. game guard allowing only sound macros): a denied macro is never run and nothing falls back.
        if (allow != null && !allow(found[0])) { MacroTrace.Warn("gate", "allow-denied", "Selected macro blocked by guard.", new { found[0].Id }); return new(selection, null, Denied: true); }
        // Exactly one invocation. Failure, Busy and Uncertain are terminal; no fallback exists here.
        try { return new(selection, await run(found[0]).ConfigureAwait(false)); }
        catch (Exception ex) { MacroTrace.Error("resolve", "dispatch.fail", "Selected macro failed.", error: ex); return new(selection, new(AutomationStatus.Failed, "Macro failed to run: " + ex.Message, Array.Empty<AutomationStepResult>())); }
    }
}
