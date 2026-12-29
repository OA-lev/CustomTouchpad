using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading;
using System.Linq;



namespace CustomTouchpad
{


    // TIKLAMALARI GEÇİREN TUVAL (LAYERED WINDOW)
    public partial class CanvasForm : Form
    {
        private Bitmap _canvas; private Graphics _gfx;
        
        private System.Windows.Forms.Timer _liftTimer;
        
        
        public bool EgitimModundaMi { get; private set; }
        public string EgitilenJestAdi = "";
        

        private List<GestureTemplate> _templates = GestureLibrary.GetTemplates();
        
        private bool _isFingerDown = false;
        public bool IsFingerDown => _isFingerDown;

        // Kenar Sürgü Modülatör Alanları

        // Neon HUD Arayüzü Alanları
        private int _hudMode = 0; // 0: Yok, 1: Volume, 2: Brightness, 3: CustomMacro
        private float _hudAlpha = 0f;
        private float _hudAnimTime = 0f;
        private int _hudValue = 50;
        private string _hudTitle = "";

        public DateTime LastTouchTime = DateTime.MinValue;
        private NotifyIcon _trayIcon; 

        private Pen _drawPen = new Pen(Color.Cyan, 3f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };

        // Animasyon ve Görselleştirme Değişkenleri
        private System.Windows.Forms.Timer _renderTimer;

        // Concurrency Lock and Safety Properties & Methods
        private DateTime _lockStartTimestamp = DateTime.MinValue;
        internal readonly EbruOverlayHost _ebru;
        public bool IsLocked => TapManager.IsRecordingTap;

        private void EnsureRenderTimer()
        {
            if (!_renderTimer.Enabled) _renderTimer.Start();
        }

        public void StartLockTimer()
        {
            _lockStartTimestamp = DateTime.Now;
            EnsureRenderTimer();
        }

        public void ResetLockTimer()
        {
            _lockStartTimestamp = DateTime.MinValue;
        }

        private void CheckSafetyTimeout()
        {
            if (_lockStartTimestamp != DateTime.MinValue)
            {
                double elapsed = (DateTime.Now - _lockStartTimestamp).TotalMilliseconds;
                if (elapsed > 3500)
                {
                    Console.WriteLine($"[SAFETY GUARD]: Lock lasted {elapsed:F0} ms. Force-releasing!");
                    ForceReleaseLock();
                }
            }
        }

        public void ForceReleaseLock()
        {
            _lockStartTimestamp = DateTime.MinValue;
            TapManager.ResetTapQueue();
            _ebru.CancelAll();
            ResetCanvas();
        }

        public void NotifyEbruTap() => _ebru.OnTapSplash();
        public void NotifyEbruTapResult(bool valid) => _ebru.OnTapResult(valid);
        public void NotifyEbruQuickSplash(bool valid = true) => _ebru.OnQuickActionSplash(valid);

        public CanvasForm(bool trayVisible = true)
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.TopMost = true;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.Manual;
            var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768); this.Location = new Point(workArea.Right - 280, workArea.Bottom - 280);
            this.Size = new Size(250, 250);
            this.BackColor = Color.Black;
            this.TransparencyKey = Color.Black; 
            this.DoubleBuffered = true; 

            _canvas = new Bitmap(250, 250); _gfx = Graphics.FromImage(_canvas); _gfx.Clear(Color.Black);
            _gfx.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            // Monoton temas ve tap sürelerini denetleyen hafif arayüz vuruşu.
            _liftTimer = new System.Windows.Forms.Timer(); _liftTimer.Interval = 50;
            _liftTimer.Tick += LiftTimer_Tick;

            _renderTimer = new System.Windows.Forms.Timer(); _renderTimer.Interval = 16;
            _renderTimer.Tick += RenderTimer_Tick;

            _ebru = new EbruOverlayHost(windowsEnabled: trayVisible);
            if (trayVisible) EbruAudioEngine.PlaybackEnabled = true;
            _trayIcon = new NotifyIcon() { Icon = AppIcons.ForMode(Program.Mode), Visible = trayVisible, Text = "CustomTouchpad" };
            InitializeInputAndTray();

            this.FormClosing += CanvasForm_FormClosing;
            this.SablonlariYenidenYukle();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 /* WS_EX_LAYERED */ | 0x20 /* WS_EX_TRANSPARENT */ | 0x80 /* WS_EX_TOOLWINDOW */ | 0x08000000 /* WS_EX_NOACTIVATE */;
                return cp;
            }
        }

        private void CanvasForm_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (!Program.Exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; this.Hide(); }
        }

        protected override void OnPaint(PaintEventArgs e) 
        { 
            if (this.Visible) 
            {
                FlushTrace();
                if (!_ebru.WindowsEnabled)
                    e.Graphics.DrawImageUnscaled(_canvas, 0, 0); 
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                // SICAK KOYU / KEHRİBAR KOMPAKT HUD KARTI
                if (_hudAlpha > 0f)
                {
                    float alphaRatio = _hudAlpha / 255f;
                    int curAlpha = (int)_hudAlpha;
                    bool dark = UiTheme.Dark;
                    Color accentColor = dark
                        ? ResolveHudAccentColor(_hudMode)
                        : _hudMode switch
                        {
                            2 => Color.FromArgb(146, 78, 14),  // Deep bronze (Brightness)
                            3 => Color.FromArgb(46, 52, 64),   // Deep charcoal (CustomMacro / DynamicBar)
                            _ => Color.FromArgb(30, 58, 95)    // Deep navy (Volume / AppAudio / Mic / AppSlider)
                        };
                    Rectangle rect = ComputeHudCardBounds();
                    float cx = rect.X + rect.Width / 2f;

                    Color cardBg = dark
                        ? Color.FromArgb((int)(HudBackgroundMaxAlpha * alphaRatio), 24, 21, 18)
                        : Color.FromArgb((int)(232 * alphaRatio), 250, 249, 247);
                    Color cardBorder = dark
                        ? Color.FromArgb((int)(88 * alphaRatio), accentColor)
                        : Color.FromArgb((int)(55 * alphaRatio), 28, 28, 30);

                    using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                    {
                        int radius = 14;
                        path.AddArc(rect.X, rect.Y, radius * 2, radius * 2, 180, 90);
                        path.AddArc(rect.Right - radius * 2, rect.Y, radius * 2, radius * 2, 270, 90);
                        path.AddArc(rect.Right - radius * 2, rect.Bottom - radius * 2, radius * 2, radius * 2, 0, 90);
                        path.AddArc(rect.X, rect.Bottom - radius * 2, radius * 2, radius * 2, 90, 90);
                        path.CloseAllFigures();

                        using (var bgBrush = new SolidBrush(cardBg))
                            e.Graphics.FillPath(bgBrush, path);

                        using (var borderPen = new Pen(cardBorder, 1.2f))
                            e.Graphics.DrawPath(borderPen, path);
                    }

                    // Vektörel İkon / Simetrik Dalga Halkası Çizimleri
                    if (_hudMode == 1) // Ses Düzeyi İkonu
                    {
                        float cy = rect.Y + 62f;
                        using (var iconPen = new Pen(Color.FromArgb(curAlpha, accentColor), 2.1f))
                        {
                            iconPen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                            iconPen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            iconPen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            PointF[] speakerPoints =
                            {
                                new(cx - 15f, cy - 7f),
                                new(cx - 8f, cy - 7f),
                                new(cx, cy - 14f),
                                new(cx, cy + 14f),
                                new(cx - 8f, cy + 7f),
                                new(cx - 15f, cy + 7f)
                            };
                            e.Graphics.DrawPolygon(iconPen, speakerPoints);

                            if (_hudValue > 0)
                                e.Graphics.DrawArc(iconPen, cx - 6f, cy - 11f, 22f, 22f, -45, 90);
                            if (_hudValue > 50)
                                e.Graphics.DrawArc(iconPen, cx - 10f, cy - 17f, 34f, 34f, -45, 90);
                        }
                    }
                    else if (_hudMode == 2) // Parlaklık İkonu (Güneş)
                    {
                        float cy = rect.Y + 62f;
                        using (var iconPen = new Pen(Color.FromArgb(curAlpha, accentColor), 2.1f))
                        {
                            iconPen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                            iconPen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                            e.Graphics.DrawEllipse(iconPen, cx - 9f, cy - 9f, 18f, 18f);
                            const int rays = 8;
                            for (int i = 0; i < rays; i++)
                            {
                                double angle = i * (360.0 / rays) * Math.PI / 180.0;
                                float x1 = (float)(cx + Math.Cos(angle) * 14.0);
                                float y1 = (float)(cy + Math.Sin(angle) * 14.0);
                                float x2 = (float)(cx + Math.Cos(angle) * 19.0);
                                float y2 = (float)(cy + Math.Sin(angle) * 19.0);
                                e.Graphics.DrawLine(iconPen, x1, y1, x2, y2);
                            }
                        }
                    }
                    else if (_hudMode == 3) // Simetrik heartbeat / dalga halkası animasyonu
                    {
                        float cy = rect.Y + 58f;
                        var wave = ComputeHudHeartbeatWave(_hudAnimTime);

                        int r1Alpha = (int)(curAlpha * wave.PrimaryAlphaRatio);
                        if (r1Alpha > 2)
                        {
                            using (var p1 = new Pen(Color.FromArgb(r1Alpha, accentColor), 1.8f))
                                e.Graphics.DrawEllipse(p1, cx - wave.PrimaryRadius, cy - wave.PrimaryRadius, wave.PrimaryRadius * 2f, wave.PrimaryRadius * 2f);
                        }

                        int r2Alpha = (int)(curAlpha * wave.EchoAlphaRatio);
                        if (r2Alpha > 2)
                        {
                            using (var p2 = new Pen(Color.FromArgb(r2Alpha, accentColor), 1.3f))
                                e.Graphics.DrawEllipse(p2, cx - wave.EchoRadius, cy - wave.EchoRadius, wave.EchoRadius * 2f, wave.EchoRadius * 2f);
                        }

                        using (var dotBrush = new SolidBrush(Color.FromArgb(curAlpha, accentColor)))
                            e.Graphics.FillEllipse(dotBrush, cx - wave.CoreRadius, cy - wave.CoreRadius, wave.CoreRadius * 2f, wave.CoreRadius * 2f);
                    }

                    // Başlık ve Değer Metinleri
                    using (var titleFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold))
                    using (var valueFont = new Font("Segoe UI", 10.5f, FontStyle.Bold))
                    using (var titleBrush = new SolidBrush(dark
                        ? Color.FromArgb((int)(225 * alphaRatio), 240, 234, 224)
                        : Color.FromArgb((int)(235 * alphaRatio), 26, 26, 28)))
                    using (var valueBrush = new SolidBrush(Color.FromArgb(curAlpha, accentColor)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        var titleRect = _hudMode == 3
                            ? new RectangleF(rect.X + 8, rect.Y + 98, rect.Width - 16, 40)
                            : new RectangleF(rect.X + 8, rect.Y + 14, rect.Width - 16, 20);
                        e.Graphics.DrawString(_hudTitle, titleFont, titleBrush, titleRect, sf);

                        if (_hudMode != 3)
                            e.Graphics.DrawString($"{_hudValue}%", valueFont, valueBrush, new RectangleF(rect.X + 8, rect.Y + 98, rect.Width - 16, 22), sf);
                    }

                    // Sürgü Barı Dolgusu
                    if (_hudMode != 3)
                    {
                        int barW = 116;
                        int barH = 5;
                        int barX = rect.X + (rect.Width - barW) / 2;
                        int barY = rect.Y + 128;

                        using (var trackBgBrush = new SolidBrush(dark
                            ? Color.FromArgb((int)(42 * alphaRatio), 240, 234, 224)
                            : Color.FromArgb((int)(46 * alphaRatio), 26, 26, 28)))
                        {
                            using (var gp = new System.Drawing.Drawing2D.GraphicsPath())
                            {
                                int r = barH / 2;
                                Rectangle trackRect = new Rectangle(barX, barY, barW, barH);
                                gp.AddArc(trackRect.X, trackRect.Y, r * 2, r * 2, 180, 90);
                                gp.AddArc(trackRect.Right - r * 2, trackRect.Y, r * 2, r * 2, 270, 90);
                                gp.AddArc(trackRect.Right - r * 2, trackRect.Bottom - r * 2, r * 2, r * 2, 0, 90);
                                gp.AddArc(trackRect.X, trackRect.Bottom - r * 2, r * 2, r * 2, 90, 90);
                                gp.CloseAllFigures();
                                e.Graphics.FillPath(trackBgBrush, gp);
                            }
                        }

                        if (_hudValue > 0)
                        {
                            int activeW = Math.Max(barH, (int)(barW * (Math.Clamp(_hudValue, 0, 100) / 100f)));
                            using (var activeBrush = new SolidBrush(Color.FromArgb(curAlpha, accentColor)))
                            {
                                using (var gp = new System.Drawing.Drawing2D.GraphicsPath())
                                {
                                    int r = barH / 2;
                                    Rectangle activeRect = new Rectangle(barX, barY, activeW, barH);
                                    gp.AddArc(activeRect.X, activeRect.Y, r * 2, r * 2, 180, 90);
                                    gp.AddArc(activeRect.Right - r * 2, activeRect.Y, r * 2, r * 2, 270, 90);
                                    gp.AddArc(activeRect.Right - r * 2, activeRect.Bottom - r * 2, r * 2, r * 2, 0, 90);
                                    gp.AddArc(activeRect.X, activeRect.Bottom - r * 2, r * 2, r * 2, 90, 90);
                                    gp.CloseAllFigures();
                                    e.Graphics.FillPath(activeBrush, gp);
                                }
                            }
                        }
                    }
                }

            } 
        }

        internal const int HudBackgroundMaxAlpha = 152;
        internal static Rectangle ComputeHudCardBounds() => new(24, 24, 164, 152);
        internal static Color ResolveHudAccentColor(int hudMode) => hudMode switch
        {
            2 => Color.FromArgb(228, 165, 84), // Warm amber (Brightness)
            3 => Color.FromArgb(212, 163, 94), // Warm saffron (CustomMacro / DynamicBar)
            _ => Color.FromArgb(219, 178, 114) // Warm gold (Volume / AppAudio / Mic / AppSlider)
        };
        internal readonly record struct HudHeartbeatState(float PrimaryRadius, float PrimaryAlphaRatio, float EchoRadius, float EchoAlphaRatio, float CoreRadius);
        internal static HudHeartbeatState ComputeHudHeartbeatWave(float animTime)
        {
            float t1 = Math.Clamp(animTime / 0.58f, 0f, 1f);
            float ease1 = 1f - (1f - t1) * (1f - t1) * (1f - t1);
            float r1 = 7f + 24f * ease1;
            float a1 = (1f - t1) * 0.78f;

            float t2 = Math.Clamp((animTime - 0.14f) / 0.52f, 0f, 1f);
            float ease2 = 1f - (1f - t2) * (1f - t2) * (1f - t2);
            float r2 = 7f + 19f * ease2;
            float a2 = animTime > 0.14f ? (1f - t2) * 0.48f : 0f;

            float pulse = MathF.Sin(Math.Clamp(animTime / 0.24f, 0f, 1f) * MathF.PI);
            float coreR = 4.2f + 2.2f * pulse;
            return new HudHeartbeatState(r1, a1, r2, a2, coreR);
        }

        private void RenderTimer_Tick(object? sender, EventArgs e)
        {
            CheckSafetyTimeout();
            bool needsRedraw = false;

            // Neon HUD alpha decay (Fade-out)
            if (_hudAlpha > 0f)
            {
                _hudAnimTime += 0.016f;
                if (!_isFingerDown)
                {
                    _hudAlpha -= 8f;
                    if (_hudAlpha < 0f)
                    {
                        _hudAlpha = 0f;
                        _hudAnimTime = 0f;
                    }
                    needsRedraw = true;
                }
                else if (_hudMode == 3 || _hudAlpha < 255f)
                {
                    needsRedraw = true;
                }
            }

            if (needsRedraw)
            {
                if (this.Visible) this.Invalidate();
            }

            if (!TapManager.IsRecordingTap && _hudAlpha <= 0f)
            {
                _lockStartTimestamp = DateTime.MinValue;
                _renderTimer.Stop();
            }
        }

        public static void PlaySoftPop() { }

        public static void PlaySoftErrorPop() { }

        protected override void Dispose(bool disposing) { if (disposing) { _appSliderRail.Dispose(); _ebru?.Dispose(); _trayIcon?.Dispose(); _gfx?.Dispose(); _canvas?.Dispose(); _renderTimer?.Dispose(); _liftTimer?.Dispose(); _drawPen?.Dispose(); _trayMenu?.Dispose(); } base.Dispose(disposing); }
    }

    // WIN32 API METOTLARI
    public static class Win32
    {
        public const int WM_INPUT = 0x00FF;
        public const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        public const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        public const ushort HID_USAGE_PAGE_DIGITIZER = 0x0D;
        public const ushort HID_USAGE_DIGITIZER_TOUCHPAD = 0x05;
        public const int RIDEV_INPUTSINK = 0x00000100; 
        public const uint RID_INPUT = 0x10000003;
        public const uint RIM_TYPEMOUSE = 0;
        public const uint RIM_TYPEHID = 2;

        public const int WH_MOUSE_LL = 14;
        public const int WH_KEYBOARD_LL = 13;

        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RAWHID { public uint dwSizeHid; public uint dwCount; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        public struct RAWMOUSE { [FieldOffset(0)] public ushort usFlags; [FieldOffset(4)] public ushort usButtonFlags; [FieldOffset(6)] public ushort usButtonData; [FieldOffset(8)] public uint ulRawButtons; [FieldOffset(12)] public int lLastX; [FieldOffset(16)] public int lLastY; [FieldOffset(20)] public uint ulExtraInformation; }
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x; public int y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left; public int top; public int right; public int bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] public static extern bool ClipCursor(ref RECT lpRect);
        [DllImport("user32.dll")] public static extern bool ClipCursor(IntPtr lpRect);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out int pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        [PreserveSig] int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
        [PreserveSig] int VolumeStepUp(ref Guid pguidEventContext);
        [PreserveSig] int VolumeStepDown(ref Guid pguidEventContext);
    }

}
