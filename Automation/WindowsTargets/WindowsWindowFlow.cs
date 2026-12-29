using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

internal static class WindowsWindowFlow
{
    internal static bool SameApplication(WindowsWindowTarget a, WindowsWindowTarget b)
        => string.Equals(a.ExecutablePath, b.ExecutablePath, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.HostedContent?.ApplicationIdentity, b.HostedContent?.ApplicationIdentity, StringComparison.Ordinal);

    internal static string? Error(IReadOnlyList<WindowsMacroStep> steps, WindowsWindowTarget? root)
    {
        string? current = null; var active = root; var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps) {
            if (step == null) return "Makro adımı eksik.";
            if (step.Kind == WindowsStepKind.WaitForNewWindow) {
                var next = step.NewWindow;
                if (root == null || next == null || (!step.WindowSection && !SameApplication(active!, next)) || string.IsNullOrWhiteSpace(step.WindowBinding)
                    || step.WindowBinding.Length > 80 || !ids.Add(step.WindowBinding)
                    || step.Text == null || string.IsNullOrWhiteSpace(step.Text) || step.Text.Length > 2048 || step.Text.Contains('\0')
                    || next.Handle == 0 || next.ProcessId <= 0 || next.ProcessStartTicks <= 0
                    || !Path.IsPathFullyQualified(next.ExecutablePath) || string.IsNullOrWhiteSpace(next.ClassName) || next.ClassName.Length > 256)
                    return "Yeni pencere adımının uygulaması, başlığı veya pencere bağı geçersiz.";
                // Hosted transitions need package-content capture beyond a top-level native window.
                if (!step.WindowSection && (next.HostedContent != null || next.ClassName.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)))
                    return "Gömülü uygulamalar arasında yeni pencere geçişi henüz desteklenmiyor.";
                current = step.WindowBinding; active = next;
            }
            else if (step.NewWindow != null || step.WindowSection || step.WindowBinding != current)
                return "Pencere geçiş sırası bozulmuş. Adımları kendi pencere geçişinin altında tutun; silinen geçişi yeniden ekleyin.";
        }
        return null;
    }

    internal static WindowsWindowTarget? Choose(WindowsWindowTarget expected, string title,
        IReadOnlySet<long> excluded, IEnumerable<WindowsWindowTarget> observed, bool complete)
    {
        if (!complete) throw MacroTrace.Failure(new WindowsOperationException("Yeni pencere araması tamamlanamadı; eksik gözlemle pencere seçilmedi."), "window", "new-window-choose");
        var candidates = observed.Where(w => !excluded.Contains(w.Handle) && SameApplication(expected, w)
            && WindowsSelectorMatching.ClassMatches(expected.ClassName, w.ClassName) && w.Title == title).ToArray();
        if (candidates.Length > 1) MacroTrace.Warn("window", "ambiguous", "Birden fazla yeni pencere eşleşti.", new { count = candidates.Length });
        if (candidates.Length > 1) throw MacroTrace.Failure(new WindowsOperationException("Aynı tarife uyan birden fazla yeni pencere var; hiçbirine geçilmedi. Başlığı ayırt edici yapın."), "window", "new-window-choose");
        return candidates.SingleOrDefault();
    }

    internal static IReadOnlySet<long> Capture(CancellationToken token) => Enumerate(token).Select(w => w.ToInt64()).ToHashSet();

    internal static WindowsWindowTarget Wait(WindowsWindowTarget expected, string title, IReadOnlySet<long> excluded,
        Func<IntPtr, WindowsWindowTarget> capture, CancellationToken token)
    {
        while (true) {
            token.ThrowIfCancellationRequested();
            var observed = new List<WindowsWindowTarget>();
            foreach (var window in Enumerate(token)) {
                token.ThrowIfCancellationRequested();
                if (excluded.Contains(window.ToInt64()) || !Win32SharedNative.IsWindowVisible(window)) continue;
                var className = new StringBuilder(257);
                if (Win32SharedNative.GetClassName(window, className, className.Capacity) == 0)
                    throw MacroTrace.Failure(new WindowsOperationException("Yeni pencerenin sınıfı okunamadı; hedef seçilmedi."), "window", "new-window-wait");
                if (!WindowsSelectorMatching.ClassMatches(expected.ClassName, className.ToString())) continue;
                if (!WindowsWindowDiscovery.TryReadBoundedCaption(window, out string? caption))
                    throw MacroTrace.Failure(new WindowsOperationException("Olası yeni pencerenin başlığı okunamadı; tekillik doğrulanmadı."), "window", "new-window-wait");
                if (caption == null || caption != title) continue;
                Win32SharedNative.GetWindowThreadProcessId(window, out uint pid);
                if (pid == Environment.ProcessId) continue;
                // An unreadable plausible candidate makes the observation unknown, never uniquely matched.
                var target = capture(window);
                if (WindowsWindowResolver.Resolve(window) != window) continue;
                observed.Add(target);
            }
            var chosen = Choose(expected, title, excluded, observed, complete: true);
            if (chosen != null) {
                var again = capture((IntPtr)chosen.Handle);
                if (!WindowsDraft.SameTarget(chosen, again) || !SameApplication(expected, again) || again.Title != title
                    || !WindowsSelectorMatching.ClassMatches(expected.ClassName, again.ClassName))
                    throw MacroTrace.Failure(new WindowsOperationException("Yeni pencerenin kimliği seçim sırasında değişti; işlem gönderilmedi."), "window", "new-window-wait");
                return again;
            }
            if (token.WaitHandle.WaitOne(75)) token.ThrowIfCancellationRequested();
        }
    }

    internal static List<IntPtr> Enumerate(CancellationToken token)
    {
        var windows = new List<IntPtr>();
        bool success = EnumWindows((window, _) => {
            windows.Add(window); return windows.Count <= 4096 && !token.IsCancellationRequested;
        }, IntPtr.Zero);
        token.ThrowIfCancellationRequested();
        if (!success || windows.Count > 4096) throw MacroTrace.Failure(new WindowsOperationException("Pencere listesi sınır içinde tamamlanamadı; yeni hedef seçilmedi."), "window", "enumerate");
        return windows;
    }
    private delegate bool EnumCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
}
