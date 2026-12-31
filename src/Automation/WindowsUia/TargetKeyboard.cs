using System.Text;
namespace CustomTouchpad;

internal readonly record struct KeyboardStroke(ushort Key, ushort Scan, bool Unicode, bool Up);
internal sealed record KeyboardChecks(bool Identity = true, bool Foreground = true, bool Focus = true, bool Modifiers = false, bool Modal = false, bool Password = false)
{
    internal string? Error => !Identity ? "Target identity could not be verified." : !Foreground ? "Target window is not in front. Enable 'Bring to front' in the block editor to run it from the background." : !Focus ? "Target element is not focused." : Modifiers ? "A modifier key is currently held down." : Modal ? "Target is blocked by a modal dialog." : Password ? "Skipped password field for safety." : null;
}
internal interface ITargetKeyboardSession
{
    KeyboardChecks Check(bool mayFocus, CancellationToken token);
    int Send(IReadOnlyList<KeyboardStroke> strokes);
    string? ExpectedText(string text);
    string? ReadText();
    bool TrySelection(out string selection);
    KeyboardClipboardSnapshot CaptureClipboard();
    KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken token);
    bool RestoreClipboard(KeyboardClipboardSnapshot saved, uint expected);
}
internal sealed record KeyboardClipboardSnapshot(uint Sequence, Dictionary<string, byte[]> Formats)
{
    internal string Text => Formats.TryGetValue("CF_UNICODETEXT", out var bytes) ? Encoding.Unicode.GetString(bytes).TrimEnd('\0') : "";
}
internal static class TargetShortcut
{
    internal static bool TryParse(string text, out KeyboardStroke[] strokes, out string error) {
        strokes = Array.Empty<KeyboardStroke>(); error = "Pick a single modifier + key shortcut.";
        var pieces = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length == 0 || pieces.Length > 4) return false;
        var modifiers = new List<ushort>();
        foreach (string part in pieces[..^1]) {
            ushort key = part.ToLowerInvariant() switch { "ctrl" or "control" => 0x11, "alt" => 0x12, "shift" => 0x10, _ => 0 };
            if (key == 0 || modifiers.Contains(key)) return false; modifiers.Add(key);
        }
        string last = pieces[^1];
        if (!Enum.TryParse<Keys>(last, true, out var parsed) || !Enum.IsDefined(parsed)) return false;
        ushort main = (ushort)parsed;
        if (main is < 8 or > 254 or 0x10 or 0x11 or 0x12 or 0x5b or 0x5c or >= 0xa0 and <= 0xa5) return false;
        bool alt = modifiers.Contains(0x12), ctrl = modifiers.Contains(0x11);
        if (alt && main is 0x73 or 0x09 or 0x1b || alt && ctrl && main == 0x2e) { error = "This shortcut combination is blocked for safety."; return false; }
        var keys = modifiers.Append(main).ToArray();
        strokes = keys.Select(k => new KeyboardStroke(k, 0, false, false)).Concat(keys.Reverse().Select(k => new KeyboardStroke(k, 0, false, true))).ToArray(); error = ""; return true;
    }
}
internal static class TargetKeyboard
{
    internal static bool Kind(WindowsStepKind kind) => kind is WindowsStepKind.SendShortcut or WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection or WindowsStepKind.ReadSelection;
    internal static KeyboardStroke[] Unicode(string text) {
        var list = new List<KeyboardStroke>();
        foreach (char c in text.Replace("\r\n", "\n").Replace('\r', '\n')) {
            bool enter = c == '\n'; var down = new KeyboardStroke(enter ? (ushort)13 : (ushort)0, enter ? (ushort)0 : c, !enter, false);
            list.Add(down); list.Add(down with { Up = true });
        }
        return list.ToArray();
    }
    private static string NormalizeLineEndingsAndInvisibles(string text)
        => text.Replace("\r\r\n", "\n").Replace("\r\n", "\n").Replace('\r', '\n')
               .Replace("\uFEFF", "").Replace("\u200B", "");

    private static bool IsOrderedSubsequenceIgnoreCase(string needle, string haystack)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        string n = needle.ToLower(tr);
        string h = haystack.ToLower(tr);
        int ni = 0;
        for (int hi = 0; hi < h.Length && ni < n.Length; hi++)
        {
            if (h[hi] == n[ni]) ni++;
        }
        return ni == n.Length;
    }

    internal static bool IsCompatibleReadback(string normalized, string expected, string actual)
    {
        normalized = NormalizeLineEndingsAndInvisibles(normalized);
        expected = NormalizeLineEndingsAndInvisibles(expected);
        actual = NormalizeLineEndingsAndInvisibles(actual);
        if (normalized.Length == 0) return true;
        if (actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase)
            || actual.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(actual.Trim(), normalized.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        string normAlnum = new string(normalized.Where(char.IsLetterOrDigit).ToArray());
        if (normAlnum.Length > 0)
        {
            string actualAlnum = new string(actual.Where(char.IsLetterOrDigit).ToArray());
            if (actualAlnum.Contains(normAlnum, StringComparison.OrdinalIgnoreCase)
                || System.Globalization.CultureInfo.GetCultureInfo("tr-TR").CompareInfo.IndexOf(actualAlnum, normAlnum, System.Globalization.CompareOptions.IgnoreCase) >= 0) return true;
            if (normalized.Length >= 16 && actualAlnum.Length >= normAlnum.Length && actualAlnum.Length - normAlnum.Length <= 2
                && IsOrderedSubsequenceIgnoreCase(normAlnum, actualAlnum)) return true;
        }
        return false;
    }

    internal static WindowsActionResult Execute(ITargetKeyboardSession session, WindowsMacroStep step, CancellationToken token) {
        bool sent = false;
        try {
            void Guard(bool focus) { token.ThrowIfCancellationRequested(); if (session.Check(focus, token).Error is { } error) throw new WindowsOperationException(error, sent); }
            void SendRaw(KeyboardStroke[] strokes) {
                int count;
                try { count = session.Send(strokes); } catch (Exception ex) { throw new WindowsOperationException("Gönderim sonucu belirsiz; tekrar gönderilmedi.", true, ex); }
                sent |= count > 0;
                if (count != strokes.Length) throw new WindowsOperationException("Kısmi veya belirsiz gönderim; tekrar gönderilmedi.", true);
            }
            void Send(KeyboardStroke[] strokes) {
                Guard(false);
                SendRaw(strokes);
            }
            if (step.Kind == WindowsStepKind.SendShortcut) {
                if (!TargetShortcut.TryParse(step.Text, out var strokes, out var error)) throw new WindowsOperationException(error);
                Guard(true); Send(strokes); return new(false, "kısayol gönderildi (doğrulanamadı)", true);
            }
            Guard(true);
            if (step.Kind == WindowsStepKind.ReplaceSelection) {
                // Do not send anything if the selection is unreadable or empty; typing mutates selection.
                if (!session.TrySelection(out string selected)) throw new WindowsOperationException("Seçili metin okunamadı; gönderilmedi.");
                if (selected.Length == 0) throw new WindowsOperationException("Seçili metin yok; gönderilmedi.");
            }
            if (step.Kind is WindowsStepKind.TypeText or WindowsStepKind.ReplaceSelection) {
                string normalized = NormalizeLineEndingsAndInvisibles(step.Text);
                string? expected = session.ExpectedText(normalized) is { } exp ? NormalizeLineEndingsAndInvisibles(exp) : null;
                bool hasNonAscii = normalized.Any(c => c > 127);
                if (!hasNonAscii) {
                    for (int i = 0; i < normalized.Length;) {
                        int nl = normalized.IndexOf('\n', i);
                        int end = nl >= 0 && nl < i + 32 ? (nl == i ? i + 1 : nl) : Math.Min(normalized.Length, i + 32);
                        if (end < normalized.Length && end > i && char.IsHighSurrogate(normalized[end - 1])) end--;
                        string chunk = normalized.Substring(i, end - i);
                        Send(Unicode(chunk)); i = end;
                        if (chunk == "\n" && i < normalized.Length)
                        {
                            if (token.WaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested();
                        }
                    }
                } else {
                    int sinceGuard = 0;
                    bool afterNewline = false;
                    for (int i = 0; i < normalized.Length;) {
                        if (i == 0 || sinceGuard >= 16 || afterNewline) {
                            Guard(false);
                            sinceGuard = 0;
                            afterNewline = false;
                        }
                        int len = char.IsHighSurrogate(normalized[i]) && i + 1 < normalized.Length ? 2 : 1;
                        string ch = normalized.Substring(i, len);
                        SendRaw(Unicode(ch));
                        i += len;
                        sinceGuard++;
                        if (i < normalized.Length) {
                            int delayMs = ch == "\n" ? 15 : (ch[0] > 127 || char.IsWhiteSpace(ch[0])) ? 6 : 3;
                            if (token.WaitHandle.WaitOne(delayMs)) token.ThrowIfCancellationRequested();
                            if (ch == "\n") afterNewline = true;
                        }
                    }
                }
                string? ReadNormalized() => session.ReadText() is { } rt ? NormalizeLineEndingsAndInvisibles(rt) : null;
                Guard(false); string? actual = ReadNormalized();
                if (expected != null && actual != null && actual != expected && !IsCompatibleReadback(normalized, expected, actual)) {
                    var pollWatch = System.Diagnostics.Stopwatch.StartNew();
                    while (pollWatch.ElapsedMilliseconds < 600) {
                        if (token.WaitHandle.WaitOne(40)) token.ThrowIfCancellationRequested();
                        actual = ReadNormalized();
                        if (actual == null || actual == expected || IsCompatibleReadback(normalized, expected, actual)) break;
                    }
                }
                bool verified = expected != null && actual == expected;
                bool compatible = expected != null && actual != null && IsCompatibleReadback(normalized, expected, actual);
                bool mismatch = expected != null && actual != null && actual != expected && !compatible;
                if (mismatch)
                {
                    int firstDiff = 0;
                    int minLen = Math.Min(expected!.Length, actual!.Length);
                    while (firstDiff < minLen && expected[firstDiff] == actual[firstDiff]) firstDiff++;
                    string expCode = firstDiff < expected.Length ? $"U+{(int)expected[firstDiff]:X4}" : "EOF";
                    string actCode = firstDiff < actual.Length ? $"U+{(int)actual[firstDiff]:X4}" : "EOF";
                    MacroTrace.Warn("keyboard", "readback.mismatch", "Written text readback did not match expected.",
                        new { expectedLen = expected.Length, actualLen = actual.Length, firstDiff, expCode, actCode, hasNewline = normalized.Contains('\n') });
                }
                return new(verified, verified ? "Yazılan metin geri okunarak doğrulandı." : "gönderildi (doğrulanamadı)", sent) { Uncertain = mismatch };
            }
            if (step.Kind == WindowsStepKind.ReadSelection) {
                if (session.TrySelection(out string selection)) { Guard(false); return new(true, "Seçili metin alındı.") { Value = selection }; }
                var saved = session.CaptureClipboard();
                if (!TargetShortcut.TryParse("Ctrl+C", out var copy, out _)) throw new WindowsOperationException("Kopyalama birleşimi okunamadı.");
                Guard(false); Send(copy);
                KeyboardClipboardSnapshot? copied = null;
                try {
                    copied = session.CopiedClipboard(saved.Sequence, token);
                    Guard(false);
                    if (copied == null) return new(false, "Seçim okunamadı; pano değişimi doğrulanamadı.", sent) { Uncertain = true };
                    return new(true, "Seçili metin alındı; pano korunuyor.", sent) { Value = copied.Text };
                } finally { if (copied != null) session.RestoreClipboard(saved, copied.Sequence); }
            }
            throw new WindowsOperationException("Klavye adımı desteklenmiyor.");
        } catch (WindowsOperationException) { throw; }
        catch (Exception ex) { throw new WindowsOperationException("Klavye işlemi kesildi; tekrar gönderilmedi.", sent, ex); }
    }
}
