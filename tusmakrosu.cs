using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms; // Classic SendKeys dispatch
using System.Linq; // Added for OrderBy
using System.Threading.Tasks; // Added for async Task management

namespace CustomTouchpad
{
    // Legacy compatibility module; active macros are executed by WindowsMacroRuntime.
    public class MakroYoneticisi
    {
        // Cooldown-guarded macro engine
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        // Win32 flags
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x80000;
        private const uint LWA_ALPHA = 0x2;

        private const int SW_SHOWMAXIMIZED = 3;
        private const int SW_RESTORE = 9;
        private const int SW_MINIMIZE = 6;

        // Cooldown guard to prevent repeated triggering
        private static readonly Stopwatch _nadasKronometresi = new Stopwatch();
        private const int NadasSuresiMs = 500; // 500 ms cooldown after a successful dispatch
        private volatile bool _isExecuting = false;

        public void makroyu_atesle(string jestAdi)
        {
            // 1. Cooldown guard: ignore triggers until the 500 ms rest period expires
            if (_nadasKronometresi.IsRunning && _nadasKronometresi.ElapsedMilliseconds < NadasSuresiMs)
            {
                Console.WriteLine($"[COOLDOWN GUARD]: Cooldown not elapsed. Remaining: {NadasSuresiMs - _nadasKronometresi.ElapsedMilliseconds}ms");
                return;
            }

            // 2. Re-entrancy guard: skip if an execution is already in progress
            if (_isExecuting) return;

            _isExecuting = true;
            Console.WriteLine($"[ENGINE]: Entered dispatch routine for gesture '{jestAdi}'.");

            // Run process lookup and key dispatch on a background task to avoid blocking the UI thread
            Task.Run(() =>
            {
                bool makroTetiklendiMi = false;
                bool uygulamaAcikBulunamadi = false;
                string bulunamayanUygulamaAdi = "";

                try
                {
                    IntPtr previousForegroundHwnd = GetForegroundWindow();

                    // Scan configured applications to find bindings for this gesture
                    if (AyarlarYoneticisi.AktifAyarlar.uygulamalar == null) return;

                    foreach (var uygulamaKvp in AyarlarYoneticisi.AktifAyarlar.uygulamalar)
                    {
                        string hedefUygulama = uygulamaKvp.Key; // e.g. "firefox", "notepad"
                        var jestler = uygulamaKvp.Value;

                        if (jestler.ContainsKey(jestAdi))
                        {
                            var hedefAyar = jestler[jestAdi];
                            if (!hedefAyar.genel_ayarlar.aktif_mi) continue;

                            string temizHedefUygulama = hedefUygulama;
                            if (temizHedefUygulama.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                temizHedefUygulama = temizHedefUygulama.Substring(0, temizHedefUygulama.Length - 4);
                            }

                            Process[] surecler = Process.GetProcessesByName(temizHedefUygulama);
                            if (surecler.Length == 0)
                            {
                                uygulamaAcikBulunamadi = true;
                                bulunamayanUygulamaAdi = hedefUygulama;
                                Console.WriteLine($"[ENGINE WARN]: Target application '{hedefUygulama}' is not running.");
                                continue;
                            }

                            // Multi-process lookup: skip background/renderer processes and pick the one with a valid main window handle
                            IntPtr handle = IntPtr.Zero;
                            foreach (var proc in surecler)
                            {
                                try
                                {
                                    if (!proc.HasExited && proc.MainWindowHandle != IntPtr.Zero)
                                    {
                                        handle = proc.MainWindowHandle;
                                        break;
                                    }
                                }
                                catch { }
                            }

                            if (handle != IntPtr.Zero)
                            {
                                // Collect shortcut key sequences
                                string gonderilecekTus = "";
                                foreach (var plan in hedefAyar.infaz_plani.OrderBy(p => p.oncelik))
                                {
                                    if (plan.tip == "kisayol" && !string.IsNullOrEmpty(plan.tus))
                                    {
                                        gonderilecekTus += plan.tus;
                                    }
                                }

                                if (string.IsNullOrEmpty(gonderilecekTus)) continue;

                                string finalTus = gonderilecekTus;
                                IntPtr finalHandle = handle;

                                // If the target window is already in the foreground, send keys without switching focus
                                if (finalHandle == previousForegroundHwnd)
                                {
                                    Console.WriteLine($"[ACTIVE CHECK]: {hedefUygulama} is already focused. Sending keys...");
                                    RunInSTAWithTimeout(() => SendKeys.SendWait(finalTus), 2000);
                                    
                                    _nadasKronometresi.Restart();
                                    makroTetiklendiMi = true;
                                    return; 
                                }

                                bool orijinalindeTamEkranMi = false;
                                try { orijinalindeTamEkranMi = IsZoomed(finalHandle); } catch { }

                                int disableValue = 1; 
                                try { DwmSetWindowAttribute(finalHandle, DWMWA_TRANSITIONS_FORCEDISABLED, ref disableValue, sizeof(int)); } catch { }

                                int eskiStil = 0;
                                try
                                {
                                    eskiStil = GetWindowLong(finalHandle, GWL_EXSTYLE);
                                    SetWindowLong(finalHandle, GWL_EXSTYLE, eskiStil | WS_EX_LAYERED);
                                    SetLayeredWindowAttributes(finalHandle, 0, 3, LWA_ALPHA);
                                }
                                catch { }

                                try
                                {
                                    if (orijinalindeTamEkranMi) ShowWindow(finalHandle, SW_SHOWMAXIMIZED);
                                    else ShowWindow(finalHandle, SW_RESTORE);
                                }
                                catch { }
                                
                                try { SetForegroundWindow(finalHandle); } catch { }
                                Thread.Sleep(45); 

                                // Run SendKeys.SendWait on an STA thread with a 2-second timeout to prevent hangs
                                Console.WriteLine($"[ENGINE]: Sending keys to '{hedefUygulama}': {finalTus}");
                                RunInSTAWithTimeout(() => SendKeys.SendWait(finalTus), 2000);
                                
                                Thread.Sleep(15); 

                                try
                                {
                                    SetLayeredWindowAttributes(finalHandle, 0, 255, LWA_ALPHA);
                                    SetWindowLong(finalHandle, GWL_EXSTYLE, eskiStil);
                                }
                                catch { }

                                if (hedefAyar.genel_ayarlar.islem_bitince_arkaya_gom)
                                {
                                    try
                                    {
                                        if (orijinalindeTamEkranMi) ShowWindow(finalHandle, SW_SHOWMAXIMIZED);
                                        ShowWindow(finalHandle, SW_MINIMIZE);
                                    }
                                    catch { }
                                    
                                    int enableValue = 0;
                                    try { DwmSetWindowAttribute(finalHandle, DWMWA_TRANSITIONS_FORCEDISABLED, ref enableValue, sizeof(int)); } catch { }

                                    if (previousForegroundHwnd != IntPtr.Zero)
                                    {
                                        try { SetForegroundWindow(previousForegroundHwnd); } catch { }
                                    }
                                }
                                else
                                {
                                    int enableValue = 0;
                                    try { DwmSetWindowAttribute(finalHandle, DWMWA_TRANSITIONS_FORCEDISABLED, ref enableValue, sizeof(int)); } catch { }
                                }

                                Console.WriteLine($"[SUCCESS]: Sent keys to background window '{hedefUygulama}': {finalTus}");
                                
                                _nadasKronometresi.Restart();
                                makroTetiklendiMi = true;
                                return; 
                            }
                            else
                            {
                                Console.WriteLine($"[ENGINE WARN]: Process '{hedefUygulama}' is running, but no valid MainWindowHandle was found.");
                                uygulamaAcikBulunamadi = true;
                                bulunamayanUygulamaAdi = hedefUygulama;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR]: Background dispatch task failed: " + ex.Message);
                }
                finally
                {
                    _isExecuting = false;
                    // Play a soft warning tone if none of the target applications were available
                    if (!makroTetiklendiMi && uygulamaAcikBulunamadi)
                    {
                        Console.WriteLine($"[ENGINE INFO]: Macro canceled because '{bulunamayanUygulamaAdi}' was not running or had no window handle.");
                        try { CanvasForm.PlaySoftErrorPop(); } catch { }
                    }
                }
            });
        }

        // Guarded STA thread wrapper so SendKeys.SendWait does not deadlock the caller
        private void RunInSTAWithTimeout(Action action, int timeoutMs)
        {
            Thread thread = new Thread(() =>
            {
                try
                {
                    Program.KendiGonderdigimizTusMu = true; // Mark injected input so our own hooks ignore it
                    action();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[STA THREAD ERROR]: Macro dispatch failed: {ex.Message}");
                }
                finally
                {
                    Program.KendiGonderdigimizTusMu = false; // Reset injected input flag
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            
            // Continue safely if the dispatch does not complete within timeoutMs
            if (!thread.Join(timeoutMs))
            {
                Console.WriteLine($"[ENGINE WARN]: Macro dispatch timed out after {timeoutMs}ms and was aborted.");
                try { thread.Interrupt(); } catch { }
                Program.KendiGonderdigimizTusMu = false; // Safety cleanup
            }
        }
    }
}