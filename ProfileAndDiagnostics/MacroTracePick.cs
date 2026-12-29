using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

// Only an explicit completed pick requests this probe. Hover and macro execution never do.
internal static class MacroTracePick
{
    private static int _probing;
    internal static void Record(WindowsInspection inspection, Point point)
    {
        if (!MacroTrace.Enabled) return;
        try {
            var element = inspection.PointElement;
            var selector = element?.Selector;
            int? uniqueness = element?.RecordCheck is { Unique: true } ? 1 : element?.RecordCheck != null ? null
                : selector == null || !inspection.Complete ? null : inspection.Elements.Where(e => WindowsSelectorMatching.Element(selector, e.Selector))
                    .Select(e => e.Selector.RuntimeId).Distinct().Count();
            MacroTrace.Info("pick", "element", "Element and generated selector read.", new {
                x = point.X, y = point.Y, target = MacroTrace.Target(inspection.Target),
                selector = selector == null ? null : MacroTrace.Selector(selector),
                controlType = element?.ControlType, name = MacroTrace.Short(element?.Name), hasAutomationId = selector?.AutomationId.Length > 0,
                className = MacroTrace.Short(selector?.ClassName), frameworkId = MacroTrace.Short(selector?.FrameworkId),
                pid = selector?.ContentScope == WindowsContentScope.HostedContent ? inspection.Target.HostedContent?.ProcessId : inspection.Target.ProcessId,
                depth = inspection.Elements.FirstOrDefault(e => e.Selector.RuntimeId == selector?.RuntimeId)?.Depth,
                promotedFrom = MacroTrace.Short(inspection.PromotedFrom), promotedTo = MacroTrace.Short(inspection.PromotedTo), uniqueness, complete = inspection.Complete, recordingCheck = element?.RecordCheck?.Message, completeness = inspection.Notice, password = element?.IsPassword
            });
            if (inspection.Target.ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) || selector?.FrameworkId == "Chrome") Probe(inspection.Target);
        } catch (Exception ex) { MacroTrace.Warn("pick", "diagnostic.fail", "Selection diagnostic failed.", error: ex); }
    }
    private sealed class Counts { public int Nodes, Named, Document, Cut; public Exception? Error; }
    private static void Probe(WindowsWindowTarget target)
    {
        if (Interlocked.CompareExchange(ref _probing, 1, 0) != 0) {
            MacroTrace.Warn("pick", "pick.chromium", "Previous read-only probe still running; measurement aborted.", new { cut = true }); return;
        }
        long run = MacroTrace.CurrentRunId;
        var counts = new Counts(); var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = Stopwatch.StartNew();
        bool renderChild = false;
        try {
            EnumChildWindows((IntPtr)target.Handle, (window, _) => {
                if (timer.ElapsedMilliseconds >= 1500) return false;
                var name = new StringBuilder(160); Win32SharedNative.GetClassName(window, name, name.Capacity);
                if (name.ToString() == "Chrome_RenderWidgetHostHWND") { renderChild = true; return false; } return true;
            }, IntPtr.Zero);
            var thread = new Thread(() => {
                try {
                    using var automation = new UIA3Automation { ConnectionTimeout = TimeSpan.FromMilliseconds(100), TransactionTimeout = TimeSpan.FromMilliseconds(100) };
                    var walker = automation.TreeWalkerFactory.GetRawViewWalker();
                    var stack = new Stack<(AutomationElement Node, bool Sibling)>(); stack.Push((automation.FromHandle((IntPtr)target.Handle), false));
                    while (stack.Count > 0 && counts.Nodes < 500 && timer.ElapsedMilliseconds < 1500) {
                        var entry = stack.Pop(); var node = entry.Node; Interlocked.Increment(ref counts.Nodes);
                        if (timer.ElapsedMilliseconds >= 1500) break;
                        if (!string.IsNullOrEmpty(node.Properties.Name.ValueOrDefault)) Interlocked.Increment(ref counts.Named);
                        if (timer.ElapsedMilliseconds >= 1500) break;
                        if (node.ControlType == ControlType.Document) Interlocked.Exchange(ref counts.Document, 1);
                        if (timer.ElapsedMilliseconds >= 1500 || counts.Nodes >= 500) break;
                        var sibling = entry.Sibling ? walker.GetNextSibling(node) : null; if (sibling != null) stack.Push((sibling, true));
                        if (timer.ElapsedMilliseconds >= 1500) break;
                        var child = walker.GetFirstChild(node); if (child != null) stack.Push((child, true));
                    }
                    if (stack.Count > 0 || timer.ElapsedMilliseconds >= 1500 || counts.Nodes >= 500) counts.Cut = 1;
                } catch (Exception ex) { counts.Error = ex; counts.Cut = 1; }
                finally { Interlocked.Exchange(ref _probing, 0); finished.TrySetResult(); }
            }) { IsBackground = true, Name = "Chromium read-only trace probe" };
            thread.SetApartmentState(ApartmentState.MTA); thread.Start();
            _ = PublishAsync();
            async Task PublishAsync() {
                try {
                    await Task.WhenAny(finished.Task, Task.Delay(Math.Max(0, 1500 - (int)timer.ElapsedMilliseconds))).ConfigureAwait(false);
                    using var scope = MacroTrace.RunScope(run);
                    MacroTrace.Info("pick", "pick.chromium", "Chromium accessibility tree measured.", new {
                        target = MacroTrace.Target(target), renderWidgetHost = renderChild, count = Volatile.Read(ref counts.Nodes),
                        named = Volatile.Read(ref counts.Named), document = Volatile.Read(ref counts.Document) != 0,
                        cut = !finished.Task.IsCompleted || counts.Cut != 0, elapsedMs = timer.ElapsedMilliseconds
                    });
                    if (counts.Error != null) MacroTrace.Warn("pick", "chromium-read.fail", "Chromium ağacı tam okunamadı.", error: counts.Error);
                } catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Limited("pick", "chromium-trace.fail", "Chromium ağaç ölçümü yazılamadı.", error: ex); }
            }
        } catch (Exception ex) { Interlocked.Exchange(ref _probing, 0); MacroTrace.Warn("pick", "pick.chromium", "Chromium ölçümü kesildi.", new { cut = true }, ex); }
    }
    private delegate bool ChildCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, ChildCallback callback, IntPtr parameter);
}
