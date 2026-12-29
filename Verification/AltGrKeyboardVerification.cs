using System.Runtime.InteropServices;
namespace CustomTouchpad;
internal static class AltGrKeyboardVerification
{
    private sealed class Fake : IAltGrKeyboardHooks {
        internal int Installed, Removed, Forwarded; internal bool Fail;
        internal AltGrKeyboardHookProc? Callback;
        public IntPtr Install(AltGrKeyboardHookProc callback) { Installed++; Callback = callback; return Fail ? IntPtr.Zero : (IntPtr)5; }
        public void Remove(IntPtr hook) { Removed++; Callback = null; }
        public IntPtr Next(IntPtr hook, int code, IntPtr message, IntPtr data) { Forwarded++; return (IntPtr)7; }
    }
    internal static void RunCases(Action<string, Action> test, string folder)
    {
        void Check(bool ok, string reason) => WindowsFixesVerification.Check(ok, reason);
        foreach (string ending in new[] { "escape", "stop", "timeout", "editor-close", "macro-change" }) {
            test("fix10_continuous_keyboard_cleanup_" + ending, () => {
                var native = new Fake(); using var capture = new AltGrKeyboardCapture(() => { }, native);
                var gate = new AltGrSelectionGate(); gate.Arm(); capture.Start(false);
                for (int i = 0; i < 2; i++) { gate.LeftDown(true, true); gate.Complete(true); gate.LeftUp(); }
                Check(gate.Armed && capture.Installed && native.Installed == 1 && native.Removed == 0, "Hook restarted between picks");
                gate.Touch(0); Check(gate.Expired(120000), "Timeout not reached");
                gate.Cancel(); capture.Stop();
                Check(!gate.Armed && !capture.Installed && native.Removed == 1, "Session cleanup leaked hook");
            });
        }
        test("fix7_keyboard_hook_only_explicit_start_and_idempotent_stop", () => {
            var native = new Fake(); using var capture = new AltGrKeyboardCapture(() => { }, native);
            Check(native.Installed == 0 && !capture.Installed, "Installed outside selection");
            capture.Start(false); capture.Start(false); Check(native.Installed == 1 && capture.Installed, "Duplicate hook");
            capture.Stop(); capture.Stop(); Check(native.Removed == 1 && !capture.Installed, "Hook leaked");
        });
        test("fix7_keyboard_hook_failed_install_cleanup", () => {
            var native = new Fake { Fail = true }; using var capture = new AltGrKeyboardCapture(() => { }, native);
            try { capture.Start(false); } catch (InvalidOperationException) { }
            Check(!capture.Installed && !capture.RightAltDown && native.Removed == 0, "Failed installation retained state");
        });
        test("fix7_keyboard_filter_only_right_alt_and_synthetic_ctrl", () => {
            var filter = new AltGrKeyboardFilter();
            Check(!filter.Process(0x104,0xA5,0x38,1), "Unarmed key swallowed"); filter.Arm();
            Check(filter.Process(0x100,0xA2,0x21D,0), "Synthetic Ctrl down leaked");
            Check(filter.Process(0x104,0xA5,0x38,1) && filter.RightAltDown, "Right Alt not tracked");
            Check(!filter.Process(0x100,0xA2,0x1D,0) && !filter.Process(0x101,0xA2,0x1D,0), "Real Ctrl swallowed");
            Check(!filter.Process(0x104,0xA4,0x38,0) && !filter.Process(0x100,0x51,0x10,0), "Other key swallowed");
            Check(filter.Process(0x105,0xA5,0x38,1) && !filter.RightAltDown && filter.Process(0x101,0xA2,0x21D,0), "Release leaked");
            filter.Stop(); Check(!filter.Process(0x104,0xA5,0x38,1), "Post-selection AltGr swallowed");
        });
        foreach (uint flags in new uint[] { 0, 0x10, 0x11 }) {
            uint bits = flags;
            test("fix11_right_alt_flags_" + bits, () => {
                var f = new AltGrKeyboardFilter(); f.Arm();
                Check(f.Process(0x104, 0xA5, 0x38, bits) && f.RightAltDown, "AltGr down leaked");
                Check(f.Process(0x105, 0xA5, 0x38, bits | 0x80) && !f.RightAltDown, "AltGr up leaked");
            });
        }
        test("fix11_generic_alt_marked_companion_and_real_ctrl", () => {
            var f = new AltGrKeyboardFilter(); f.Arm();
            Check(f.Process(0x100, 0x11, 0x21D, 0), "Companion down leaked");
            Check(f.Process(0x104, 0x12, 0x38, 0x10), "Unextended generic AltGr leaked");
            Check(!f.Process(0x100, 0xA2, 0x1D, 0x10), "Injected real Ctrl swallowed");
            Check(!f.Process(0x101, 0xA2, 0x1D, 0x90), "Real Ctrl up swallowed");
            Check(!f.Process(0x104, 0xA4, 0x38, 0), "Left Alt swallowed");
            Check(f.Process(0x105, 0x12, 0x38, 0x90) && f.Process(0x101, 0x11, 0x21D, 0), "Release pair leaked");
            Check(!f.Process(0x104, 0x12, 0x38, 0x10), "Ambiguous generic Alt swallowed without evidence");
        });
        foreach (uint scan in new uint[] { 0x138, 0xE038 }) {
            uint code = scan;
            test("fix11_generic_alt_extended_scan_" + code, () => {
                var f = new AltGrKeyboardFilter(); f.Arm();
                Check(f.Process(0x104, 0x12, code, 0x10) && f.Process(0x105, 0x12, code, 0x90), "Extended scan leaked");
            });
        }
        test("fix11_generic_preheld_release_without_extended_flag", () => {
            var f = new AltGrKeyboardFilter(); f.Arm(true);
            Check(!f.Process(0x105, 0x12, 0x38, 0x90) && !f.RightAltDown, "Preheld generic AltGr release swallowed (stuck key)");
            f.Stop(); Check(!f.Process(0x104, 0xA5, 0x38, 0x10), "Stopped hook consumed input");
        });
        foreach (bool caption in new[] { false, true }) {
            bool label = caption;
            test("fix11_overlay_no_activation_" + label, () => {
                using var form = new AltGrWindowPicker.OverlayForm(label);
                Check(form.NoActivation && (form.ExtendedStyle & 0x080000A0) == 0x080000A0
                    && !form.ShowInTaskbar && !form.IsHandleCreated, "Overlay activation flags changed");
            });
        }
        test("fix7_keyboard_dispose_cancel_error_remove", () => {
            foreach (string ending in new[] { "selection", "cancel", "error", "dispose" }) {
                var native = new Fake(); var capture = new AltGrKeyboardCapture(() => { }, native); capture.Start(false);
                if (ending == "dispose") capture.Dispose(); else capture.Stop();
                Check(native.Installed == 1 && native.Removed == 1 && !capture.Installed, "Hook leak: " + ending);
            }
        });
        test("fix7_keyboard_native_callback_and_negative_code_forward", () => {
            var native = new Fake(); using var capture = new AltGrKeyboardCapture(() => { }, native); capture.Start(false);
            Check(native.Callback!(-1,IntPtr.Zero,IntPtr.Zero) == (IntPtr)7, "Negative hook code swallowed");
            IntPtr memory = Marshal.AllocHGlobal(32);
            try {
                for(int i=0;i<32;i++) Marshal.WriteByte(memory,i,0);
                Marshal.WriteInt32(memory,0,0xA5); Marshal.WriteInt32(memory,4,0x38); Marshal.WriteInt32(memory,8,1);
                Check(native.Callback!(0,(IntPtr)0x104,memory) == (IntPtr)1 && capture.RightAltDown, "Callback not consumed");
            } finally { Marshal.FreeHGlobal(memory); }
        });
        test("fix7_preexisting_alt_release_is_forwarded", () => {
            var f = new AltGrKeyboardFilter(); f.Arm(true);
            Check(f.RightAltDown && !f.Process(0x105,0xA5,0x38,1) && !f.RightAltDown, "Unpaired release swallowed");
        });
        test("altgr_preexisting_companion_ctrl_release_is_forwarded", () => {
            var f = new AltGrKeyboardFilter(); f.Arm(true);
            Check(!f.Process(0x101, 0xA2, 0x21D, 0), "Preheld companion Ctrl release swallowed (stuck Left Ctrl)");
            Check(f.Process(0x100, 0xA2, 0x21D, 0), "New companion Ctrl press leaked");
            Check(f.Process(0x101, 0xA2, 0x21D, 0), "Paired companion Ctrl release leaked");
        });
    }
}
