using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

internal interface IChromiumAccessibilityNative
{
    IReadOnlyList<IntPtr> RenderChildren(IntPtr window);
    bool RequestRoot(IntPtr child, int timeoutMs);
}

internal static class ChromiumAccessibility
{
    internal static bool Applies(string className) => className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
    internal static bool Applies(IntPtr window, string className, IChromiumAccessibilityNative native)
        => Applies(className) || native.RenderChildren(window).Count > 0;
    internal static void Wake(IntPtr window, string className, IChromiumAccessibilityNative native,
        Func<CancellationToken, int> documentChildren, CancellationToken token, int budgetMs = 1500,
        Func<CancellationToken, bool>? fallbackDocumentWake = null, bool allowEmbedded = false)
    {
        bool byClass = Applies(className);
        if (!byClass && !allowEmbedded) return;
        var renderChildren = native.RenderChildren(window);
        if (!byClass && renderChildren.Count == 0) return;
        var timer = Stopwatch.StartNew(); int before = -1, after = -1, requested = 0, answered = 0; bool usedFallback = false;
        budgetMs = Math.Clamp(budgetMs, 0, 1500);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Math.Max(1, budgetMs));
        try {
            token.ThrowIfCancellationRequested(); before = documentChildren(deadline.Token); after = before;
            if (renderChildren.Count == 0 && fallbackDocumentWake != null)
            {
                usedFallback = true;
                if (fallbackDocumentWake(deadline.Token)) answered++;
            }
            foreach (var child in renderChildren) {
                deadline.Token.ThrowIfCancellationRequested();
                int remaining = budgetMs - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) break;
                requested++; if (native.RequestRoot(child, Math.Min(100, remaining))) answered++;
            }
            while (after <= 0 && timer.ElapsedMilliseconds < budgetMs) {
                deadline.Token.ThrowIfCancellationRequested();
                if (deadline.Token.WaitHandle.WaitOne(50)) break;
                after = documentChildren(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException) { MacroTrace.Warn("driver", "accessibility.wake", "Erişilebilirlik uyandırma gözlemi tamamlanamadı.", error: ex); }
        finally { MacroTrace.Info("driver", "accessibility.wake", "Chromium erişilebilirlik isteği tamamlandı.", new { before, after, requested, answered, usedFallback, elapsedMs = timer.ElapsedMilliseconds }); }
        token.ThrowIfCancellationRequested();
    }

    internal sealed class Native : IChromiumAccessibilityNative
    {
        public IReadOnlyList<IntPtr> RenderChildren(IntPtr window)
        {
            var children = new List<IntPtr>(); int visited = 0;
            bool complete = EnumChildWindows(window, (child, _) => {
                if (++visited > 4096) return false;
                var name = new StringBuilder(257); GetClassName(child, name, name.Capacity);
                if (name.ToString() == "Chrome_RenderWidgetHostHWND") children.Add(child);
                return true;
            }, IntPtr.Zero);
            if (visited > 4096) throw new WindowsObservationUnknownException("Chromium çocuk pencere sınırı aşıldı.");
            return children;
        }
        public bool RequestRoot(IntPtr child, int timeoutMs)
        {
            if (SendMessageTimeout(child, 0x003D, IntPtr.Zero, new IntPtr(-25), 0x0002, (uint)timeoutMs, out _) != IntPtr.Zero)
                return true;
            return SendMessageTimeout(child, 0x003D, IntPtr.Zero, new IntPtr(1), 0x0002, (uint)Math.Min(100, timeoutMs), out _) != IntPtr.Zero;
        }
        private delegate bool EnumCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumCallback callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder value, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
    }
}
