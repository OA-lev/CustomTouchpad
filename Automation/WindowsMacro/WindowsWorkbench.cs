using System;
using System.IO;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class WindowsWorkbench
{
    public static int Run(string directory)
    {
        string path = Path.GetFullPath(directory); Directory.CreateDirectory(path);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using var service = new WindowsMacroService(Path.Combine(path, "windows-makrolari.json"), () => new WindowsUiaDriver(), () => !AltGrWindowPicker.IsAnyArmed);
        using var form = new Form { Text = "Windows • makro editörü", Width = 1120, Height = 850,
            MinimumSize = new System.Drawing.Size(840, 680), StartPosition = FormStartPosition.CenterScreen };
        var page = new WindowsMacroPage(service, () => Array.Empty<string>()) { Dock = DockStyle.Fill }; form.Controls.Add(page);
        System.Threading.ThreadExceptionEventHandler errorHandler = (_, args) => {
            try { File.AppendAllText(Path.Combine(path, "ui-errors.log"), DateTime.UtcNow.ToString("O") + " " + args.Exception + Environment.NewLine); } catch { }
            page.RecoverUiError("Ayrıntı deneme günlüğüne kaydedildi.");
        };
        Application.ThreadException += errorHandler;
        try { Application.Run(form); } finally { Application.ThreadException -= errorHandler; }
        return 0;
    }
}
