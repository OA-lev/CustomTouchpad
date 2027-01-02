using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed record CustomMenuEntry(string MacroId, string Title, string Subtitle, bool IsContextMatch);

public static class CustomContextMenuBuilder
{
    public static IReadOnlyList<CustomMenuEntry> BuildEntries(
        ProfileDocument doc,
        IReadOnlyList<AutomationMacroDefinition> macros,
        TriggerContext fg,
        string filterMode,
        string? excludeSelfCommand = "menu.show")
    {
        if (doc == null || macros == null)
            return Array.Empty<CustomMenuEntry>();

        bool onlyApp = string.Equals(filterMode, "Sadece bu uygulama", StringComparison.OrdinalIgnoreCase);
        bool allMacros = string.Equals(filterMode, "Tüm makrolar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(filterMode, "All macros", StringComparison.OrdinalIgnoreCase);

        var classesById = doc.Classes.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var macroRefsByStoreId = doc.Macros
            .Where(m => m.Kind != ProfileMacroKind.LegacyShortcut)
            .GroupBy(m => m.StoreId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        bool ConditionMatches(ContextCondition c)
        {
            if (c.Kind == ContextKind.Global) return false;
            if (!fg.Readable) return false;
            if (c.Kind == ContextKind.ForegroundApplication && c.Application != null)
                return fg.Matches(c.Application) == true;
            if (c.Kind == ContextKind.ForegroundApplicationClass && classesById.TryGetValue(c.ClassId, out var cls))
                return cls.Members.Any(m => fg.Matches(m) == true);
            return false;
        }

        var matched = new List<CustomMenuEntry>();
        var general = new List<CustomMenuEntry>();

        foreach (var def in macros)
        {
            if (!string.IsNullOrEmpty(excludeSelfCommand)
                && def.Steps.Count > 0
                && def.Steps.All(s => s.Kind == WindowsStepKind.SystemCommand
                    && SystemCommandCall.TryParse(s.Text, out var call, out _)
                    && string.Equals(call.Id, excludeSelfCommand, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            macroRefsByStoreId.TryGetValue(def.Id, out var mRef);
            var scope = mRef?.DefaultCondition;
            bool hasAppScope = scope != null && scope.Kind != ContextKind.Global;
            bool isMatch = hasAppScope && ConditionMatches(scope!);

            if (!isMatch && mRef != null)
            {
                var bindings = doc.Bindings.Where(b => b.Enabled && b.MacroId == mRef.Id).ToArray();
                if (bindings.Any(b => b.ContextCondition.Kind != ContextKind.Global && ConditionMatches(b.ContextCondition)))
                    isMatch = true;
            }

            string subtitle = isMatch
                ? "This app"
                : def.Target.Technology == AutomationTechnology.System ? "System" : "Global";

            var entry = new CustomMenuEntry(def.Id, def.Name, subtitle, isMatch);
            if (isMatch)
                matched.Add(entry);
            else if (allMacros || !hasAppScope)
                general.Add(entry);
        }

        var result = new List<CustomMenuEntry>();
        result.AddRange(matched);
        if (!onlyApp)
            result.AddRange(general);

        return result.Take(12).ToArray();
    }
}

/// <summary>Non-activating (WS_EX_NOACTIVATE + MA_NOACTIVATE) native GDI+ quick macro menu shown at the cursor without WebView2.</summary>
public sealed class CustomContextMenuOverlay : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;

    private const int HeaderHeight = 32;
    private const int RowHeight = 34;
    private const int BottomPad = 8;
    private const int MenuWidth = 264;

    private static CustomContextMenuOverlay? _current;

    private readonly string _headerText;
    private readonly IReadOnlyList<CustomMenuEntry> _entries;
    private readonly Action<CustomMenuEntry> _onSelect;
    private readonly System.Windows.Forms.Timer _dismissTimer;
    private int _hoverIndex = -1;
    private bool _closed;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    private CustomContextMenuOverlay(
        Point cursorPos,
        string headerText,
        IReadOnlyList<CustomMenuEntry> entries,
        Action<CustomMenuEntry> onSelect)
    {
        _headerText = headerText;
        _entries = entries;
        _onSelect = onSelect;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(27, 25, 23);

        int rows = Math.Max(1, entries.Count);
        int height = HeaderHeight + rows * RowHeight + BottomPad;
        Size = new Size(MenuWidth, height);

        var work = Screen.FromPoint(cursorPos).WorkingArea;
        int x = Math.Clamp(cursorPos.X + 4, work.Left + 6, Math.Max(work.Left + 6, work.Right - Width - 6));
        int y = Math.Clamp(cursorPos.Y + 4, work.Top + 6, Math.Max(work.Top + 6, work.Bottom - Height - 6));
        Location = new Point(x, y);

        using (var rgnPath = CreateRoundedRect(new Rectangle(0, 0, Width, Height), 10))
            Region = new Region(rgnPath);

        _dismissTimer = new System.Windows.Forms.Timer { Interval = 45 };
        _dismissTimer.Tick += DismissTimer_Tick;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _dismissTimer.Start();
    }

    private void DismissTimer_Tick(object? sender, EventArgs e)
    {
        if (_closed || IsDisposed)
        {
            _dismissTimer.Stop();
            return;
        }
        if ((Win32SharedNative.GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0)
        {
            DismissSafe();
            return;
        }
        bool mouseDown = (Win32SharedNative.GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
            || (Win32SharedNative.GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
        if (mouseDown && !Bounds.Contains(Cursor.Position))
            DismissSafe();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int next = HitTestRow(e.Y);
        if (next != _hoverIndex)
        {
            _hoverIndex = next;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex != -1)
        {
            _hoverIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int idx = HitTestRow(e.Y);
        if (idx >= 0 && idx < _entries.Count)
        {
            var chosen = _entries[idx];
            DismissSafe();
            _onSelect(chosen);
        }
    }

    private int HitTestRow(int y)
    {
        if (_entries.Count == 0 || y < HeaderHeight) return -1;
        int idx = (y - HeaderHeight) / RowHeight;
        return idx >= 0 && idx < _entries.Count ? idx : -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var bg = Color.FromArgb(27, 25, 23);
        var border = Color.FromArgb(90, 212, 163, 94);
        var saffron = Color.FromArgb(212, 163, 94);
        var textPrimary = Color.FromArgb(237, 231, 223);
        var textMuted = Color.FromArgb(158, 148, 136);
        var hoverBg = Color.FromArgb(46, 41, 35);

        using (var bgBrush = new SolidBrush(bg))
            g.FillRectangle(bgBrush, ClientRectangle);

        using (var borderPath = CreateRoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 10))
        using (var borderPen = new Pen(border, 1.2f))
            g.DrawPath(borderPen, borderPath);

        using (var headerFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold))
        using (var saffronBrush = new SolidBrush(saffron))
        using (var headerSf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
        {
            g.DrawString(_headerText, headerFont, saffronBrush, new RectangleF(14, 0, Width - 28, HeaderHeight), headerSf);
        }
        using (var sepPen = new Pen(Color.FromArgb(45, 255, 255, 255), 1f))
            g.DrawLine(sepPen, 12, HeaderHeight, Width - 12, HeaderHeight);

        if (_entries.Count == 0)
        {
            using var emptyFont = new Font("Segoe UI", 9f);
            using var mutedBrush = new SolidBrush(textMuted);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("No matching macros", emptyFont, mutedBrush, new RectangleF(10, HeaderHeight, Width - 20, RowHeight), sf);
            return;
        }

        using var itemFont = new Font("Segoe UI", 9.5f);
        using var subFont = new Font("Segoe UI", 7.8f);
        using var primaryBrush = new SolidBrush(textPrimary);
        using var mutedBrushRow = new SolidBrush(textMuted);
        using var dotBrush = new SolidBrush(saffron);
        using var leftSf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var rightSf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            int y = HeaderHeight + i * RowHeight + 2;
            var rowRect = new Rectangle(6, y, Width - 12, RowHeight - 4);

            if (i == _hoverIndex)
            {
                using var hp = CreateRoundedRect(rowRect, 6);
                using var hb = new SolidBrush(hoverBg);
                g.FillPath(hb, hp);
            }

            int textX = entry.IsContextMatch ? 22 : 14;
            if (entry.IsContextMatch)
                g.FillEllipse(dotBrush, 12, y + rowRect.Height / 2 - 2, 4, 4);

            var titleRect = new RectangleF(textX, y, Width - textX - 80, rowRect.Height);
            var subRect = new RectangleF(Width - 82, y, 70, rowRect.Height);
            g.DrawString(entry.Title, itemFont, primaryBrush, titleRect, leftSf);
            g.DrawString(entry.Subtitle, subFont, mutedBrushRow, subRect, rightSf);
        }
    }

    private void DismissSafe()
    {
        if (_closed) return;
        _closed = true;
        _dismissTimer.Stop();
        if (ReferenceEquals(_current, this))
            _current = null;
        try { Close(); Dispose(); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dismissTimer.Stop();
            _dismissTimer.Dispose();
            Region?.Dispose();
            Region = null;
        }
        base.Dispose(disposing);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseAllFigures();
        return p;
    }

    public static void ShowAtCursor(string filterMode = "Otomatik (aktif uygulama + genel)")
    {
        Program.RadialMenu.ShowToggleAtCursor(filterMode);
    }

}
