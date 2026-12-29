using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace CustomTouchpad;

// Test-only: runs one SetText step through the real engine on an already open, isolated
// "UIA Deney Sayfasi" private window and prints where the keyboard foreground ended up.
internal static class WebFocusCheck
{
    public static int Run(string folder, string text)
    {
        IntPtr window = IntPtr.Zero;
        EnumWindows((h, _) => {
            if (IsWindowVisible(h) && Title(h).Contains("UIA Deney Sayfasi", StringComparison.Ordinal) && (Title(h).Contains("InPrivate", StringComparison.Ordinal) || Title(h).Contains("Gizli", StringComparison.Ordinal) || Title(h).Contains("Incognito", StringComparison.Ordinal) || Title(h).EndsWith("Google Chrome", StringComparison.Ordinal))) { window = h; return false; }
            return true;
        }, IntPtr.Zero);
        if (window == IntPtr.Zero) { Console.WriteLine("Test Edge penceresi bulunamadı; işlem gönderilmedi."); return 2; }
        Directory.CreateDirectory(folder);
        using var service = new WindowsMacroService(Path.Combine(folder, "odak.windows.json"), () => new WindowsUiaDriver(), () => true);
        var inspection = service.InspectAsync(window).GetAwaiter().GetResult();
        var input = inspection.Elements.FirstOrDefault(e => e.Selector.Web && e.Selector.AutomationId == "txt");
        if (input == null) { Console.WriteLine("Metin kutusu (id=txt) ağaçta yok; işlem gönderilmedi."); return 2; }
        Console.WriteLine("Önce öndeki: " + Owner(Win32SharedNative.GetForegroundWindow()) + " | Edge simge: " + IsIconic(window));
        var definition = new WindowsMacroDefinition { Name = "Odak denetimi", Target = inspection.Target,
            Steps = new() { new(WindowsStepKind.SetText, input.Selector, text) { AvailableActions = new() { WindowsStepKind.SetText }, TimeoutMs = 7000 } } };
        service.Save(definition);
        var result = service.RunAsync(service.Definitions.Single(d => d.Id == definition.Id)).GetAwaiter().GetResult();
        Console.WriteLine("Sonuç: " + result.Status + " | " + string.Join(" / ", result.Steps.Select(s => s.Message)));
        Console.WriteLine("Sonra öndeki: " + Owner(Win32SharedNative.GetForegroundWindow()) + " | Edge başlığı: " + Title(window));
        return result.Status is WindowsRunStatus.Verified or WindowsRunStatus.Dispatched ? 0 : 1;
    }

    private static string Owner(IntPtr h)
    {
        GetWindowThreadProcessId(h, out uint pid);
        try { return Process.GetProcessById((int)pid).ProcessName; } catch { return "?"; }
    }
    private static string Title(IntPtr h) { var b = new StringBuilder(512); GetWindowText(h, b, b.Capacity); return b.ToString(); }
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
}
