#nullable enable
using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CustomTouchpad;

internal static class UiTheme
{
    public static bool Dark { get; private set; } = true;

    public static Color Back => Dark ? Color.FromArgb(0x1E, 0x20, 0x24) : Color.FromArgb(0xF5, 0xF6, 0xF8);
    public static Color CardBg => Dark ? Color.FromArgb(0x26, 0x29, 0x2E) : Color.FromArgb(0xFF, 0xFF, 0xFF);
    public static Color CardColor => CardBg;
    public static Color Border => Dark ? Color.FromArgb(0x34, 0x38, 0x3F) : Color.FromArgb(0xD9, 0xDC, 0xE1);
    public static Color Text => Dark ? Color.FromArgb(0xE6, 0xE6, 0xE6) : Color.FromArgb(0x1F, 0x23, 0x28);
    public static Color Muted => Dark ? Color.FromArgb(0xA0, 0xA4, 0xAB) : Color.FromArgb(0x59, 0x63, 0x6E);
    public static Color Accent => Dark ? Color.FromArgb(0x4C, 0x8D, 0xFF) : Color.FromArgb(0x2F, 0x6F, 0xEB);
    public static Color DangerColor => Dark ? Color.FromArgb(0xE5, 0x53, 0x4B) : Color.FromArgb(0xCF, 0x22, 0x2E);
    public static Color Success => Dark ? Color.FromArgb(0x3F, 0xB9, 0x50) : Color.FromArgb(0x1A, 0x7F, 0x37);
    public static Color NavSelected => Dark ? Color.FromArgb(0x2D, 0x32, 0x3A) : Color.FromArgb(0xE7, 0xEC, 0xF3);

    public static class Palette
    {
        public static Color Back => UiTheme.Back;
        public static Color Card => UiTheme.CardBg;
        public static Color Border => UiTheme.Border;
        public static Color Text => UiTheme.Text;
        public static Color Muted => UiTheme.Muted;
        public static Color Accent => UiTheme.Accent;
        public static Color Danger => UiTheme.DangerColor;
        public static Color Success => UiTheme.Success;
        public static Color NavSelected => UiTheme.NavSelected;
    }

    public static Font Body { get; } = new("Segoe UI", 10f);
    public static Font Title { get; } = ResolveFont("Segoe UI Semibold", 14f, FontStyle.Bold);
    public static Font Section { get; } = ResolveFont("Segoe UI Semibold", 11f, FontStyle.Bold);
    public static Font Small { get; } = new("Segoe UI", 9f);

    private static Font ResolveFont(string family, float size, FontStyle fallbackStyle)
    {
        try
        {
            var f = new Font(family, size);
            if (f.Name.Equals(family, StringComparison.OrdinalIgnoreCase)) return f;
        }
        catch { }
        return new Font("Segoe UI", size, fallbackStyle);
    }

    public static void SetTheme(string tema)
    {
        if (string.Equals(tema, "Acik", StringComparison.OrdinalIgnoreCase))
        {
            Dark = false;
        }
        else if (string.Equals(tema, "Sistem", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                object? value = key?.GetValue("AppsUseLightTheme");
                Dark = value is int intVal ? intVal != 1 : true;
            }
            catch
            {
                Dark = true;
            }
        }
        else
        {
            Dark = true;
        }
    }

    public static Button Primary(string text, string? name = null)
    {
        var btn = new Button { Text = text, Name = name ?? string.Empty };
        Style(btn, "primary");
        return btn;
    }

    public static Button Secondary(string text, string? name = null)
    {
        var btn = new Button { Text = text, Name = name ?? string.Empty };
        Style(btn, "secondary");
        return btn;
    }

    public static Button Danger(string text, string? name = null)
    {
        var btn = new Button { Text = text, Name = name ?? string.Empty };
        Style(btn, "danger");
        return btn;
    }

    public static void Style(Button b, string kind)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 1;
        b.Padding = new Padding(12, 6, 12, 6);
        b.AutoSize = true;
        b.Cursor = Cursors.Hand;

        string normalized = kind.ToLowerInvariant();
        if (normalized == "primary")
        {
            b.Tag = "primary";
            b.BackColor = Accent;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = Accent;
        }
        else if (normalized == "danger")
        {
            b.Tag = "danger";
            b.BackColor = CardBg;
            b.ForeColor = DangerColor;
            b.FlatAppearance.BorderColor = Border;
        }
        else
        {
            b.Tag = "secondary";
            b.BackColor = CardBg;
            b.ForeColor = Text;
            b.FlatAppearance.BorderColor = Border;
        }
    }

    public static Panel Card(string? title = null)
    {
        var panel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16),
            Margin = new Padding(0, 0, 0, 12),
            BackColor = CardBg,
            Tag = "card"
        };

        panel.Paint += (s, e) =>
        {
            using var pen = new Pen(Border, 1);
            var rect = panel.ClientRectangle;
            if (rect.Width > 0 && rect.Height > 0)
            {
                rect.Width -= 1;
                rect.Height -= 1;
                e.Graphics.DrawRectangle(pen, rect);
            }
        };

        if (!string.IsNullOrEmpty(title))
        {
            var header = new Label
            {
                Text = title,
                Font = Section,
                ForeColor = Text,
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 0, 0, 8),
                Margin = new Padding(0, 0, 0, 8)
            };
            panel.Controls.Add(header);
            // Dock=Top places the highest-indexed control on top; keep the title last so it stays above later content.
            panel.ControlAdded += (_, _) => header.SendToBack();
        }

        return panel;
    }

    public static Label Hint(string text)
    {
        return new Label
        {
            Text = text,
            Font = Small,
            ForeColor = Muted,
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            Tag = "hint"
        };
    }

    public static Button Overflow(params (string text, string name, Action action)[] items)
    {
        var btn = Secondary("⋯");
        btn.AutoSize = false;
        btn.Size = new Size(32, 28);
        btn.Padding = new Padding(0);
        btn.TextAlign = ContentAlignment.MiddleCenter;

        btn.Click += (s, e) =>
        {
            var cms = new ContextMenuStrip
            {
                BackColor = CardBg,
                ForeColor = Text,
                ShowImageMargin = false
            };
            foreach (var (text, name, action) in items)
            {
                var mi = new ToolStripMenuItem(text)
                {
                    Name = name,
                    BackColor = CardBg,
                    ForeColor = Text
                };
                mi.Click += (_, _) => action();
                cms.Items.Add(mi);
            }
            cms.Show(btn, new Point(0, btn.Height));
        };

        return btn;
    }

    public static void Apply(Control root)
    {
        if (root is Form form)
        {
            form.BackColor = Back;
            form.ForeColor = Text;
        }
        else if (root is TabPage tabPage)
        {
            tabPage.BackColor = Back;
            tabPage.ForeColor = Text;
        }
        else if (root is TabControl tabControl)
        {
            tabControl.BackColor = Back;
            tabControl.ForeColor = Text;
        }
        else if (root is Button btn)
        {
            string? tagStr = btn.Tag as string;
            if (tagStr is "primary" or "secondary" or "danger")
            {
                Style(btn, tagStr);
            }
            else
            {
                Style(btn, "secondary");
            }
        }
        else if (root is TextBox tb)
        {
            tb.BackColor = CardBg;
            tb.ForeColor = Text;
            tb.BorderStyle = BorderStyle.FixedSingle;
        }
        else if (root is ComboBox cb)
        {
            cb.BackColor = CardBg;
            cb.ForeColor = Text;
            cb.FlatStyle = FlatStyle.Flat;
            // Visual-styled DropDownList combos ignore BackColor and stay white; draw items with the active palette.
            if (cb.DropDownStyle == ComboBoxStyle.DropDownList && cb.DrawMode == DrawMode.Normal)
            {
                cb.DrawMode = DrawMode.OwnerDrawFixed;
                cb.DrawItem += (_, e) =>
                {
                    bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                    using var back = new SolidBrush(selected ? Accent : CardBg);
                    e.Graphics.FillRectangle(back, e.Bounds);
                    if (e.Index >= 0)
                        TextRenderer.DrawText(e.Graphics, cb.GetItemText(cb.Items[e.Index]), e.Font ?? cb.Font, e.Bounds,
                            selected ? Color.White : (cb.Enabled ? Text : Muted), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                };
            }
        }
        else if (root is ListBox lb)
        {
            lb.BackColor = CardBg;
            lb.ForeColor = Text;
            lb.BorderStyle = BorderStyle.FixedSingle;
        }
        else if (root is NumericUpDown nud)
        {
            nud.BackColor = CardBg;
            nud.ForeColor = Text;
            nud.BorderStyle = BorderStyle.FixedSingle;
        }
        else if (root is DataGridView dgv)
        {
            dgv.BackgroundColor = Back;
            dgv.GridColor = Border;
            dgv.BorderStyle = BorderStyle.FixedSingle;
            dgv.EnableHeadersVisualStyles = false;
            dgv.DefaultCellStyle.BackColor = CardBg;
            dgv.DefaultCellStyle.ForeColor = Text;
            dgv.DefaultCellStyle.SelectionBackColor = Accent;
            dgv.DefaultCellStyle.SelectionForeColor = Color.White;
            dgv.ColumnHeadersDefaultCellStyle.BackColor = CardBg;
            dgv.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        }
        else if (root is CheckBox or RadioButton)
        {
            root.ForeColor = Text;
        }
        else if (root is Label lbl)
        {
            if (lbl.Tag as string == "hint" || lbl.Font.Size <= 9.5f)
            {
                lbl.ForeColor = Muted;
            }
            else
            {
                lbl.ForeColor = Text;
            }
        }
        else if (root is Panel panel)
        {
            if (panel.Tag as string == "card")
            {
                panel.BackColor = CardBg;
                panel.ForeColor = Text;
            }
            else if (panel.Parent != null && panel.Parent.Tag as string == "card")
            {
                // Inherit card background for nested sub-panels.
                panel.BackColor = CardBg;
                panel.ForeColor = Text;
            }
            else
            {
                panel.BackColor = Back;
                panel.ForeColor = Text;
            }
        }

        foreach (Control child in root.Controls)
        {
            Apply(child);
        }
    }
}
