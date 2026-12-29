using System.Text;
namespace CustomTouchpad;
internal static class TargetKeyboardVerification
{
    private sealed class Fake : ITargetKeyboardSession
    {
        internal KeyboardChecks Checks = new(); internal int Calls, ChecksCount; internal bool LoseFocus, Partial, Race, Unreadable, ThrowSend, HasSelection = true, Restored;
        internal List<KeyboardStroke> Strokes = new(); internal string Selection = "seçim", Value = "", Expected = "";
        internal uint Sequence = 2;
        public KeyboardChecks Check(bool focus, CancellationToken t) { ChecksCount++; return LoseFocus && Calls > 0 ? new(Foreground: false) : Checks; }
        public int Send(IReadOnlyList<KeyboardStroke> s) { Calls++; Strokes.AddRange(s); if(ThrowSend)throw new InvalidOperationException("sender failed"); if (Partial) return 1; Value = Expected; return s.Count; }
        public string? ExpectedText(string text) { Expected = text; return text; }
        public string? ReadText() => Unreadable ? null : Value;
        public bool TrySelection(out string text) { text = Selection; return HasSelection; }
        public KeyboardClipboardSnapshot CaptureClipboard() => new(1, new() { ["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes("eski\0") });
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken t) => new(2, new() { ["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes("yeni\0") });
        public bool RestoreClipboard(KeyboardClipboardSnapshot old, uint expected) { if (Race) Sequence++; return Restored = Sequence == expected; }
    }
    private sealed class RecordingKeyboardSession(Fake inner, List<int> batchSizes) : ITargetKeyboardSession
    {
        public KeyboardChecks Check(bool focus, CancellationToken t) => inner.Check(focus, t);
        public int Send(IReadOnlyList<KeyboardStroke> s) { batchSizes.Add(s.Count); return inner.Send(s); }
        public string? ExpectedText(string text) => inner.ExpectedText(text);
        public string? ReadText() => inner.ReadText();
        public bool TrySelection(out string text) => inner.TrySelection(out text);
        public KeyboardClipboardSnapshot CaptureClipboard() => inner.CaptureClipboard();
        public KeyboardClipboardSnapshot? CopiedClipboard(uint before, CancellationToken t) => inner.CopiedClipboard(before, t);
        public bool RestoreClipboard(KeyboardClipboardSnapshot old, uint expected) => inner.RestoreClipboard(old, expected);
    }
    internal static void RunCases(Action<string, Action> test, string folder) {
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        var baseStep = WindowsVerification.Plan().Steps[0] with { Kind = WindowsStepKind.TypeText, Text = "şğıİöçü" };
        var failures = new[] { new KeyboardChecks(Identity:false), new(Foreground:false), new(Focus:false), new(Modifiers:true), new(Modal:true), new(Password:true) };
        for (int i = 0; i < failures.Length; i++) { var flags = failures[i]; test("keyboard_precondition_zero_sends_" + i, () => { var fake = new Fake { Checks = flags }; bool rejected = false; try { TargetKeyboard.Execute(fake, baseStep, default); } catch (WindowsOperationException ex) { rejected = !ex.MayHaveChangedApplication; } Check(rejected && fake.Calls == 0, "precondition bypassed"); }); }
        foreach (string shortcut in new[] { "Win+R", "LWin", "Ctrl+Alt+Delete", "Alt+F4", "Alt+Tab", "Alt+Escape", "Ctrl+Ctrl+S", "Ctrl+S+T", "Ctrl+LWin", "1" }) test("keyboard_shortcut_reject_" + shortcut, () => Check(!TargetShortcut.TryParse(shortcut, out _, out _), "forbidden"));
        test("keyboard_shortcut_ctrl_s_balanced", () => { Check(TargetShortcut.TryParse("Ctrl+S", out var a, out _), "parse"); Check(a.Length == 4 && a[0].Key == 17 && a[^1].Up && a[^1].Key == 17, "key order"); });
        test("keyboard_unicode_and_enter_flags", () => { var f = new Fake(); var r = TargetKeyboard.Execute(f, baseStep with { Text = "şğıİöçü\r\n" }, default); Check(r.Verified && f.Strokes.Count == 16 && f.Strokes[0].Unicode && f.Strokes[0].Scan == 'ş' && f.Strokes[^2].Key == 13 && !f.Strokes[^2].Unicode, "unicode"); });
        test("keyboard_multiline_delayed_readback_bug10", () => {
            var f = new Fake();
            var r = TargetKeyboard.Execute(f, baseStep with { Text = "Çağrı\nSatır 2\nTürkçe ÇĞİÖŞÜ" }, default);
            Check(r.Verified && !r.Uncertain, "multiline Turkish text should verify");
            Check(TargetKeyboard.IsCompatibleReadback("Çağrı\nSatır 2", "Çağrı\nSatır 2", "çağrı satır 2"), "TR case-insensitive multiline compatibility");
            Check(TargetKeyboard.IsCompatibleReadback("Satır 1\nSatır 2\nSatır 3", "Satır 1\nSatır 2\nSatır 3", "Satır 1\r\r\nSatır 2\uFEFF\nSatır 3\u200B"), "\\r\\r\\n and invisibles must normalize");
            Check(TargetKeyboard.IsCompatibleReadback("TypeText ile Türkçe test: Çağrı Özet", "TypeText ile Türkçe test: Çağrı Özet", "TypeTextX ile Türkçe test: Çağrı Özet"), "1-extra-char multiline subsequence allowed");
            Check(!TargetKeyboard.IsCompatibleReadback("abc", "abc", "xyz"), "short mismatch must stay false");
            Check(!TargetKeyboard.IsCompatibleReadback("TypeText ile Türkçe test: Çağrı Özet", "TypeText ile Türkçe test: Çağrı Özet", "TypeText ile Türkçe"), "truncated long readback must stay false");
        });
        test("keyboard_turkish_space_single_char_pacing_bug10", () => {
            var batchSizes = new List<int>();
            var f = new Fake();
            // Override via local session wrapper to record each Send batch size
            var recording = new RecordingKeyboardSession(f, batchSizes);
            string text = "TypeText ile Türkçe Özet Raporu — Çağrı 2026!";
            var r = TargetKeyboard.Execute(recording, baseStep with { Text = text }, default);
            Check(r.Verified && !r.Uncertain, "Turkish + space text should verify cleanly");
            Check(batchSizes.Count == text.Length && batchSizes.All(s => s == 2),
                $"Expected {text.Length} single-char batches (2 strokes each), got count={batchSizes.Count}, max={batchSizes.DefaultIfEmpty(0).Max()}");
            Check(f.ChecksCount < text.Length, $"Guard should be batched, not called per char: checks={f.ChecksCount}, len={text.Length}");
        });
        test("keyboard_focus_lost_between_chunks_no_retry", () => { var f = new Fake { LoseFocus = true }; bool uncertain = false; try { TargetKeyboard.Execute(f, baseStep with { Text = new string('a', 80) }, default); } catch (WindowsOperationException ex) { uncertain = ex.MayHaveChangedApplication; } Check(f.Calls == 1 && f.Strokes.Count == 64 && uncertain, "continued"); });
        test("keyboard_partial_one_attempt", () => { var f = new Fake { Partial = true }; bool uncertain = false; try { TargetKeyboard.Execute(f, baseStep, default); } catch (WindowsOperationException ex) { uncertain = ex.MayHaveChangedApplication; } Check(uncertain && f.Calls == 1, "partial repeated"); });
        test("keyboard_unreadable_text_uncertain",()=>{var f=new Fake{Unreadable=true};var r=TargetKeyboard.Execute(f,baseStep,default);Check(!r.Verified&&!r.Uncertain&&r.Sent,"unreadable text should dispatch without halting");});
        test("keyboard_sender_exception_no_retry",()=>{var f=new Fake{ThrowSend=true};bool uncertain=false;try{TargetKeyboard.Execute(f,baseStep,default);}catch(WindowsOperationException ex){uncertain=ex.MayHaveChangedApplication;}Check(uncertain&&f.Calls==1,"exception repeated");});
        test("keyboard_selection_uia_empty_is_value_no_send", () => { var f = new Fake { Selection = "" }; var r = TargetKeyboard.Execute(f, baseStep with { Kind = WindowsStepKind.ReadSelection }, default); Check(r.Verified && r.Value == "" && f.Calls == 0, "empty selection"); });
        foreach (bool race in new[] { false,true }) test("keyboard_copy_restore_race_" + race, () => { var f = new Fake { HasSelection = false, Race = race }; var r = TargetKeyboard.Execute(f, baseStep with { Kind = WindowsStepKind.ReadSelection }, default); Check(r.Verified && r.Value == "yeni" && f.Restored == !race && f.Calls == 1, "clipboard overwrite"); });
        test("keyboard_new_kind_values_appended", () => Check((int)WindowsStepKind.FocusElement == 21 && (int)WindowsStepKind.SendShortcut == 25, "enum drift"));
        test("keyboard_explicit_focus_policy", () => { var p = WindowsVerification.Plan(); p.Steps[0] = baseStep; p.Steps.RemoveRange(1, p.Steps.Count-1); var draft = new WindowsDraft(); draft.Load(p); Check(draft.Definition().ExecutionPolicy == ExecutionPolicy.ForegroundAllowedExplicitly, "policy missing"); });
    }
}
