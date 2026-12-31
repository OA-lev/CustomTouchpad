using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

/// <summary>Capability-driven Windows UI Automation adapter. COM objects never leave its MTA worker.</summary>
public sealed partial class WindowsUiaDriver : IWindowsDriver, IWindowsWindowTransitions, IWindowsWindowDiscovery, IWindowsPackageDiscovery
{
    internal Action<WindowsWindowTarget, CancellationToken>? PreparePackageWindow { get; set; }
    private static int _pendingPickLayerIndex = -1;
    private static string? _pendingPickRuntimeId;
    private readonly Dictionary<IntPtr, long> _awakenedWindows = new();
    public const int MaximumTextLength = 131072;
    public const int MaximumInputLength = 16384;
    internal const int MaximumNodes = 6000, MaximumDepth = 36, MaximumScopes = 64;
    internal const uint DefaultConnectionTimeoutMs = 1000;
    internal const uint DefaultTransactionTimeoutMs = 3000;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly UIA3Automation _automation;
    private readonly Dictionary<IntPtr, WindowsWebFreshness> _webFreshness = new();
    private bool _disposed;
    private sealed record Node(AutomationElement Element, string Key, string? ParentKey, int Depth, string RuntimeId);
    private sealed record Scan(IReadOnlyList<Node> Nodes, bool Complete, bool ProviderTimedOut = false);
    // The target's UI thread is busy/hung ("Not responding"). Before any dispatch this is transient: discovery is
    // repeated until the step deadline instead of failing at once.
    private sealed class ProviderUnresponsiveException : Exception
    { public ProviderUnresponsiveException() : base("Application is not responding.") { } }
    private static bool IsProviderTimeout(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is TimeoutException or ProviderUnresponsiveException || ex is COMException { HResult: unchecked((int)0x80131505) }) return true;
        return false;
    }
    private sealed record Scope(IntPtr Handle, Scan Scan, bool IsMain);
    // Per observation only: DOM rebuilds never reuse these values across scans/actions.
    private sealed class WebCaptureCache
    {
        public readonly Dictionary<AutomationElement, WindowsSelectorPart> Parts = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<AutomationElement, (string Origin, string? Document)> Origins = new(ReferenceEqualityComparer.Instance);
    }
    // Every tab item of the main scan with its container; the guard for an element is derived from its position.
    private sealed record Context(List<WindowsTabContext.Entry> Entries)
    {
        public List<WindowsTabContext.Entry> SelectedFor(string? nodeKey) => WindowsTabContext.Relevant(Entries, nodeKey).Where(entry => entry.Selected).ToList();
    }
    private sealed record Resolved(AutomationElement Element, IntPtr Scope, IntPtr NativeEditor, WindowsObservation.Visibility Visibility)
    { public bool Visible => Visibility == WindowsObservation.Visibility.Visible; }

    public WindowsUiaDriver()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA)
            throw MacroTrace.Failure(new InvalidOperationException("Windows inspector must be created on a dedicated MTA worker."), "driver", "initialize");
        _automation = new UIA3Automation { ConnectionTimeout = TimeSpan.FromMilliseconds(DefaultConnectionTimeoutMs), TransactionTimeout = TimeSpan.FromMilliseconds(DefaultTransactionTimeoutMs) };
        FastUia3Scanner.ConfigureTimeouts(_automation, DefaultConnectionTimeoutMs, DefaultTransactionTimeoutMs);
    }

    internal static string FallbackIdentity(string runtimeId, IntPtr nativeWindowHandle, string structuralKey)
    {
        if (!string.IsNullOrEmpty(runtimeId)) return runtimeId;
        if (nativeWindowHandle != IntPtr.Zero) return "hwnd:" + nativeWindowHandle.ToInt64();
        return !string.IsNullOrEmpty(structuralKey) ? "path:" + structuralKey : "";
    }
    private static string RuntimeIdentity(AutomationElement element)
    { int[]? id = element.Properties.RuntimeId.ValueOrDefault; return id == null || id.Length == 0 ? "" : string.Join(".", id); }
    private static string EffectiveIdentity(AutomationElement element, string structuralKey = "")
    {
        string rid = Read(() => RuntimeIdentity(element), "");
        if (rid.Length > 0) return rid;
        IntPtr hwnd = Read(() => element.Properties.NativeWindowHandle.ValueOrDefault, IntPtr.Zero);
        return FallbackIdentity(rid, hwnd, structuralKey);
    }
    private static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');
    private static T Read<T>(Func<T> read, T fallback) { try { return read(); } catch (OperationCanceledException) { throw; } catch { return fallback; } }
    private void EnsureThread()
    { ObjectDisposedException.ThrowIf(_disposed, this); if (Environment.CurrentManagedThreadId != _ownerThread) throw MacroTrace.Failure(new InvalidOperationException("Windows driver can only be called from its owning MTA worker."), "driver", "EnsureThread"); }
    private static CancellationTokenSource Deadline(CancellationToken token, int milliseconds)
    { var source = CancellationTokenSource.CreateLinkedTokenSource(token); source.CancelAfter(milliseconds); return source; }
    public void Dispose() { if (_disposed) return; EnsureThread(); _disposed = true; _automation.Dispose(); }
}
