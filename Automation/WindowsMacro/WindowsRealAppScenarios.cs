using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace CustomTouchpad;

// Acceptance stage 2: real third-party applications (not our fixtures). Each app is started by the test,
// bound only to the process it started, never to a window the user already had open; nothing is saved
// outside the run folder. Effects are verified from the app's own UI or from disk.
internal static class WindowsRealAppScenarios
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string directory)
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        string folder = Path.GetFullPath(directory); Directory.CreateDirectory(folder);
        string filter = Environment.GetEnvironmentVariable("CUSTOM_TOUCHPAD_REALAPP") ?? "";
        var results = new List<object>(); int failures = 0, skipped = 0;
        foreach (var (name, scenario) in new (string, Func<string, List<object>, string?>)[] {
            ("2b_notepad_explore", NotepadExplore), ("2b_notepad_write_save", NotepadWriteSave),
            ("2a_calculator_explore", CalculatorExplore), ("2a_calculator_topology", CalculatorTopology), ("2a_calculator_vertical", CalculatorVertical), ("3_webview2_topology", WebView2Topology), ("5_calculator_performance", CalculatorPerformance) })
        {
            if (!name.StartsWith(filter, StringComparison.Ordinal)) continue;
            string runFolder = Path.Combine(folder, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(runFolder);
            var log = new List<object>(); var watch = Stopwatch.StartNew();
            try
            {
                string? skip = scenario(runFolder, log);
                if (skip != null) { skipped++; results.Add(new { scenario = name, skipped = true, reason = skip, log }); Console.WriteLine("SKIP " + name + ": " + skip); }
                else { results.Add(new { scenario = name, passed = true, elapsedMs = watch.ElapsedMilliseconds, log }); Console.WriteLine("PASS " + name); }
            }
            catch (Exception ex)
            {
                failures++;
                results.Add(new { scenario = name, passed = false, elapsedMs = watch.ElapsedMilliseconds, error = ex.Message, detail = ex.ToString(), log });
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }
        File.WriteAllText(Path.Combine(folder, "real-app-results.json"), JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), failures, skipped, results,
            scope = "real applications started by this test only; files only inside the run folder; no clipboard/system settings" }, Json));
        Console.WriteLine($"Real apps: {results.Count - failures - skipped} passed, {failures} failed, {skipped} skipped; {folder}");
        return failures == 0 ? 0 : 1;
    }

    // Exploration: open our own temp file in Notepad, dump what UI Automation exposes, close without changes.
    private static string? NotepadExplore(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("Notepad").Length > 0) return "Not Defteri zaten açık; kullanıcının penceresine sekme eklenmemesi için atlandı.";
        string file = Path.Combine(folder, "deneme.txt"); File.WriteAllText(file, "başlangıç metni", new UTF8Encoding(false));
        using var app = RealApp.Start("notepad.exe", file, "Notepad", folder);
        var inspection = app.Inspect();
        File.WriteAllText(Path.Combine(folder, "inspection.json"), JsonSerializer.Serialize(inspection, Json));
        log.Add(new { target = inspection.Target, elementCount = inspection.Elements.Count, inspection.Notice,
            elements = inspection.Elements.Select(item => $"{new string(' ', Math.Min(item.Depth, 12))}{item.ControlType} '{item.Name}' id='{item.Selector.AutomationId}' cls='{item.Selector.ClassName}' [{string.Join(",", item.Actions)}]") });
        app.Close(log);
        return null;
    }

    // 2a exploration: Calculator is single-instance and hosted by ApplicationFrameHost; dump its tree, then close.
    private static string? CalculatorExplore(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("CalculatorApp").Length > 0) return "Hesap Makinesi zaten açık; kullanıcının penceresi kullanılmasın diye atlandı.";
        var framesBefore = Process.GetProcessesByName("ApplicationFrameHost").Select(item => item.Id).ToList();
        using var app = RealApp.Start("calc.exe", "", "CalculatorApp", folder, "ApplicationFrameHost");
        log.Add(new { appPid = app.Process.Id, windowPid = WindowPid(app.Window), framesBefore });
        var inspection = app.Inspect();
        File.WriteAllText(Path.Combine(folder, "inspection.json"), JsonSerializer.Serialize(inspection, Json));
        log.Add(new { target = inspection.Target, elementCount = inspection.Elements.Count, inspection.Notice,
            elements = inspection.Elements.Select(item => $"{new string(' ', Math.Min(item.Depth, 12))}{item.ControlType} '{item.Name}' id='{item.Selector.AutomationId}' cls='{item.Selector.ClassName}' fw='{item.Selector.FrameworkId}' [{string.Join(",", item.Actions)}]") });
        app.Close(log);
        return null;
    }
    // 2a vertical slice: hosted UWP content end to end — inspect, pick by point, stored macro 12+30=42 read back,
    // closed app refused, reopen + explicit rebind (package identity) runs again.
    private static string? CalculatorVertical(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("CalculatorApp").Length > 0) return "Hesap Makinesi zaten açık; atlandı.";
        WindowsMacroDefinition stored;
        string storePath;
        using (var app = RealApp.Start("calc.exe", "", "CalculatorApp", folder, "ApplicationFrameHost"))
        {
            Thread.Sleep(800);
            var inspection = app.Inspect();
            var hosted = inspection.Target.HostedContent ?? throw new InvalidOperationException("Gömülü içerik bağlanmadı: " + inspection.Notice);
            log.Add(new { hosted, inspection.Notice, contentElements = inspection.Elements.Count(item => item.Selector.ContentScope == WindowsContentScope.HostedContent) });
            WindowsElementInfo Button(string id) => inspection.Elements.Single(item => item.ControlType == "Button" && item.Selector.AutomationId == id && item.Selector.ContentScope == WindowsContentScope.HostedContent);
            var one = Button("num1Button");
            // The picker path: a point inside the embedded content must yield the same hosted-content selector.
            var center = new System.Drawing.Point(one.Bounds.X + one.Bounds.Width / 2, one.Bounds.Y + one.Bounds.Height / 2);
            var picked = app.Service.InspectPointAsync(app.Window, center).GetAwaiter().GetResult().PointElement
                ?? throw new InvalidOperationException("Noktadan seçim öğe döndürmedi.");
            log.Add(new { picked = new { picked.Selector.AutomationId, picked.Selector.ContentScope, picked.Selector.ScopeClassName, picked.Actions } });
            if (picked.Selector.ContentScope != WindowsContentScope.HostedContent || picked.Selector.AutomationId != "num1Button")
                throw new InvalidOperationException("Noktadan seçim gömülü içerikteki '1' düğmesini vermedi.");
            var result = inspection.Elements.Single(item => item.Selector.AutomationId == "CalculatorResults" && item.Selector.ContentScope == WindowsContentScope.HostedContent);
            var steps = new List<WindowsMacroStep>();
            foreach (var id in new[] { "clearButton", "num1Button", "num2Button", "plusButton", "num3Button", "num0Button", "equalButton" })
                steps.Add(new(WindowsStepKind.InvokeElement, id == "num1Button" ? picked.Selector : Button(id).Selector, ""));
            steps.Add(new(WindowsStepKind.WaitForText, result.Selector, "42") { TimeoutMs = 5000 });
            var macro = new WindowsMacroDefinition { Name = "hesap 12+30", Target = inspection.Target, Steps = steps };
            app.Service.Save(macro); storePath = app.Service.StorePath;
            stored = new WindowsMacroStore(storePath).Definitions.Single(item => item.Id == macro.Id);
            log.Add(new { storeVersion2 = File.ReadAllText(storePath).Contains("\"Version\": 2") });
            var clock = Stopwatch.StartNew();
            Expect(app.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "stored 12+30=42", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
            log.Add(new { runMs = clock.ElapsedMilliseconds });
            app.Close(log);
            // The app is gone: the stored macro must refuse, never act on another window.
            Expect(app.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "stored macro after Calculator closed", WindowsRunStatus.Failed);
        }
        using (var again = RealApp.Start("calc.exe", "", "CalculatorApp", folder, "ApplicationFrameHost"))
        {
            Thread.Sleep(800);
            Expect(again.Service.RunAsync(stored).GetAwaiter().GetResult(), log, "old binding on reopened Calculator", WindowsRunStatus.Failed);
            var fresh = again.Inspect();
            if (fresh.Target.HostedContent == null) throw new InvalidOperationException("Yeniden açılan Hesap Makinesinde gömülü içerik yok.");
            var draft = new WindowsDraft(); draft.Load(stored);
            draft.Rebind(fresh.Target, fresh.Elements.First(item => item.Depth == 0 && item.Selector.ContentScope == WindowsContentScope.Host).Selector);
            var rebound = draft.Definition();
            Expect(again.Service.RunAsync(rebound).GetAwaiter().GetResult(), log, "explicit rebind then 12+30=42", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
            again.Close(log);
        }
        return null;
    }

    // Decision step 5: the hosted-content path (frame walk + content walk + live binding check) measured on a real app.
    private static string? CalculatorPerformance(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("CalculatorApp").Length > 0) return "Hesap Makinesi zaten açık; atlandı.";
        using var app = RealApp.Start("calc.exe", "", "CalculatorApp", folder, "ApplicationFrameHost");
        Thread.Sleep(800);
        var inspection = app.Inspect();
        WindowsElementSelector Selector(string id) => inspection.Elements.Single(item => item.Selector.AutomationId == id && item.Selector.ContentScope == WindowsContentScope.HostedContent).Selector;
        void Run(WindowsMacroStep step)
        {
            var result = app.Service.RunAsync(new WindowsMacroDefinition { Name = "ölçüm", Target = inspection.Target, Steps = new() { step } }).GetAwaiter().GetResult();
            if (result.Status is not (WindowsRunStatus.Verified or WindowsRunStatus.Dispatched)) throw new InvalidOperationException("Ölçüm adımı başarısız: " + result.Message);
        }
        log.Add(new { elementCount = inspection.Elements.Count });
        log.Add(WindowsLiveScenarios.Measure("inspect(hosted)", 6, _ => app.Inspect()));
        log.Add(WindowsLiveScenarios.Measure("InvokeElement(hosted UIA)", 20, _ => Run(new(WindowsStepKind.InvokeElement, Selector("clearButton"), ""))));
        log.Add(WindowsLiveScenarios.Measure("WaitForText(hosted)", 20, _ => Run(new(WindowsStepKind.WaitForText, Selector("CalculatorResults"), "0"))));
        app.Close(log);
        return null;
    }

    // Decision step 3 (DEVIR-REHBERI §18): measure, do not assume, how a WebView2 app is built. Read-only; no text
    // content is logged (only window classes, process names and UIA control-type/process counts).
    private static string? WebView2Topology(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("GetHelp").Length > 0) return "Yardım Alın zaten açık; atlandı.";
        using var app = RealApp.Start("explorer.exe", @"shell:AppsFolder\Microsoft.GetHelp_8wekyb3d8bbwe!App", "GetHelp", folder, "ApplicationFrameHost");
        Thread.Sleep(6000); // let the web content load
        string ProcessName(int pid) { try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return "?"; } }
        var hwnds = new List<object>(); var pidsSeen = new Dictionary<string, int>();
        void Children(IntPtr parent, int depth)
        {
            EnumChildWindows(parent, (child, _) => {
                if (Win32SharedNative.GetAncestor(child, 1) != parent) return true;
                int pid = WindowPid(child); var cls = new StringBuilder(256); GetClassName(child, cls, cls.Capacity);
                if (hwnds.Count < 80) hwnds.Add($"{new string(' ', depth)}{cls} pid={pid}({ProcessName(pid)}) visible={IsWindowVisible(child)}");
                Children(child, depth + 1); return true;
            }, IntPtr.Zero);
        }
        Children(app.Window, 0);
        var rootClass = new StringBuilder(256); GetClassName(app.Window, rootClass, rootClass.Capacity);
        log.Add(new { root = rootClass.ToString(), rootPid = WindowPid(app.Window), rootProcess = ProcessName(WindowPid(app.Window)), appPid = app.Process.Id, hwnds });
        using (var automation = new FlaUI.UIA3.UIA3Automation())
        {
            var walker = automation.TreeWalkerFactory.GetRawViewWalker(); var byProcess = new Dictionary<string, int>(); var types = new Dictionary<string, int>(); int nodes = 0;
            void Visit(FlaUI.Core.AutomationElements.AutomationElement e, int depth)
            {
                if (nodes >= 3000 || depth > 40) return; nodes++;
                int pid = -1; try { pid = e.Properties.ProcessId.Value; } catch { }
                string key = pid + ":" + ProcessName(pid); byProcess[key] = byProcess.GetValueOrDefault(key) + 1;
                string type = "?"; try { type = e.ControlType.ToString(); } catch { }
                string fw = ""; try { fw = e.Properties.FrameworkId.ValueOrDefault ?? ""; } catch { }
                types[type + "/" + fw] = types.GetValueOrDefault(type + "/" + fw) + 1;
                try { for (var c = walker.GetFirstChild(e); c != null; c = walker.GetNextSibling(c)) Visit(c, depth + 1); } catch { }
            }
            Visit(automation.FromHandle(app.Window), 0);
            log.Add(new { uiaNodes = nodes, byProcess, types });
        }
        var inspection = app.Inspect();
        log.Add(new { engineElements = inspection.Elements.Count, engineHosted = inspection.Target.HostedContent?.ApplicationIdentity, engineNotice = inspection.Notice,
            engineActionable = inspection.Elements.Count(item => item.Actions.Any(action => action is not (WindowsStepKind.WaitForElement or WindowsStepKind.WaitForElementGone))) });
        app.Close(log);
        return null;
    }

    // Read-only topology probe for the hosted-content design: which child HWNDs belong to the app process,
    // is its AUMID readable, and what does UIA expose from the content root vs from the frame root.
    private static string? CalculatorTopology(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("CalculatorApp").Length > 0) return "Hesap Makinesi zaten açık; atlandı.";
        using var app = RealApp.Start("calc.exe", "", "CalculatorApp", folder, "ApplicationFrameHost");
        Thread.Sleep(800);
        int framePid = WindowPid(app.Window);
        var children = new List<object>(); IntPtr content = IntPtr.Zero; int contentCount = 0;
        EnumChildWindows(app.Window, (child, _) => {
            int pid = WindowPid(child); var cls = new StringBuilder(256); GetClassName(child, cls, cls.Capacity);
            bool direct = Win32SharedNative.GetAncestor(child, 1) == app.Window; // GA_PARENT
            children.Add(new { child = child.ToInt64(), pid, cls = cls.ToString(), direct, visible = IsWindowVisible(child) });
            if (pid != framePid && direct) { contentCount++; content = child; }
            return true;
        }, IntPtr.Zero);
        string aumid = "";
        using (var process = Process.GetProcessById(app.Process.Id))
        {
            int length = 512; var buffer = new StringBuilder(length);
            int rc = GetApplicationUserModelId(process.Handle, ref length, buffer);
            aumid = rc == 0 ? buffer.ToString() : "rc=" + rc;
        }
        log.Add(new { framePid, appPid = app.Process.Id, aumid, contentCount, children });
        using var automation = new FlaUI.UIA3.UIA3Automation();
        object Summary(FlaUI.Core.AutomationElements.AutomationElement root, int max)
        {
            var walker = automation.TreeWalkerFactory.GetRawViewWalker(); var items = new List<string>(); var pids = new Dictionary<int, int>();
            void Visit(FlaUI.Core.AutomationElements.AutomationElement e, int depth)
            {
                if (items.Count >= max || depth > 30) return;
                int pid = -1; try { pid = e.Properties.ProcessId.Value; } catch { }
                pids[pid] = pids.GetValueOrDefault(pid) + 1;
                string Read(Func<string?> f) { try { return f() ?? ""; } catch { return "?"; } }
                items.Add($"{new string(' ', Math.Min(depth, 14))}{Read(() => e.ControlType.ToString())} '{Read(() => e.Properties.Name.ValueOrDefault)}' id='{Read(() => e.Properties.AutomationId.ValueOrDefault)}' pid={pid}");
                for (var c = walker.GetFirstChild(e); c != null; c = walker.GetNextSibling(c)) Visit(c, depth + 1);
            }
            Visit(root, 0);
            return new { count = items.Count, pids, items };
        }
        log.Add(new { fromFrame = Summary(automation.FromHandle(app.Window), 400) });
        if (content != IntPtr.Zero) log.Add(new { fromContent = Summary(automation.FromHandle(content), 400) });
        app.Close(log);
        return null;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    private static int WindowPid(IntPtr window) { GetWindowThreadProcessId(window, out uint pid); return (int)pid; }

    // 2b: ONLY our own deneme.txt tab (user decision): write, modified marker, File > Save, disk check,
    // tab guard with a new empty tab we open and close. The user's restored tabs are compared before/after
    // every phase and must never change. "Save all" and other tabs are never touched.
    private static string? NotepadWriteSave(string folder, List<object> log)
    {
        if (Process.GetProcessesByName("Notepad").Length > 0) return "Not Defteri zaten açık; kullanıcının penceresine sekme eklenmemesi için atlandı.";
        // Unique per run: Notepad restores session tabs, so a fixed name collides with earlier test tabs.
        string Ours = "dokunmatik-test-" + Guid.NewGuid().ToString("N")[..8] + ".txt";
        string file = Path.Combine(folder, Ours); File.WriteAllText(file, "başlangıç metni", new UTF8Encoding(false));
        using var app = RealApp.Start("notepad.exe", file, "Notepad", folder);
        try { return NotepadWriteSaveBody(app, Ours, file, log); }
        catch
        {
            // Best effort: an unmodified tab of ours is closed; a modified one is left (closing would prompt/discard) and reported.
            try { CloseOurSavedTab(app, Ours, log); } catch (Exception cleanup) { log.Add(new { cleanupError = cleanup.Message }); }
            throw;
        }
    }

    private static string? NotepadWriteSaveBody(RealApp app, string Ours, string file, List<object> log)
    {
        WindowsInspection Inspect() => app.Inspect();
        bool IsOurs(WindowsElementInfo tab) => tab.Name.StartsWith(Ours + ".", StringComparison.Ordinal);
        static List<WindowsElementInfo> Tabs(WindowsInspection inspection) => inspection.Elements.Where(item => item.ControlType == "TabItem").ToList();
        // The user's tabs (everything except ours and the empty tab we may add) with their modified state.
        List<string> UserTabs(WindowsInspection inspection, ISet<string> ignore) =>
            Tabs(inspection).Where(tab => !IsOurs(tab) && !ignore.Contains(tab.Selector.RuntimeId)).Select(tab => tab.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();
        var ignore = new HashSet<string>(StringComparer.Ordinal);
        // Notepad restores the user's session tabs first; wait until our tab and the editor exist (nothing is sent meanwhile).
        var first = Inspect();
        for (var wait = Stopwatch.StartNew(); wait.ElapsedMilliseconds < 10000 && !(Tabs(first).Count(IsOurs) == 1
            && first.Elements.Count(item => item.ControlType == "Document" && item.Selector.ClassName == "RichEditD2DPT") == 1); first = Inspect())
            Thread.Sleep(300);
        var userBefore = UserTabs(first, ignore);
        void CheckUserTabs(string phase)
        {
            var now = UserTabs(Inspect(), ignore);
            if (!now.SequenceEqual(userBefore)) throw new InvalidOperationException($"{phase}: kullanıcı sekmeleri değişti! önce [{string.Join(" | ", userBefore)}] sonra [{string.Join(" | ", now)}]");
        }
        var ourTab = Tabs(first).Single(IsOurs);
        if (!first.Target.Title.StartsWith(Ours, StringComparison.Ordinal)) throw new InvalidOperationException("Seçili sekme bizim dosyamız değil; hiçbir şey yazılmadı: " + first.Target.Title);
        var document = first.Elements.Single(item => item.ControlType == "Document" && item.Selector.ClassName == "RichEditD2DPT");
        log.Add(new { userTabCount = userBefore.Count, documentGuard = document.Selector.SelectedTabs.Select(tab => tab.Name), documentActions = document.Actions.Select(action => action.ToString()) });
        if (!document.Selector.SelectedTabs.Any(tab => tab.Name.StartsWith(Ours + ".", StringComparison.Ordinal)))
            throw new InvalidOperationException("Yazı alanı seçicisi bizim sekmemize bağlanmadı; yazılmadı.");

        // (1) Write and observe the app's own modified marker.
        const string Written = "makro yazdı ğüşİ\nikinci satır";
        var write = new WindowsMacroDefinition { Name = "not defteri yaz", Target = first.Target, Steps = new() {
            new(WindowsStepKind.SetText, document.Selector, Written), new(WindowsStepKind.WaitForText, document.Selector, "ikinci satır") } };
        app.Service.Save(write);
        var storedWrite = new WindowsMacroStore(app.Service.StorePath).Definitions.Single(item => item.Id == write.Id);
        Expect(app.Service.RunAsync(storedWrite).GetAwaiter().GetResult(), log, "write into our tab", WindowsRunStatus.Verified);
        var afterWrite = Inspect();
        var ourAfterWrite = Tabs(afterWrite).Single(IsOurs);
        log.Add(new { ourTabAfterWrite = ourAfterWrite.Name });
        if (!ourAfterWrite.Name.Contains("Değiştirildi", StringComparison.Ordinal) || ourAfterWrite.Name.Contains("Değiştirilmedi", StringComparison.Ordinal))
            throw new InvalidOperationException("Not Defteri yazılan metni değişiklik olarak işaretlemedi: " + ourAfterWrite.Name);
        CheckUserTabs("yazma");

        // (2) File > Save (not "save all"), then the marker clears and the disk holds exactly the text.
        var fileMenu = afterWrite.Elements.Single(item => item.ControlType == "MenuItem" && item.Selector.AutomationId == "File");
        var root = afterWrite.Elements.First(item => item.ControlType == "Window" && item.Depth == 0);
        Expect(app.Service.RunAsync(new WindowsMacroDefinition { Name = "dosya menüsü", Target = afterWrite.Target, Steps = new() {
            new(WindowsStepKind.FocusWindow, root.Selector, ""), new(WindowsStepKind.Expand, fileMenu.Selector, "") } }).GetAwaiter().GetResult(),
            log, "open File menu for recording", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        Thread.Sleep(400);
        var menuOpen = Inspect();
        var menuItems = menuOpen.Elements.Where(item => item.ControlType == "MenuItem").Select(item => $"{item.Name} id={item.Selector.AutomationId} main={item.Selector.ScopeIsMain}").ToList();
        log.Add(new { menuItemsWhileOpen = menuItems });
        var save = menuOpen.Elements.Where(item => item.ControlType == "MenuItem" && item.Name == "Kaydet").ToList();
        if (save.Count != 1) throw new InvalidOperationException($"Tek bir 'Kaydet' menü öğesi bulunamadı ({save.Count}); kaydedilmedi.");
        Expect(app.Service.RunAsync(new WindowsMacroDefinition { Name = "menüyü kapat", Target = menuOpen.Target, Steps = new() {
            new(WindowsStepKind.Collapse, fileMenu.Selector, "") } }).GetAwaiter().GetResult(), log, "close File menu after recording", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched, WindowsRunStatus.Failed);
        var savedTab = ourAfterWrite.Selector with { Name = Ours + ". Değiştirilmedi.", RuntimeId = "" };
        var saveMacro = new WindowsMacroDefinition { Name = "kaydet", Target = afterWrite.Target, Steps = new() {
            new(WindowsStepKind.FocusWindow, root.Selector, ""),
            new(WindowsStepKind.Expand, fileMenu.Selector, ""),
            new(WindowsStepKind.WaitForElement, save[0].Selector, "") { TimeoutMs = 3000 },
            new(WindowsStepKind.InvokeElement, save[0].Selector, ""),
            new(WindowsStepKind.WaitForElement, savedTab, "") { TimeoutMs = 5000 } } };
        app.Service.Save(saveMacro);
        var clock = Stopwatch.StartNew();
        Expect(app.Service.RunAsync(new WindowsMacroStore(app.Service.StorePath).Definitions.Single(item => item.Id == saveMacro.Id)).GetAwaiter().GetResult(),
            log, "File > Save and wait for unmodified marker", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        log.Add(new { saveMs = clock.ElapsedMilliseconds });
        string onDisk = File.ReadAllText(file).Replace("\r\n", "\n").Replace('\r', '\n');
        log.Add(new { onDisk });
        if (onDisk != Written) throw new InvalidOperationException("Diskteki dosya yazılan metin değil: " + onDisk);
        CheckUserTabs("kaydetme");

        // (3) Tab guard: we open a NEW empty tab (it becomes selected). The stored write macro must refuse.
        var beforeAdd = Inspect();
        foreach (var tab in Tabs(beforeAdd)) ignore.Remove(tab.Selector.RuntimeId);
        var known = Tabs(beforeAdd).Select(tab => tab.Selector.RuntimeId).ToHashSet(StringComparer.Ordinal);
        var add = beforeAdd.Elements.Single(item => item.ControlType == "Button" && item.Selector.AutomationId == "AddButton");
        Expect(app.Service.RunAsync(new WindowsMacroDefinition { Name = "yeni sekme", Target = beforeAdd.Target, Steps = new() {
            new(WindowsStepKind.InvokeElement, add.Selector, "") } }).GetAwaiter().GetResult(), log, "add our empty tab", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        Thread.Sleep(600);
        var withNew = Inspect();
        var newTabs = Tabs(withNew).Where(tab => !known.Contains(tab.Selector.RuntimeId)).ToList();
        if (newTabs.Count != 1) throw new InvalidOperationException($"Yeni sekme tekil bulunamadı ({newTabs.Count}).");
        ignore.Add(newTabs[0].Selector.RuntimeId);
        log.Add(new { newTab = newTabs[0].Name, title = withNew.Target.Title });
        var guarded = app.Service.RunAsync(storedWrite).GetAwaiter().GetResult();
        Expect(guarded, log, "stored write while another tab is selected", WindowsRunStatus.Failed);
        if (!guarded.Message.Contains("sekme", StringComparison.OrdinalIgnoreCase)) log.Add(new { note = "guard message does not mention the tab", guarded.Message });
        if (File.ReadAllText(file).Replace("\r\n", "\n") != Written) throw new InvalidOperationException("Sekme koruması sırasında dosya değişti.");
        var newTabNow = Tabs(Inspect()).Single(tab => tab.Selector.RuntimeId == newTabs[0].Selector.RuntimeId);
        if (newTabNow.Name.Contains("Değiştirildi", StringComparison.Ordinal) && !newTabNow.Name.Contains("Değiştirilmedi", StringComparison.Ordinal))
            throw new InvalidOperationException("Yeni sekmeye yazıldı: " + newTabNow.Name);
        CheckUserTabs("sekme koruması");

        // Close OUR empty tab with its own close button (it is the selected tab; unmodified, so no prompt).
        var closeButtons = withNew.Elements.Where(item => item.ControlType == "Button" && item.Selector.AutomationId == "CloseButton"
            && item.Selector.Ancestors.Any(part => part.ControlType == "TabItem" && part.Name == newTabs[0].Name)).ToList();
        log.Add(new { closeButtonCandidates = closeButtons.Count });
        if (closeButtons.Count != 1) throw new InvalidOperationException("Yeni sekmenin kapatma düğmesi tekil bulunamadı; sekme açık bırakıldı.");
        Expect(app.Service.RunAsync(new WindowsMacroDefinition { Name = "yeni sekmeyi kapat", Target = withNew.Target, Steps = new() {
            new(WindowsStepKind.InvokeElement, closeButtons[0].Selector, "") } }).GetAwaiter().GetResult(), log, "close our empty tab", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        Thread.Sleep(600);
        var afterClose = Inspect();
        if (Tabs(afterClose).Any(tab => tab.Selector.RuntimeId == newTabs[0].Selector.RuntimeId)) throw new InvalidOperationException("Boş sekme kapanmadı.");
        log.Add(new { titleAfterClose = afterClose.Target.Title });
        CheckUserTabs("boş sekmeyi kapatma");

        // Leave no trace in the user's restored session: close OUR saved tab with its own close button, then the window.
        if (!CloseOurSavedTab(app, Ours, log)) throw new InvalidOperationException("Kendi sekmemiz kapatılamadı; oturumda kalmış olabilir.");
        CheckUserTabs("kendi sekmemizi kapatma");
        app.Close(log);
        return null;
    }

    // Closes only the tab named exactly "<ours>. Değiştirilmedi." when it is the selected tab (its close button is
    // exposed only there). Never a modified tab (that would prompt or discard) and never another tab.
    private static bool CloseOurSavedTab(RealApp app, string ours, List<object> log)
    {
        var inspection = app.Inspect();
        if (!inspection.Target.Title.StartsWith(ours, StringComparison.Ordinal)) { log.Add(new { cleanup = "our tab is not selected; left open", inspection.Target.Title }); return false; }
        var buttons = inspection.Elements.Where(item => item.ControlType == "Button" && item.Selector.AutomationId == "CloseButton"
            && item.Selector.Ancestors.Any(part => part.ControlType == "TabItem" && part.Name == ours + ". Değiştirilmedi.")).ToList();
        if (buttons.Count != 1) { log.Add(new { cleanup = "no unique close button on our saved tab; left open", candidates = buttons.Count }); return false; }
        Expect(app.Service.RunAsync(new WindowsMacroDefinition { Name = "kendi sekmemizi kapat", Target = inspection.Target, Steps = new() {
            new(WindowsStepKind.InvokeElement, buttons[0].Selector, "") } }).GetAwaiter().GetResult(), log, "close our saved tab", WindowsRunStatus.Verified, WindowsRunStatus.Dispatched);
        Thread.Sleep(600);
        bool gone = !app.Inspect().Elements.Any(item => item.ControlType == "TabItem" && item.Name.StartsWith(ours + ".", StringComparison.Ordinal));
        log.Add(new { cleanup = gone ? "our tab closed" : "our tab still present" });
        return gone;
    }

    private static void Expect(WindowsRunResult result, List<object> log, string label, params WindowsRunStatus[] allowed)
    {
        log.Add(new { step = label, status = result.Status.ToString(), result.Message, steps = result.Steps.Select(s => new { s.Number, status = s.Status.ToString(), s.Message }) });
        if (!allowed.Contains(result.Status)) throw new InvalidOperationException($"{label}: beklenen {string.Join("/", allowed)}, gelen {result.Status} — {result.Message}");
    }

    private sealed class RealApp : IDisposable
    {
        private readonly string _folder;
        public Process Process { get; }
        public IntPtr Window { get; }
        public WindowsMacroService Service { get; }

        private RealApp(Process process, IntPtr window, string folder)
        {
            Process = process; Window = window; _folder = folder;
            Service = new WindowsMacroService(Path.Combine(folder, "macros.json"), () => new WindowsUiaDriver(), () => true);
        }

        // Starts the app and binds to the NEW process of the given name (packaged apps are launched via a stub).
        // hostProcessName: UWP apps draw inside a frame window owned by another process (ApplicationFrameHost);
        // the frame is accepted only when it contains a child window of the NEW app process.
        public static RealApp Start(string executable, string arguments, string processName, string folder, string? hostProcessName = null)
        {
            var before = Process.GetProcessesByName(processName).Select(item => item.Id).ToHashSet();
            using (Process.Start(new ProcessStartInfo(executable, arguments.Length == 0 ? "" : "\"" + arguments + "\"") { UseShellExecute = true })) { }
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 15000)
            {
                foreach (var candidate in Process.GetProcessesByName(processName).Where(item => !before.Contains(item.Id)))
                {
                    // A UWP core window is briefly top-level before it is re-parented into the frame: prefer the frame,
                    // accept the app's own window only if no frame appeared within 8 s.
                    IntPtr window = IntPtr.Zero;
                    if (hostProcessName != null)
                        foreach (var host in Process.GetProcessesByName(hostProcessName))
                            if ((window = HostedWindow(host.Id, candidate.Id)) != IntPtr.Zero) break;
                    if (window == IntPtr.Zero && (hostProcessName == null || watch.ElapsedMilliseconds > 8000)) window = MainWindow(candidate.Id);
                    if (window != IntPtr.Zero) return new RealApp(candidate, window, folder);
                }
                Thread.Sleep(150);
            }
            throw new InvalidOperationException(processName + " yeni süreç ve görünür pencereyle açılmadı.");
        }

        private static IntPtr HostedWindow(int hostId, int appId)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((window, _) => {
                GetWindowThreadProcessId(window, out uint pid);
                if (pid != hostId || !IsWindowVisible(window)) return true;
                bool hosts = false;
                EnumChildWindows(window, (child, _) => { GetWindowThreadProcessId(child, out uint childPid); if (childPid == appId) { hosts = true; return false; } return true; }, IntPtr.Zero);
                if (hosts) { found = window; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public WindowsInspection Inspect() => Service.InspectAsync(Window).GetAwaiter().GetResult();

        public void Close(List<object> log)
        {
            if (Process.HasExited) return;
            PostMessage(Window, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE: the app's own close path (may prompt)
            bool exited = Process.WaitForExit(6000);
            log.Add(new { closedNormally = exited });
            if (!exited) throw new InvalidOperationException("Uygulama normal kapanmadı (kaydet sorusu açık kalmış olabilir).");
        }

        public void Dispose()
        {
            Service.Dispose();
            // Never kill a real application: it may hold the user's unsaved data (Notepad restores the user's
            // previous session tabs into the window we start). If it does not close normally it is left open and reported.
            try { if (!Process.HasExited) { PostMessage(Window, 0x0010, IntPtr.Zero, IntPtr.Zero); Process.WaitForExit(4000); } } catch (InvalidOperationException) { }
            Process.Dispose();
        }

        private static IntPtr MainWindow(int processId)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((window, _) => {
                GetWindowThreadProcessId(window, out uint pid);
                if (pid == processId && IsWindowVisible(window) && Win32SharedNative.GetWindow(window, 4) == IntPtr.Zero && GetWindowTextLength(window) > 0) { found = window; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wp, IntPtr lp);
}
