using System.Drawing;
using System.Reflection;

namespace CustomTouchpad;

/// <summary>
/// Gömülü Ebru uygulama ve çalışma modu tepsi simgelerini tek seferde yükler.
/// </summary>
internal static class AppIcons
{
    private static readonly Lazy<Icon> AppLazy = new(() => Load("CustomTouchpad.Icons.app.ico"));
    private static readonly Lazy<Icon> CommandLazy = new(() => Load("CustomTouchpad.Icons.tray-command.ico"));
    private static readonly Lazy<Icon> DiagnosticLazy = new(() => Load("CustomTouchpad.Icons.tray-diagnostic.ico"));
    private static readonly Lazy<Icon> PausedLazy = new(() => Load("CustomTouchpad.Icons.tray-paused.ico"));

    public static Icon App => AppLazy.Value;
    public static Icon TrayCommand => CommandLazy.Value;
    public static Icon TrayDiagnostic => DiagnosticLazy.Value;
    public static Icon TrayPaused => PausedLazy.Value;

    public static Icon ForMode(CalismaModu mode) => mode switch
    {
        CalismaModu.Etkin => TrayCommand,
        CalismaModu.Tani => TrayDiagnostic,
        _ => TrayPaused
    };

    private static Icon Load(string resourceName)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream != null)
                return new Icon(stream);
        }
        catch
        {
        }
        return SystemIcons.Application;
    }
}
