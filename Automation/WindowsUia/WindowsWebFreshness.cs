using System;

namespace CustomTouchpad;

// This is a consistency guard, not proof that Chromium's renderer has synchronized its AX cache.
// Learn a document-title/window-title relationship only from a matching observation; never
// interpret an iframe name or an arbitrary aria-label as the native browser title.
internal sealed class WindowsWebFreshness
{
    private string _document = "", _suffix = "";

    private static bool ValidPrefix(string documentTitle, string windowTitle, out string suffix)
    {
        suffix = "";
        if (documentTitle.Length == 0 || !windowTitle.StartsWith(documentTitle, StringComparison.Ordinal)) return false;
        suffix = windowTitle[documentTitle.Length..];
        return suffix.Length == 0 || suffix.StartsWith(" - ", StringComparison.Ordinal)
            || suffix.StartsWith(" — ", StringComparison.Ordinal) || suffix.StartsWith(" – ", StringComparison.Ordinal);
    }

    public void Observe(string documentId, string documentTitle, string windowTitle)
    {
        if (documentId.Length == 0 || !ValidPrefix(documentTitle, windowTitle, out string suffix)) return;
        _document = documentId;
        _suffix = suffix;
    }

    public bool Contradicts(string documentId, string documentTitle, string windowTitle)
    {
        if (_document.Length == 0 || _document != documentId) return false;
        if (ValidPrefix(documentTitle, windowTitle, out string currentSuffix))
        {
            _suffix = currentSuffix;
            return false;
        }
        return windowTitle != documentTitle + _suffix;
    }
}
