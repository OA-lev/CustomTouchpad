#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class StaLifecycleVerification
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int DwmwaCloaked = 14;

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    private static long GetExStyle(IntPtr hwnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64() : GetWindowLong32(hwnd, GwlExStyle);

    private static int GetCloakedState(IntPtr hwnd)
    {
        try
        {
            return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 ? cloaked : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 3000, int pollMs = 15)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Application.DoEvents();
            if (condition()) return true;
            Thread.Sleep(pollMs);
        }
        Application.DoEvents();
        return condition();
    }

    public static int Run()
    {
        Control.CheckForIllegalCrossThreadCalls = true;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var threadExceptions = new List<Exception>();
        ThreadExceptionEventHandler handler = (_, e) =>
        {
            lock (threadExceptions) threadExceptions.Add(e.Exception);
        };
        Application.ThreadException += handler;

        int passed = 0;
        int failed = 0;

        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        void Case(string name, Action test)
        {
            int beforeCount;
            lock (threadExceptions) beforeCount = threadExceptions.Count;
            try
            {
                test();
                lock (threadExceptions)
                {
                    if (threadExceptions.Count > beforeCount)
                        throw new InvalidOperationException("Unhandled UI thread exception: " + threadExceptions[beforeCount].Message);
                }
                passed++;
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        WebSettingsForm? form = null;
        try
        {
            form = new WebSettingsForm(new BridgeRouter(), () => { }, skipWebViewInit: true)
            {
                Size = new Size(420, 300),
                MinimumSize = new Size(200, 150),
                StartPosition = FormStartPosition.Manual,
                Location = new Point(40, 40),
                Opacity = 0.95
            };

            Case("sta_picker_suspend_and_restore_cycle", () =>
            {
                form.Show();
                Check(WaitUntil(() => form.IsHandleCreated && IsWindowVisible(form.Handle) && !IsIconic(form.Handle)),
                    "WebSettingsForm did not become visible in Normal state.");

                form.SuspendForElementPicker(true);
                Check(WaitUntil(() => IsIconic(form.Handle) && !form.ShowInTaskbar && form.CurrentPickerHud != null),
                    "SuspendForElementPicker(true) did not minimize, hide from taskbar, and show HUD.");

                var hud = form.CurrentPickerHud!;
                Check(WaitUntil(() => hud.IsHandleCreated && IsWindowVisible(hud.Handle)),
                    "PickerMiniHudForm did not become visible.");
                long hudExStyle = GetExStyle(hud.Handle);
                Check((hudExStyle & WsExNoActivate) != 0,
                    $"PickerMiniHudForm missing WS_EX_NOACTIVATE (exStyle=0x{hudExStyle:X}).");

                form.SuspendForElementPicker(false);
                Check(WaitUntil(() => !IsIconic(form.Handle) && IsWindowVisible(form.Handle) && form.ShowInTaskbar && form.CurrentPickerHud == null),
                    "SuspendForElementPicker(false) did not fully restore window and close HUD.");
                Check(GetCloakedState(form.Handle) == 0,
                    "Restored WebSettingsForm remained DWM-cloaked.");
            });

            Case("sta_background_thread_suspend_and_restore_no_cross_thread_deadlock", () =>
            {
                if (IsIconic(form.Handle))
                {
                    form.SuspendForElementPicker(false);
                    WaitUntil(() => !IsIconic(form.Handle));
                }

                var suspendTask = Task.Run(() => form.SuspendForElementPicker(true));
                Check(WaitUntil(() => suspendTask.IsCompleted && IsIconic(form.Handle) && !form.ShowInTaskbar),
                    "Background SuspendForElementPicker(true) did not marshal cleanly to UI thread.");

                var restoreTask = Task.Run(() => form.SuspendForElementPicker(false));
                Check(WaitUntil(() => restoreTask.IsCompleted && !IsIconic(form.Handle) && IsWindowVisible(form.Handle) && form.ShowInTaskbar),
                    "Background SuspendForElementPicker(false) left window stuck minimized or threw cross-thread error.");
            });

            Case("sta_minimize_tray_restore_roundtrip", () =>
            {
                form.WindowState = FormWindowState.Minimized;
                form.ShowInTaskbar = false;
                Check(WaitUntil(() => IsIconic(form.Handle) && !form.ShowInTaskbar),
                    "Window did not enter minimized tray state.");

                form.ShowInTaskbar = true;
                form.WindowState = FormWindowState.Normal;
                form.Activate();
                Check(WaitUntil(() => !IsIconic(form.Handle) && IsWindowVisible(form.Handle) && form.ShowInTaskbar),
                    "Window failed to restore from minimized tray state.");
            });

            Case("sta_picker_hud_does_not_steal_foreground_focus", () =>
            {
                using var dummy = new Form
                {
                    Text = "STA Focus Anchor",
                    Size = new Size(280, 180),
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(520, 60)
                };
                using var hud = new PickerMiniHudForm(() => { });

                dummy.Show();
                dummy.Activate();
                bool dummyFocused = WaitUntil(() => dummy.IsHandleCreated && GetForegroundWindow() == dummy.Handle, 800);

                hud.Show();
                Check(WaitUntil(() => hud.IsHandleCreated && IsWindowVisible(hud.Handle)),
                    "Standalone PickerMiniHudForm did not become visible.");

                long hudExStyle = GetExStyle(hud.Handle);
                Check((hudExStyle & WsExNoActivate) != 0,
                    $"Standalone PickerMiniHudForm missing WS_EX_NOACTIVATE (exStyle=0x{hudExStyle:X}).");

                Application.DoEvents();
                IntPtr fg = GetForegroundWindow();
                Check(fg != hud.Handle,
                    $"PickerMiniHudForm stole foreground focus (fg=0x{fg:X}, hud=0x{hud.Handle:X}, dummy=0x{dummy.Handle:X}, dummyFocused={dummyFocused}).");
                if (dummyFocused)
                {
                    Check(fg == dummy.Handle,
                        $"PickerMiniHudForm displaced foreground focus from anchor window (fg=0x{fg:X}, dummy=0x{dummy.Handle:X}).");
                }

                hud.Close();
                dummy.Close();
            });
        }
        finally
        {
            Application.ThreadException -= handler;
            try
            {
                if (form != null && !form.IsDisposed)
                {
                    form.Close();
                    form.Dispose();
                }
            }
            catch { }
        }

        Console.WriteLine($"SUMMARY {passed}/{passed + failed} PASS");
        return failed == 0 ? 0 : 1;
    }
}
