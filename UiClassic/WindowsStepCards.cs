using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CustomTouchpad;

// Presentation only: never used for selector matching or persisted data.
internal static class WindowsStepCard
{
    internal static string Text(WindowsMacroStep step, int index)
    {
        var element = step.Element;
        string name = !string.IsNullOrWhiteSpace(element.Name) ? element.Name
            : element.ControlType + (!string.IsNullOrWhiteSpace(element.AutomationId) ? " · " + element.AutomationId
            : element.NativeControlId is { } id ? " · denetim " + id
            : element.SiblingOrdinal is { } ordinal ? " · sıra " + ordinal
            : !string.IsNullOrWhiteSpace(element.PreviousSiblingName) ? " · " + element.PreviousSiblingName + " sonrası"
            : !string.IsNullOrWhiteSpace(element.NextSiblingName) ? " · " + element.NextSiblingName + " öncesi" : "");
        string status = !WindowsDraft.StepReady(step) ? "⚠ Eksik / desteklenmeyen" : "";
        if (step.WindowSection || step.Kind == WindowsStepKind.WaitForNewWindow || step.WindowBinding != null)
            status += (status.Length > 0 ? " · " : "") + "↗ YENİ PENCERE";
        if (element.ControlType == "MenuItem" || element.Ancestors.Any(a => a.ControlType is "Menu" or "MenuItem"))
            status += (status.Length > 0 ? " · " : "") + "≡ Menü zinciri";
        return $"{index + 1} · {WindowsDraft.ActionLabel(step.Kind, element.ControlType)} → {name}".Replace('\r', ' ').Replace('\n', ' ')
            + (status.Length > 0 ? "\n" + status : "");
    }
}

internal sealed class WindowsStepCards : ListBox
{
    internal WindowsStepCards()
    {
        DrawMode = DrawMode.OwnerDrawVariable; BorderStyle = BorderStyle.None;
        HorizontalScrollbar = false;
    }
    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        if (e.Index >= 0 && e.Index < Items.Count)
            e.ItemHeight = Math.Min(255, TextRenderer.MeasureText(Items[e.Index].ToString(), Font,
                new Size(Math.Max(40, ClientSize.Width - 32), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 20);
        base.OnMeasureItem(e);
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var background = new SolidBrush(selected ? UiTheme.NavSelected : UiTheme.CardBg);
        var card = Rectangle.Inflate(e.Bounds, -2, -2); e.Graphics.FillRectangle(background, card);
        using var border = new Pen(selected ? UiTheme.Accent : UiTheme.Border, selected ? 2 : 1);
        e.Graphics.DrawRectangle(border, card.X, card.Y, Math.Max(0, card.Width - 1), Math.Max(0, card.Height - 1));
        var text = Rectangle.Inflate(card, -8, -6);
        TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, text, Enabled ? UiTheme.Text : UiTheme.Muted,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
    }
    // LB_SETITEMHEIGHT changes only our own list's presentation, without rebuilding its selection.
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr index, IntPtr height);
    private void Remeasure()
    {
        if (!IsHandleCreated) return;
        for (int i = 0; i < Items.Count; i++) {
            int height = Math.Min(255, TextRenderer.MeasureText(Items[i].ToString(), Font,
                new Size(Math.Max(40, ClientSize.Width - 32), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 20);
            SendMessage(Handle, 0x01A0, (IntPtr)i, (IntPtr)height);
        }
        Invalidate();
    }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Remeasure(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Remeasure(); }
}
