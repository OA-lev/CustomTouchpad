/*
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace CustomTouchpad
{
    public class MakroAdimi
    {
        public string AutomationId { get; set; }
        public string ElementName { get; set; } 
        public int WaitAfterMs { get; set; } = 80; 
        public bool ForceMinimize { get; set; } = false; 
    }

    public class MakroAyari
    {
        public List<MakroAdimi> Adimlar { get; set; } = new List<MakroAdimi>();
    }

    public static class MakroEngine
    {
        // Hedef pencereleri arkaya gömmek için Z-Order ayarı
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_BOTTOM = (IntPtr)1;
        private const uint SWP_NO_RESIZE_MOVE_ACTIVATE = 0x0013; 

        private static readonly Dictionary<string, Dictionary<string, MakroAyari>> AyarHavuzu = 
            new Dictionary<string, Dictionary<string, MakroAyari>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "firefox", new Dictionary<string, MakroAyari>(StringComparer.OrdinalIgnoreCase)
                    {
                        { 
                            "V_MAREKTI", new MakroAyari 
                            { 
                                Adimlar = new List<MakroAdimi> 
                                { 
                                    new MakroAdimi { ElementName = "Yeni sekme aç (Ctrl+T)", ForceMinimize = true } 
                                } 
                            } 
                        }
                    }
                }
            };

        // ELEMANI DİNAMİK OLARAK BEKLEYEN METOT
        private static AutomationElement OgeyiDinamikBekle(AutomationElement anaPencere, string isimEn, string isimTr, int maxBeklemeMs)
        {
            AutomationElement oge = null;
            Stopwatch sw = Stopwatch.StartNew();
            
            while (sw.ElapsedMilliseconds < maxBeklemeMs)
            {
                oge = anaPencere.FindFirstDescendant(cf => cf.ByName(isimEn).Or(cf.ByName(isimTr)));
                if (oge != null) break; 
                Thread.Sleep(150); 
            }
            
            return oge;
        }

        public static void Tetikle(string jestAdi)
        {
            try
            {
                if (jestAdi == "CATI_MAKROSU")
                {
                    Console.WriteLine("[JAMOVI OPERASYONU]: Çatı jesti algılandı!");
                    Console.Out.Flush();

                    Process[] processes = Process.GetProcessesByName("jamovi");
                    if (processes.Length == 0)
                    {
                        Process.Start(new ProcessStartInfo { FileName = "jamovi", UseShellExecute = true });
                        Thread.Sleep(5000); 
                        processes = Process.GetProcessesByName("jamovi");
                    }

                    // İLK KODDAKİ MANTIK
                    Process anaSurec = null;
                    foreach (var p in processes)
                    {
                        // MainWindowHandle'ı olan asıl arayüz sürecini buluyoruz
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            anaSurec = p;
                            break;
                        }
                    }

                    // Bulamazsa ilk sürece odaklan
                    if (anaSurec == null && processes.Length > 0) 
                        anaSurec = processes[0];

                    if (anaSurec != null)
                    {
                        int processId = anaSurec.Id;
                        IntPtr hedefHwnd = anaSurec.MainWindowHandle;

                        using (var automation = new UIA3Automation())
                        {
                            using (var app = FlaUI.Core.Application.Attach(processId))
                            {
                                // GetMainWindow ağacı
                                var anaPencere = app.GetMainWindow(automation);
                                if (anaPencere != null)
                                {
                                    anaPencere.Focus();
                                    Thread.Sleep(300);
                                    
                                    // --- 1. ADIM: ANALYSES ---
                                    var analysesTab = OgeyiDinamikBekle(anaPencere, "Analyses", "Analizler", 5000);
                                    
                                    if (analysesTab != null)
                                    {
                                        if (analysesTab.Patterns.Invoke.IsSupported) analysesTab.Patterns.Invoke.Pattern.Invoke();
                                        else analysesTab.Click();
                                        
                                        // --- 2. ADIM: REGRESSION ---
                                        var regressionBtn = OgeyiDinamikBekle(anaPencere, "Regression", "Regresyon", 2000);
                                        
                                        if (regressionBtn != null)
                                        {
                                            if (regressionBtn.Patterns.Invoke.IsSupported) regressionBtn.Patterns.Invoke.Pattern.Invoke();
                                            else regressionBtn.Click();

                                            // --- 3. ADIM: CORRELATION MATRIX ---
                                            var correlationBtn = OgeyiDinamikBekle(anaPencere, "Correlation Matrix", "Korelasyon Matrisi", 2000);
                                            
                                            if (correlationBtn != null)
                                            {
                                                if (correlationBtn.Patterns.Invoke.IsSupported) correlationBtn.Patterns.Invoke.Pattern.Invoke();
                                                else correlationBtn.Click();

                                                // Minimize yerine arkaya sabitleme yapıyoruz
                                                if (hedefHwnd != IntPtr.Zero) 
                                                {
                                                    SetWindowPos(hedefHwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NO_RESIZE_MOVE_ACTIVATE);
                                                }

                                                Console.WriteLine("[JAMOVI BAŞARISI]: Analyses -> Regression -> Correlation Matrix sessizce tetiklendi!");
                                                Console.Out.Flush();
                                            }
                                        }
                                    }
                                    else
                                    {
                                        Console.WriteLine("[HATA]: Analyses sekmesi bulunamadı! Jamovi arayüz ağacı kilitlendi.");
                                        Console.Out.Flush();
                                    }
                                }
                            }
                        }
                    }
                    return;
                }

                // -----------------------------------------------------------------
                // STANDART ERGONOMİK SÖZLÜK TABANLI DÖNGÜ (Firefox vb.)
                foreach (var programKvp in AyarHavuzu)
                {
                    string prosesAdi = programKvp.Key;
                    var jestler = programKvp.Value;

                    if (jestler.TryGetValue(jestAdi, out var makroAyari))
                    {
                        Process[] processes = Process.GetProcessesByName(prosesAdi);
                        if (processes.Length > 0)
                        {
                            int processId = processes[0].Id;
                            IntPtr hedefHwnd = processes[0].MainWindowHandle;

                            using (var automation = new UIA3Automation())
                            {
                                using (var app = FlaUI.Core.Application.Attach(processId))
                                {
                                    var anaPencere = app.GetMainWindow(automation);
                                    if (anaPencere != null)
                                    {
                                        anaPencere.Focus();
                                        Thread.Sleep(200);

                                        foreach (var adim in makroAyari.Adimlar)
                                        {
                                            AutomationElement hedefElement = null;

                                            if (!string.IsNullOrEmpty(adim.AutomationId))
                                            {
                                                hedefElement = anaPencere.FindFirstDescendant(cf => cf.ByAutomationId(adim.AutomationId));
                                            }
                                            else if (!string.IsNullOrEmpty(adim.ElementName))
                                            {
                                                hedefElement = anaPencere.FindFirstDescendant(cf => cf.ByName(adim.ElementName));
                                            }

                                            if (hedefElement != null)
                                            {
                                                if (hedefElement.Patterns.Invoke.IsSupported)
                                                    hedefElement.Patterns.Invoke.Pattern.Invoke();
                                                else
                                                    hedefElement.Click();

                                                if (adim.ForceMinimize && hedefHwnd != IntPtr.Zero)
                                                {
                                                    SetWindowPos(hedefHwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NO_RESIZE_MOVE_ACTIVATE);
                                                }

                                                Thread.Sleep(adim.WaitAfterMs);
                                            }
                                            else
                                            {
                                                break; 
                                            }
                                        }

                                        Console.WriteLine($"[MAKRO ENJEKSİYONU]: '{prosesAdi}' bağımsız olarak arka planda tetiklendi!");
                                        Console.Out.Flush();
                                    }
                                }
                            }
                            break; 
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MOTOR HATASI]: Operasyon sırasında hata oluştu: {ex.Message}");
                Console.Out.Flush();
            }
        }
    }
}
*/