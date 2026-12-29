using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CustomTouchpad;

// Developer aid: records a Windows macro through the same point-inspection and draft path an AltGr pick uses,
// locating each point from a script instead of a mouse. Each "perform" step is then run alone by the real engine
// so the target application advances the way a normal click between AltGr picks would.
internal static class ScriptedRecorder
{
    internal sealed record Step(string Type, string? Name, bool InDocument, bool Perform, string? Kind = null);
    private sealed record Script(string Hwnd, string MacroName, List<Step> Steps);

    public static int Run(string settingsPath, string scriptPath)
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        var script = JsonSerializer.Deserialize<Script>(File.ReadAllText(scriptPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Betik okunamadı.");
        string settings = Path.GetFullPath(settingsPath);
        MacroTrace.Configure(Path.Combine(Path.GetDirectoryName(settings)!, "gunluk"));
        var window = (IntPtr)Convert.ToInt64(script.Hwnd, 16);
        using var service = new WindowsMacroService(settings + ".windows.json", () => new WindowsUiaDriver(), () => true);
        using var automation = new UIA3Automation();
        var draft = new WindowsDraft(); draft.New(); draft.SetName(script.MacroName);
        int number = 0;
        try
        {
            foreach (var step in script.Steps)
            {
                number++;
                BringToFront(window);
                var found = Locate(automation, window, step);
                var r = found.BoundingRectangle;
                var point = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                Console.WriteLine($"{number}. bulundu: {found.ControlType} [{found.Properties.Name.ValueOrDefault}] nokta={point.X},{point.Y}");
                var inspection = service.InspectPointAsync(window, point).GetAwaiter().GetResult();
                MacroTracePick.Record(inspection, point);
                var element = inspection.PointElement ?? inspection.Elements.Where(e => e.Bounds.Contains(point)).OrderByDescending(e => e.Depth).FirstOrDefault()
                    ?? throw new InvalidOperationException("Bu noktada seçilebilir öğe bulunamadı.");
                if (inspection.Notice.Length > 0) Console.WriteLine("   not: " + inspection.Notice);
                draft.Record(inspection.Target, element);
                if (step.Kind != null) { draft.Select(draft.Steps.Count - 1); draft.SetKind(Enum.Parse<WindowsStepKind>(step.Kind)); }
                var added = draft.Steps[^1];
                Console.WriteLine($"   eklendi: {WindowsDraft.Label(added, draft.Steps.Count - 1)} • işlem={added.Kind}");
                if (!step.Perform) continue;
                var single = draft.Definition(); single.Id = Guid.NewGuid().ToString("N"); single.Steps = new List<WindowsMacroStep> { added };
                var result = service.RunAsync(single).GetAwaiter().GetResult();
                Console.WriteLine($"   tek adım koşusu: {result.Status} • {result.Message}");
                Thread.Sleep(2500);
            }
            var definition = draft.Definition();
            service.Save(definition);
            Console.WriteLine($"KAYDEDİLDİ: {definition.Name} ({definition.Steps.Count} adım, hazır={draft.Ready}) → {settings}.windows.json");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"HATA ({number}. adım): {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
        finally { MacroTrace.Flush(); }
    }

    // Runs a saved macro by name through the same automation runner a touch binding dispatches to.
    public static int RunSaved(string settingsPath, string name)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        string settings = Path.GetFullPath(settingsPath);
        AyarlarYoneticisi.Yapilandir(settings);
        Program.RegisterSystemCommandProviders();
        MacroTrace.Configure(Path.Combine(Path.GetDirectoryName(settings)!, "gunluk"));
        using var service = new WindowsMacroService(settings + ".windows.json", () => new WindowsUiaDriver(), () => true);
        try
        {
            if (service.LoadError != null)
            {
                Console.Error.WriteLine("STORE ERROR: " + service.LoadError);
                return 1;
            }
            var definition = service.AutomationDefinitions.LastOrDefault(d => d.Name == name)
                ?? throw new InvalidOperationException("Kayıtlı makro bulunamadı: " + name);
            var result = service.RunAsync(definition).GetAwaiter().GetResult();
            foreach (var step in result.Steps) Console.WriteLine($"{step.Number}. adım: {step.Status} • {step.Message}");
            Console.WriteLine($"SONUÇ: {result.Status} • {result.Message}");
            return result.Status is AutomationStatus.Verified or AutomationStatus.Dispatched ? 0 : 1;
        }
        catch (Exception ex) { Console.WriteLine($"HATA: {ex.GetType().Name}: {ex.Message}"); return 1; }
        finally { MacroTrace.Flush(); }
    }

    internal static AutomationElement Locate(UIA3Automation automation, IntPtr window, Step step, CancellationToken token = default)
    {
        var type = Enum.Parse<ControlType>(step.Type);
        for (int attempt = 0; attempt < 40; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var root = automation.FromHandle(window);
            var hit = root.FindAllDescendants(c => c.ByControlType(type)).FirstOrDefault(e =>
                (step.Name == null || (e.Properties.Name.ValueOrDefault ?? "").Contains(step.Name, StringComparison.OrdinalIgnoreCase))
                && (!step.InDocument || HasDocumentAncestor(automation, e))
                && !e.BoundingRectangle.IsEmpty);
            if (hit != null) return hit;
            if (token.WaitHandle.WaitOne(250)) token.ThrowIfCancellationRequested();
        }
        throw new InvalidOperationException($"Betikteki öğe bulunamadı: {step.Type} [{step.Name}]");
    }

    // An AltGr pick always lands on the visible top window; a script must first make the target that window.
    private static void BringToFront(IntPtr window)
    {
        for (int attempt = 0; attempt < 5 && Win32SharedNative.GetForegroundWindow() != window; attempt++)
        {
            keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); // Alt tap releases the foreground lock
            ShowWindow(window, 9); SetForegroundWindow(window); Thread.Sleep(300);
        }
        if (Win32SharedNative.GetForegroundWindow() != window) throw new InvalidOperationException("Hedef pencere öne getirilemedi.");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    private static bool HasDocumentAncestor(UIA3Automation automation, AutomationElement element)
    {
        var walker = automation.TreeWalkerFactory.GetControlViewWalker();
        for (var parent = walker.GetParent(element); parent != null; parent = walker.GetParent(parent))
            if (parent.ControlType == ControlType.Document) return true;
        return false;
    }
}
