using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

public sealed record WindowsWindowRecipe(string ExecutableName, string InstallationRoot, string ClassName, string Title)
{
    internal static WindowsWindowRecipe From(WindowsWindowTarget target)
    {
        string path = Path.GetFullPath(target.ExecutablePath);
        string folder = Path.GetDirectoryName(path)!;
        // Only an immediate Squirrel app-version directory is removed. Other parents remain exact.
        string leaf = Path.GetFileName(folder);
        if (WindowsWindowDiscovery.TryParseSquirrelAppFolder(leaf, out _))
            folder = Path.GetDirectoryName(folder)!;
        return new(Path.GetFileName(path), Path.TrimEndingDirectorySeparator(folder), target.ClassName, target.Title);
    }
}

internal interface IWindowsWindowDiscovery
{
    WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false);
    WindowsWindowTarget ResolveCurrentWindow(WindowsWindowTarget recorded, CancellationToken token, bool requireSingle = false)
        => ResolveWindow(recorded, token, requireSingle);
    WindowsWindowTarget ResolveWindow(WindowsWindowTarget recorded, WindowsWindowSelection selection, CancellationToken token, bool requireSingle = false)
        => ResolveWindow(recorded, token, requireSingle);
}

internal static class WindowsWindowDiscovery
{
    internal static bool Hosted(WindowsWindowTarget target) => target.HostedContent != null
        || target.ClassName.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(target.ExecutablePath).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    internal static bool Matches(WindowsWindowRecipe recipe, WindowsWindowTarget actual)
    {
        var other = actual.Rediscovery;
        return !Hosted(actual) && recipe.ExecutableName.Equals(other.ExecutableName, StringComparison.OrdinalIgnoreCase)
            && recipe.InstallationRoot.Equals(other.InstallationRoot, StringComparison.OrdinalIgnoreCase)
            && WindowsSelectorMatching.ClassMatches(recipe.ClassName, actual.ClassName);
    }

    internal static WindowsWindowTarget Choose(WindowsWindowTarget recorded, IEnumerable<WindowsWindowTarget> observed, bool complete, bool requireSingle = false, bool requireTitle = false)
    {
        if (Hosted(recorded)) throw new WindowsOperationException("Gömülü uygulamanın oturumu değişti; hedef pencereyi yeniden bağlayın.");
        if (!complete) throw new WindowsOperationException("Pencere araması tamamlanamadı; eksik gözlemle hedef seçilmedi.");
        var candidates = observed.Where(w => Matches(recorded.Rediscovery, w)).ToArray();
        var exact = candidates.Where(w => w.Title == recorded.Rediscovery.Title).ToArray();
        var chosen = candidates.Length == 1 && (!requireTitle || exact.Length == 1) ? candidates[0] : !requireSingle && exact.Length == 1 ? exact[0] : null;
        if (chosen == null && requireTitle && candidates.Length == 1)
            throw new WindowsOperationException("Pencerenizin ad\u0131 de\u011fi\u015fti mi?") { IdentityMismatch = IdentityMismatch.WindowMissing };
        MacroTrace.Write("window", "rediscovery", chosen == null ? TraceLevel.Warn : TraceLevel.Info,
            chosen == null ? "Hedef yeniden bulunamadı veya belirsiz." : "Hedef koşu için yeniden bulundu.",
            new { candidates = candidates.Length, exactTitles = exact.Length, target = chosen == null ? null : MacroTrace.Target(chosen) });
        if (chosen != null) return chosen;
        string app = recorded.Rediscovery.ExecutableName;
        throw new WindowsOperationException(candidates.Length == 0
            ? $"{app} açık değil veya penceresi gizli/tepside; önce uygulamanın penceresini açın."
            : $"{app} uygulamasının birden çok penceresi açık; hangisi olduğu belirsiz. Ayırt edici başlıklı pencereyi açın veya hedefi yeniden bağlayın.") { NoWindowCandidates = candidates.Length == 0,
                IdentityMismatch = candidates.Length == 0 ? IdentityMismatch.WindowMissing : IdentityMismatch.Ambiguous,
                Observation = candidates.Length == 0 ? new("", Array.Empty<WindowsSelectorPart>()) : null };
    }

    // Injected read-only inventory permits the exact production decision to be exercised without a desktop.
    internal static WindowsWindowTarget Resolve(WindowsWindowTarget recorded, Func<long, WindowsWindowTarget?> capture,
        Func<WindowsWindowRecipe, CancellationToken, IReadOnlyList<WindowsWindowTarget>> inventory, CancellationToken token, bool requireSingle = false, bool requireTitle = false)
    {
        MacroTrace.Stage("rediscovery");
        MacroTrace.Info("window", "rediscovery.begin", "Kayıtlı pencere bağı doğrulanıyor.", new { target = MacroTrace.Target(recorded) });
        try { return ResolveCore(recorded, capture, inventory, token, requireSingle, requireTitle); }
        catch (Exception ex) {
            MacroTrace.Warn("window", "rediscovery.refused", "Pencere bağı doğrulanamadı; hedef değiştirilmedi.", error: ex);
            throw;
        }
    }

    private static WindowsWindowTarget ResolveCore(WindowsWindowTarget recorded, Func<long, WindowsWindowTarget?> capture,
        Func<WindowsWindowRecipe, CancellationToken, IReadOnlyList<WindowsWindowTarget>> inventory, CancellationToken token, bool requireSingle = false, bool requireTitle = false)
    {
        token.ThrowIfCancellationRequested();
        var live = capture(recorded.Handle);
        if (!requireSingle && live != null && WindowsPackageIdentity.SameSession(recorded, live) && live.ClassName == recorded.ClassName) {
            MacroTrace.Info("window", "rediscovery.live", "Kayıtlı pencere bağı geçerli.");
            return live.Title == recorded.Title ? recorded : recorded with { Title = live.Title };
        }
        if (WindowsPackageIdentity.Legacy(recorded)) {
            // A frame without recorded content cannot identify an application by its shared host executable.
            if (Hosted(recorded) && recorded.HostedContent == null)
                throw new WindowsOperationException(WindowsPackageIdentity.LegacyMessage) { NoWindowCandidates = true, IdentityMismatch = IdentityMismatch.WindowMissing };
            var candidates = inventory(recorded.Rediscovery, token).Where(w => WindowsScopeRules.SameApplication(recorded, w)).ToArray();
            token.ThrowIfCancellationRequested();
            bool missing = candidates.Length == 0;
            string message = missing ? WindowsPackageIdentity.LegacyMessage : "Uygulama oturumu değişti. Pencerenizin adı değişti mi?";
            MacroTrace.Warn("window", "legacy-package.refused", message, new { candidates = candidates.Length, missing });
            throw new WindowsOperationException(message) {
                NoWindowCandidates = missing, IdentityMismatch = IdentityMismatch.WindowMissing };
        }
        if (WindowsPackageIdentity.Id(recorded) != null) {
            var observed = inventory(recorded.Rediscovery, token);
            WindowsPackageIdentity.RequireKnownInventory(recorded, observed);
            var packages = observed.Where(w => WindowsPackageIdentity.Id(w) == WindowsPackageIdentity.Id(recorded)
                && WindowsSelectorMatching.ClassMatches(recorded.ClassName, w.ClassName)).ToArray();
            token.ThrowIfCancellationRequested();
            bool titleOk = !requireTitle || (packages.Length == 1 && packages[0].Title == recorded.Title);
            if (packages.Length == 1 && titleOk) {
                var checkedWindow = capture(packages[0].Handle);
                if (checkedWindow == null || !WindowsDraft.SameTarget(packages[0], checkedWindow)
                    || !WindowsScopeRules.SameApplication(recorded, checkedWindow))
                    throw new WindowsOperationException("Paket penceresinin kimliği arama sırasında değişti.");
                MacroTrace.Info("window", "rediscovery.package", "Tekil paket penceresi koşu için yeniden bağlandı.",
                    new { target = MacroTrace.Target(checkedWindow) });
                return checkedWindow;
            }
            throw new WindowsOperationException("Uygulama oturumu değişti. Pencerenizin adı değişti mi?") {
                NoWindowCandidates = !WindowsPackageIdentity.Present(recorded, observed),
                IdentityMismatch = packages.Length > 1 ? IdentityMismatch.Ambiguous : IdentityMismatch.WindowMissing };
        }
        if (Hosted(recorded)) throw new WindowsOperationException("Uygulama oturumu değişti. Kayıtlı makroyu açıp hedef pencereyi yeniden bağlayın.");
        var chosen = Choose(recorded, inventory(recorded.Rediscovery, token), true, requireSingle, requireTitle);
        token.ThrowIfCancellationRequested();
        var again = capture(chosen.Handle);
        if (again == null || !WindowsDraft.SameTarget(chosen, again) || again.ClassName != chosen.ClassName
            || again.Title != chosen.Title || !Matches(recorded.Rediscovery, again))
            throw new WindowsOperationException("Pencerenin kimliği yeniden keşif sırasında değişti; işlem gönderilmedi.");
        return again;
    }

    internal static IReadOnlyList<WindowsWindowTarget> Inventory(WindowsWindowRecipe recipe,
        Func<IntPtr, WindowsWindowTarget> capture, CancellationToken token)
    {
        return Inventory(recipe, WindowsWindowFlow.Enumerate(token), Win32SharedNative.IsWindowVisible,
            window => { var cls = new StringBuilder(257); return Win32SharedNative.GetClassName(window, cls, cls.Capacity) == 0 ? "" : cls.ToString(); },
            window => { Win32SharedNative.GetWindowThreadProcessId(window, out uint pid); return pid; },
            capture, WindowsWindowResolver.Resolve, token, ReadFrameState);
    }
    // Metadata-only frames participate even when their CoreWindow is detached or hidden.
    internal static IReadOnlyList<WindowsWindowTarget> Inventory(WindowsWindowRecipe recipe, IEnumerable<IntPtr> windows,
        Func<IntPtr, bool> visible, Func<IntPtr, string> className, Func<IntPtr, uint> processId,
        Func<IntPtr, WindowsWindowTarget> capture, Func<IntPtr, IntPtr> resolve, CancellationToken token,
        Func<IntPtr, FrameState>? frameState = null)
    {
        var result = new List<WindowsWindowTarget>();
        bool packaged = PackageClass(recipe.ClassName);
        foreach (var window in windows) {
            token.ThrowIfCancellationRequested();
            bool shown = visible(window);
            if (!shown && !packaged) continue;
            string cls = className(window);
            if (cls.Length == 0)
                throw new WindowsObservationUnknownException("Olası pencerenin sınıfı okunamadı; envanter bilinmiyor, uygulama başlatılmadı.");
            bool frame = cls.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase);
            if (!WindowsSelectorMatching.ClassMatches(recipe.ClassName, cls) && !(packaged && PackageClass(cls))) continue;
            if (!shown && !frame) continue;
            uint pid = processId(window);
            if (pid == Environment.ProcessId) continue;
            var state = frame ? frameState?.Invoke(window) ?? new FrameState(shown, false, 0, 0, 0, pid, "", "") : null;
            if (pid == 0) {
                if (state != null) TraceFrame(window, cls, state, null, state.Plausible, "Pencere süreci okunamadı.");
                if (state is { Plausible: false }) continue;
                throw new WindowsObservationUnknownException("Olası pencerenin süreci okunamadı; uygulama başlatılmadı.");
            }
            WindowsWindowTarget target;
            try { target = capture(window); }
            catch (Exception ex) when (state != null && ex is WindowsOperationException or WindowsObservationUnknownException) {
                TraceFrame(window, cls, state, null, state.Plausible, ex.Message);
                if (state.Plausible) throw;
                // An inaccessible, non-candidate shell cannot make a visible inventory unknown.
                continue;
            }
            if (state != null) {
                bool candidate = state.Plausible || WindowsPackageIdentity.Id(target) != null;
                TraceFrame(window, cls, state, WindowsPackageIdentity.Id(target), candidate, "");
                if (!candidate) continue;
            }
            // Identified hidden frames still veto duplicate launches, as in fix4.
            if (frame && (!shown || state!.Iconic || WindowsPackageIdentity.Id(target) == null)
                || resolve(window) == window) result.Add(target);
        }
        return result;
    }
    // DWMWA_CLOAKED: APP=1, SHELL=2, INHERITED=4. Only a shell-only cloak
    // on an iconic frame is compatible with minimization; other cloaks are excluded.
    // A failed DWM read on a visible/iconic frame remains a plausible unknown.
    internal sealed record FrameState(bool Visible, bool Iconic, uint Cloak, int CloakHresult,
        long Owner, uint ProcessId, string ProcessPath, string ProcessError)
    {
        internal bool Plausible => (Visible || Iconic)
            && (CloakHresult != 0 || Cloak == 0 || Iconic && Cloak == 2);
    }
    private static FrameState ReadFrameState(IntPtr window)
    {
        int hr = Win32SharedNative.DwmGetWindowAttribute(window, 14, out uint cloak, sizeof(uint));
        Win32SharedNative.GetWindowThreadProcessId(window, out uint pid);
        string path = "", error = "";
        try { using var process = Process.GetProcessById(checked((int)pid)); path = process.MainModule?.FileName ?? ""; }
        catch (Exception ex) { error = ex.Message; }
        return new(Win32SharedNative.IsWindowVisible(window), Win32SharedNative.IsIconic(window), cloak, hr, Win32SharedNative.GetWindow(window, 4).ToInt64(), pid, path, error);
    }
    private static void TraceFrame(IntPtr window, string cls, FrameState state, string? aumid, bool candidate, string error)
        => MacroTrace.Info("window", "package.frame", "Paket frame adaylığı salt okunur meta veriyle değerlendirildi.",
            new { hwnd = window.ToInt64(), className = cls, visible = state.Visible, iconic = state.Iconic, cloak = state.Cloak,
                cloakHresult = $"0x{state.CloakHresult:X8}", owner = state.Owner, processId = state.ProcessId,
                processPath = state.ProcessPath, processError = state.ProcessError, aumid, candidate, error });
    internal static bool PackageClass(string cls) => cls.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)
        || cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase);
    internal static bool TryParseSquirrelAppFolder(string? folderName, out Version? version)
    {
        version = null;
        if (string.IsNullOrEmpty(folderName) || !folderName.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            return false;
        return Version.TryParse(folderName[4..].Split('-')[0], out version);
    }

    internal static bool TryReadBoundedCaption(IntPtr window, out string? caption)
    {
        Win32SharedNative.ClearNativeError(0);
        int length = Win32SharedNative.GetWindowTextLength(window);
        if (length == 0 && Marshal.GetLastWin32Error() != 0)
        {
            caption = null;
            return false;
        }
        if (length > 2048)
        {
            caption = null;
            return true;
        }
        var value = new StringBuilder(length + 2);
        Win32SharedNative.ClearNativeError(0);
        int read = Win32SharedNative.GetWindowText(window, value, value.Capacity);
        if (read == 0 && Marshal.GetLastWin32Error() != 0)
        {
            caption = null;
            return false;
        }
        if (read > 2048)
        {
            caption = null;
            return true;
        }
        caption = value.ToString();
        return true;
    }

    internal static string ReadCaption(IntPtr window)
    {
        if (!TryReadBoundedCaption(window, out string? caption) || caption == null)
            throw new WindowsObservationUnknownException("Olası pencerenin tam başlığı okunamadı veya sınırı aştı; tekillik doğrulanmadı.");
        return caption;
    }
}
