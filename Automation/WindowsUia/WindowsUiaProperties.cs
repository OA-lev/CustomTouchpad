using FlaUI.Core.Exceptions;

namespace CustomTouchpad;

internal static class WindowsUiaProperties
{
    internal static T Optional<T>(string property, Func<T> read, T unknown)
    {
        try { return read(); }
        catch (PropertyNotSupportedException ex) {
            MacroTrace.Warn("driver", "property.unsupported", "UIA özelliği desteklenmiyor; seçicide kullanılmadı.",
                new { property, state = "unknown" }, ex);
            return unknown;
        }
    }
    internal static bool TextWritable(string type, bool password, Func<bool> value, Func<bool> legacy)
        => !password && type is "Edit" or "Document" or "ComboBox" or "Spinner" or "Custom" or "DataItem" or "ListItem"
            && (value() || legacy());
    internal static bool Timeout(Exception? error)
    {
        for (; error != null; error = error.InnerException)
            if (error is TimeoutException || error.HResult == unchecked((int)0x80131505)) return true;
        return false;
    }
    internal const string TimeoutMessage = "Uygulama erişilebilirlik ağacını zamanında vermedi";
}
