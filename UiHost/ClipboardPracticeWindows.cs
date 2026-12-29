#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// Opens a single spacious native Windows practice window for trying Multi-Clipboard:
/// 3 copyable source texts on the left and 3 spaced-out paste target boxes staggered
/// across the canvas on the right.
/// </summary>
internal static class ClipboardPracticeWindows
{
    private static readonly List<Form> OpenForms = new();

    private static readonly string[] SampleTextsEn =
    {
        "First, open Clipboard Mode using the zone you bound. Then select this text and 2× tap a slot to copy it.",
        "Keep text snippets, notes, images, and screenshots in separate slots and paste them into any app with a single tap.",
        "Stores files and folders too — send them straight into apps that accept pasted files."
    };

    private static readonly string[] SampleTextsTr =
    {
        "Öncelikle bağladığınız bölgeden Pano Modunu açın. Ardından bu metni seçip bir yuvaya 2× dokunarak kopyalayın.",
        "Metin parçalarını, notları, ekran görüntülerini ve görselleri ayrı yuvalarda saklayıp istediğiniz uygulamaya tek dokunuşla yapıştırabilirsiniz.",
        "Dosya ve klasörleri de saklar — yapıştırmayı destekleyen uygulamalara doğrudan aktarabilirsiniz."
    };

    private static bool MatchesAnySample(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        foreach (string[] pool in new[] { SampleTextsEn, SampleTextsTr })
        {
            foreach (string sample in pool)
            {
                if (string.Equals(trimmed, sample, StringComparison.OrdinalIgnoreCase))
                    return true;
                string prefix = sample.Length > 24 ? sample[..24] : sample;
                if (trimmed.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    internal static Rectangle ComputeSingleWindowLayout(Rectangle workingArea)
    {
        if (workingArea.Width <= 0 || workingArea.Height <= 0)
            workingArea = new Rectangle(0, 0, 1280, 720);

        int maxAvailW = Math.Max(320, workingArea.Width - 32);
        int maxAvailH = Math.Max(240, workingArea.Height - 32);
        int winW = Math.Min(maxAvailW, Math.Clamp(workingArea.Width - 80, 880, 1140));
        int winH = Math.Min(maxAvailH, Math.Clamp(workingArea.Height - 72, 560, 720));

        int leftX = workingArea.Left + Math.Max(0, (workingArea.Width - winW) / 2);
        int topY = workingArea.Top + Math.Max(0, (workingArea.Height - winH) / 2);

        if (leftX + winW > workingArea.Right)
            leftX = Math.Max(workingArea.Left, workingArea.Right - winW);
        if (topY + winH > workingArea.Bottom)
            topY = Math.Max(workingArea.Top, workingArea.Bottom - winH);

        return new Rectangle(leftX, topY, winW, winH);
    }

    internal static Rectangle[] ComputeStaggeredTargetRects(Size canvasSize)
    {
        int w = Math.Max(260, canvasSize.Width);
        int h = Math.Max(260, canvasSize.Height);

        const int pad = 16;
        const int minGap = 16;
        int usableW = Math.Max(180, w - pad * 2);
        int boxW = Math.Clamp(usableW * 58 / 100, 180, 340);
        int boxH = Math.Clamp((h - pad * 2 - minGap * 2) / 3, 72, 148);
        int freeX = Math.Max(0, w - pad * 2 - boxW);

        // Stagger the 3 paste targets horizontally and vertically across the right canvas
        int x0 = pad;
        int x1 = pad + freeX;
        int x2 = pad + freeX * 28 / 100;

        int y0 = pad;
        int y2 = Math.Max(y0 + (boxH + minGap) * 2, h - pad - boxH);
        int y1 = (y0 + y2) / 2;

        return new[]
        {
            new Rectangle(x0, y0, boxW, boxH),
            new Rectangle(x1, y1, boxW, boxH),
            new Rectangle(x2, y2, boxW, boxH)
        };
    }

    internal static (Rectangle Source, Rectangle[] Targets) ComputePracticeLayout(Rectangle workingArea)
    {
        Rectangle win = ComputeSingleWindowLayout(workingArea);
        const int pad = 18;
        const int colGap = 18;
        const int headerH = 72;

        int bodyW = Math.Max(420, win.Width - pad * 2 - colGap);
        int bodyH = Math.Max(300, win.Height - headerH - pad);
        int sourceW = bodyW * 40 / 100;
        int rightW = bodyW - sourceW;

        var sourceRect = new Rectangle(win.Left + pad, win.Top + headerH, sourceW, bodyH);
        var canvasOrigin = new Point(sourceRect.Right + colGap, sourceRect.Top);
        var targets = ComputeStaggeredTargetRects(new Size(rightW, bodyH));
        for (int i = 0; i < targets.Length; i++)
            targets[i].Offset(canvasOrigin);

        return (sourceRect, targets);
    }

    internal static void OpenAll(Action? onAllCompleted = null)
    {
        CloseAll();

        Rectangle area = (Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen)?.WorkingArea
            ?? new Rectangle(0, 0, 1280, 720);
        Rectangle winBounds = ComputeSingleWindowLayout(area);

        var form = BuildPracticeForm(winBounds, onAllCompleted);
        OpenForms.Add(form);
        form.FormClosed += (_, _) => OpenForms.Remove(form);
        form.Show();
        form.BringToFront();
        form.Activate();
    }

    internal static void CloseAll()
    {
        var snapshot = OpenForms.ToArray();
        OpenForms.Clear();
        foreach (var form in snapshot)
        {
            try
            {
                if (!form.IsDisposed)
                    form.Close();
                form.Dispose();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MacroTrace.Limited("clipboard", "practice.close", "Could not close clipboard practice window.", error: ex);
            }
        }
    }

    internal static Form BuildPracticeForm(Rectangle bounds, Action? onAllCompleted = null)
    {
        bool[] filled = new bool[3];
        bool completedFired = false;
        bool isTr = string.Equals(AyarlarYoneticisi.AktifAyarlar.dil, "tr", StringComparison.OrdinalIgnoreCase);
        string[] activeSamples = isTr ? SampleTextsTr : SampleTextsEn;

        var form = new Form
        {
            Text = isTr ? "Pano Alıştırması" : "Clipboard Practice",
            Icon = AppIcons.App,
            StartPosition = FormStartPosition.Manual,
            Bounds = bounds,
            MinimumSize = new Size(760, 500),
            FormBorderStyle = FormBorderStyle.Sizable,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = new Font("Segoe UI", 9.5f),
            BackColor = Color.FromArgb(245, 243, 239)
        };

        var header = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18, 14, 18, 10),
            BackColor = Color.FromArgb(245, 243, 239)
        };

        var rightControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty
        };

        var progressLabel = new Label
        {
            Text = isTr ? "0 / 3 yapıştırıldı" : "0 / 3 pasted",
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(0, 6, 12, 0),
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(72, 62, 48)
        };

        var closeBtn = new Button
        {
            Text = isTr ? "Kapat" : "Close",
            AutoSize = true,
            Padding = new Padding(12, 4, 12, 4),
            Margin = Padding.Empty
        };
        closeBtn.Click += (_, _) => CloseAll();

        rightControls.Controls.Add(progressLabel);
        rightControls.Controls.Add(closeBtn);

        var hint = new Label
        {
            Text = isTr
                ? "Önce Pano Modunu bağladığınız bölgeyle açın, soldaki her metni farklı bir yuvaya 2× dokunarak kopyalayın, sonra sağdaki 3 kutuya 1× dokunarak yapıştırın."
                : "First open Clipboard Mode from your bound zone, 2× tap to copy each text on the left into a slot, then 1× tap to paste them into the 3 boxes on the right.",
            AutoSize = true,
            Dock = DockStyle.Left,
            Margin = new Padding(0, 4, 16, 0),
            ForeColor = Color.FromArgb(45, 45, 45)
        };

        void UpdateHintWrap()
        {
            int reserved = rightControls.Width > 0 ? rightControls.Width : rightControls.PreferredSize.Width;
            int avail = Math.Max(260, header.ClientSize.Width - header.Padding.Horizontal - reserved - 24);
            hint.MaximumSize = new Size(avail, 0);
        }

        header.Controls.Add(hint);
        header.Controls.Add(rightControls);
        header.Layout += (_, _) => UpdateHintWrap();
        form.Resize += (_, _) => UpdateHintWrap();

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 4, 18, 18),
            ColumnCount = 2,
            RowCount = 1
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Left column: 3 wrapped read-only source texts
        var leftPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0, 0, 12, 0),
            Padding = Padding.Empty
        };
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 33.34f));

        for (int i = 0; i < 3; i++)
        {
            var group = new GroupBox
            {
                Text = isTr ? $"Metin {i + 1}" : $"Text {i + 1}",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, i == 2 ? 0 : 10),
                Padding = new Padding(10, 8, 10, 10)
            };
            var box = new TextBox
            {
                Name = $"sourceBox{i + 1}",
                AccessibleName = isTr ? $"Kaynak Metin {i + 1}" : $"Source Text {i + 1}",
                Text = activeSamples[i],
                ReadOnly = true,
                Multiline = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10.25f),
                BackColor = Color.White,
                Cursor = Cursors.IBeam
            };
            box.Enter += (_, _) => box.SelectAll();
            box.MouseUp += (_, _) =>
            {
                if (box.SelectionLength == 0) box.SelectAll();
            };
            group.Controls.Add(box);
            leftPanel.Controls.Add(group, 0, i);
        }

        // Right canvas: 3 staggered paste target boxes
        var rightCanvas = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(238, 235, 229)
        };

        var targetGroups = new GroupBox[3];
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            string baseTitle = isTr ? $"Yapıştırma Hedefi #{idx + 1}" : $"Paste Target #{idx + 1}";
            var group = new GroupBox
            {
                Text = baseTitle,
                Padding = new Padding(8, 6, 8, 8),
                BackColor = Color.FromArgb(245, 243, 239)
            };
            var box = new TextBox
            {
                Name = $"targetBox{idx + 1}",
                AccessibleName = baseTitle,
                Multiline = true,
                WordWrap = true,
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Segoe UI", 10.25f),
                PlaceholderText = isTr ? $"Metin {idx + 1} içeriğini buraya yapıştırın..." : $"Paste Text {idx + 1} here..."
            };
            box.TextChanged += (_, _) =>
            {
                bool hasText = MatchesAnySample(box.Text);
                filled[idx] = hasText;
                group.Text = hasText ? $"{baseTitle} ✓" : baseTitle;
                int count = (filled[0] ? 1 : 0) + (filled[1] ? 1 : 0) + (filled[2] ? 1 : 0);
                progressLabel.Text = count == 3
                    ? (isTr ? "3 / 3 tamamlandı ✓" : "3 / 3 completed ✓")
                    : (isTr ? $"{count} / 3 yapıştırıldı" : $"{count} / 3 pasted");

                if (!completedFired && count == 3)
                {
                    completedFired = true;
                    try { onAllCompleted?.Invoke(); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("clipboard", "practice.completed-callback", "Could not notify practice completion.", error: ex);
                    }
                }
            };
            group.Controls.Add(box);
            targetGroups[idx] = group;
            rightCanvas.Controls.Add(group);
        }

        void ApplyStaggeredLayout()
        {
            var rects = ComputeStaggeredTargetRects(rightCanvas.ClientSize);
            for (int i = 0; i < targetGroups.Length; i++)
                targetGroups[i].Bounds = rects[i];
        }

        rightCanvas.Layout += (_, _) => ApplyStaggeredLayout();
        rightCanvas.Resize += (_, _) => ApplyStaggeredLayout();

        body.Controls.Add(leftPanel, 0, 0);
        body.Controls.Add(rightCanvas, 1, 0);

        form.Controls.Add(body);
        form.Controls.Add(header);

        UpdateHintWrap();
        ApplyStaggeredLayout();
        return form;
    }
}
