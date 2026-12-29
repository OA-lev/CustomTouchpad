#nullable enable
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record HostilePointDto(int X, int Y);
internal sealed record HostileRectDto(int X, int Y, int Width, int Height);

internal sealed record HostileTargetStateDto(
    int Pid,
    long Hwnd,
    HostileRectDto WindowBounds,
    HostilePointDto LiarButtonCenter,
    HostilePointDto SliderP0,
    HostilePointDto SliderP1,
    HostilePointDto ColorBoxCenter,
    double DpiScale,
    int RealClickCount,
    double SliderPercent,
    int KillFocusCount,
    bool Ready,
    string ClassName,
    string Title);

/// <summary>
/// Gerçek 3. parti uygulamalara bağımlı olmadan 4 klasik masaüstü tuhaflığını
/// (yalancı S_OK UIA butonu, Group maskeli custom-draw slider, sabit renk DPI/kırpma kutusu,
/// WM_KILLFOCUS sayacı) ayrı PID üzerinde deterministik olarak simüle eden sentetik hedef.
/// </summary>
internal static class HostileTargetApp
{
    public const string WindowTitle = "CustomTouchpad HostileTarget";

    public static int Run(string[] args)
    {
        int idx = Array.IndexOf(args, "--state-file");
        if (idx < 0 || idx + 1 >= args.Length)
        {
            Console.Error.WriteLine("HostileTarget requires --state-file <path>");
            return 2;
        }
        string stateFile = args[idx + 1];

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var form = new HostileTargetForm(stateFile);
        Application.Run(form);
        return 0;
    }

    private sealed class HostileTargetForm : Form
    {
        private const int WmKillFocus = 0x0008;

        private readonly string _stateFile;
        private readonly LiarButton _liarButton;
        private readonly Panel _anchorBox;
        private readonly HostileSliderControl _slider;
        private readonly Panel _colorBox;
        private readonly System.Windows.Forms.Timer _flushTimer;

        private int _realClickCount;
        private int _killFocusCount;
        private bool _ready;

        public HostileTargetForm(string stateFile)
        {
            _stateFile = stateFile;

            Text = WindowTitle;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(120, 100);
            ClientSize = new Size(600, 320);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.FromArgb(0x1E, 0x1E, 0x24);
            ForeColor = Color.White;

            _liarButton = new LiarButton
            {
                Name = "LiarButton",
                Text = "Sonraki",
                Location = new Point(28, 28),
                Size = new Size(170, 46),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0x2D, 0x37, 0x48),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            _liarButton.FlatAppearance.BorderColor = Color.FromArgb(0x64, 0x74, 0x8B);
            _liarButton.RealClicked += () =>
            {
                _realClickCount++;
                _liarButton.Text = $"Sonraki ({_realClickCount})";
                _liarButton.BackColor = Color.FromArgb(0x2E, 0x7D, 0x32);
                FlushState();
            };

            _anchorBox = new Panel
            {
                Name = "SliderAnchorBox",
                Location = new Point(28, 130),
                Size = new Size(44, 44),
                BackColor = Color.FromArgb(0x0B, 0x0B, 0x0F)
            };
            _anchorBox.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.Clear(Color.FromArgb(0x0B, 0x0B, 0x0F));
                using var outer = new Pen(Color.White, 3f);
                using var accent = new Pen(Color.FromArgb(0x38, 0xBD, 0xF8), 3f);
                g.DrawRectangle(outer, 3, 3, _anchorBox.Width - 7, _anchorBox.Height - 7);
                g.DrawLine(accent, 9, 9, _anchorBox.Width - 10, _anchorBox.Height - 10);
                g.DrawLine(outer, 9, _anchorBox.Height - 10, _anchorBox.Width - 10, 9);
                g.FillRectangle(Brushes.White, 17, 17, 10, 10);
            };

            _slider = new HostileSliderControl
            {
                Name = "HostileGroupSlider",
                AccessibleName = "Ses",
                AccessibleRole = AccessibleRole.Grouping,
                Location = new Point(84, 138),
                Size = new Size(260, 28)
            };
            _slider.PercentChanged += FlushState;

            _colorBox = new Panel
            {
                Name = "ColorBox",
                Location = new Point(440, 28),
                Size = new Size(104, 104),
                BackColor = Color.FromArgb(255, 0, 255)
            };

            Controls.Add(_liarButton);
            Controls.Add(_anchorBox);
            Controls.Add(_slider);
            Controls.Add(_colorBox);

            Shown += (_, _) =>
            {
                _ready = true;
                FlushState();
            };
            Move += (_, _) => FlushState();
            Resize += (_, _) => FlushState();

            _flushTimer = new System.Windows.Forms.Timer { Interval = 80 };
            _flushTimer.Tick += (_, _) => FlushState();
            _flushTimer.Start();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmKillFocus)
            {
                _killFocusCount++;
                if (_ready) FlushState();
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _flushTimer.Stop();
                _flushTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private void FlushState()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                GetWindowRect(Handle, out var rect);
                var btnCenter = _liarButton.PointToScreen(new Point(_liarButton.Width / 2, _liarButton.Height / 2));
                var p0 = _slider.PointToScreen(new Point(0, _slider.Height / 2));
                var p1 = _slider.PointToScreen(new Point(_slider.Width - 1, _slider.Height / 2));
                var colorCenter = _colorBox.PointToScreen(new Point(_colorBox.Width / 2, _colorBox.Height / 2));
                var classSb = new StringBuilder(128);
                GetClassName(Handle, classSb, classSb.Capacity);

                var dto = new HostileTargetStateDto(
                    Pid: Environment.ProcessId,
                    Hwnd: Handle.ToInt64(),
                    WindowBounds: new HostileRectDto(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
                    LiarButtonCenter: new HostilePointDto(btnCenter.X, btnCenter.Y),
                    SliderP0: new HostilePointDto(p0.X, p0.Y),
                    SliderP1: new HostilePointDto(p1.X, p1.Y),
                    ColorBoxCenter: new HostilePointDto(colorCenter.X, colorCenter.Y),
                    DpiScale: Math.Max(1.0, DeviceDpi / 96.0),
                    RealClickCount: _realClickCount,
                    SliderPercent: _slider.Percent,
                    KillFocusCount: _killFocusCount,
                    Ready: _ready,
                    ClassName: classSb.ToString(),
                    Title: Text);

                string? dir = Path.GetDirectoryName(_stateFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _stateFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(dto), new UTF8Encoding(false));
                File.Move(tmp, _stateFile, overwrite: true);
            }
            catch
            {
            }
        }
    }

    private sealed class LiarButton : Button
    {
        private bool _physicalMouseDown;
        public event Action? RealClicked;

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            if (mevent.Button == MouseButtons.Left)
                _physicalMouseDown = true;
            base.OnMouseDown(mevent);
        }

        protected override void OnClick(EventArgs e)
        {
            // UIA InvokePattern.Invoke() returns S_OK without triggering physical mouse down.
            if (!_physicalMouseDown)
                return;
            _physicalMouseDown = false;
            RealClicked?.Invoke();
            base.OnClick(e);
        }
    }

    private sealed class HostileSliderControl : Panel
    {
        private bool _dragging;
        public double Percent { get; private set; } = 20.0;
        public event Action? PercentChanged;

        public HostileSliderControl()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        private void UpdateFromX(int x)
        {
            double t = Math.Clamp((double)x / Math.Max(1, Width - 1), 0.0, 1.0);
            double next = Math.Round(t * 100.0, 2);
            if (Math.Abs(next - Percent) > 0.01)
            {
                Percent = next;
                Invalidate();
                PercentChanged?.Invoke();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            Capture = true;
            UpdateFromX(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && (e.Button & MouseButtons.Left) != 0)
                UpdateFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                UpdateFromX(e.X);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.FromArgb(0x1E, 0x1E, 0x24));

            int trackH = 8;
            int trackY = (Height - trackH) / 2;
            using var trackBrush = new SolidBrush(Color.FromArgb(0x3B, 0x42, 0x52));
            using var fillBrush = new SolidBrush(Color.FromArgb(0x38, 0xBD, 0xF8));
            g.FillRectangle(trackBrush, 0, trackY, Width, trackH);

            int fillW = (int)Math.Round(Width * (Percent / 100.0));
            g.FillRectangle(fillBrush, 0, trackY, Math.Clamp(fillW, 0, Width), trackH);

            int thumbX = Math.Clamp(fillW - 6, 0, Width - 12);
            g.FillEllipse(Brushes.White, thumbX, (Height - 14) / 2, 12, 14);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
