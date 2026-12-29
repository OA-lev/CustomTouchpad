#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

/// <summary>
/// WebView2 Blok Editörü için görsel şablon yönetimi, AltGr ile pencere seçip dondurma, PNG içe aktarma ve canlı test köprüsü.
/// </summary>
internal sealed class ImageTemplateAdapter
{
    private readonly Func<ImageMacroEngine> _engineFactory;
    private readonly Func<string?> _pngFilePicker;
    private readonly Func<string?, Task<FreezeCaptureResult?>> _freezeCaptureRunner;
    private readonly Action<Rectangle> _highlightMatch;

    public ImageTemplateAdapter(
        Func<ImageMacroEngine>? engineFactory = null,
        Func<string?>? pngFilePicker = null,
        Func<FreezeCaptureResult?>? freezeCaptureRunner = null,
        Action<Rectangle>? highlightMatch = null)
    {
        _engineFactory = engineFactory ?? (() => ImageMacroEngine.Current);
        _pngFilePicker = pngFilePicker ?? PickPngFileOnUiThread;
        _freezeCaptureRunner = freezeCaptureRunner != null
            ? _ => Task.FromResult(freezeCaptureRunner())
            : RunDefaultFreezeCaptureAsync;
        _highlightMatch = highlightMatch ?? ShowDefaultMatchHighlight;
    }

    public async Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        var body = payload ?? default;
        return method switch
        {
            "template.list" => BuildListPayload(),
            "template.preview" => BuildPreviewPayload(RequireString(body, "id")),
            "template.captureFreeze" => await CaptureFreezeAsync(body),
            "template.importPng" => ImportPng(body),
            "template.updatePolicy" => UpdatePolicy(body),
            "template.delete" => DeleteTemplate(body),
            "template.testFind" => await TestFindAsync(body),
            _ => throw new InvalidOperationException("Unknown image target method: " + method)
        };
    }

    private object BuildListPayload()
    {
        var store = _engineFactory().GetStore();
        var items = store.List().Select(t => ToDto(store, t)).ToArray();
        return new { items };
    }

    private object BuildPreviewPayload(string id)
    {
        var store = _engineFactory().GetStore();
        var tpl = store.Get(id) ?? throw new InvalidOperationException("Image target not found: " + id);
        return new
        {
            id = tpl.Id,
            previewDataUrl = ReadPreviewDataUrl(store, tpl.Id),
            censored = tpl.Context.Censored,
            width = tpl.Geometry.ButtonWidth,
            height = tpl.Geometry.ButtonHeight
        };
    }

    private async Task<object?> CaptureFreezeAsync(JsonElement body)
    {
        string? name = GetString(body, "name");
        string? appHint = GetString(body, "appHint");
        string? replaceId = GetString(body, "replaceId");

        var result = await _freezeCaptureRunner(name);
        if (result == null)
            return new { cancelled = true };

        var store = _engineFactory().GetStore();
        string? effectiveAppHint = !string.IsNullOrWhiteSpace(appHint) ? appHint : result.AppHint;
        ImageTemplate saved = !string.IsNullOrWhiteSpace(replaceId) && store.Get(replaceId) != null
            ? store.ReplaceFromCapture(
                replaceId,
                result.Frame,
                result.LocalButtonRect,
                result.Name,
                result.Censored,
                effectiveAppHint,
                result.WindowState)
            : store.CreateFromCapture(
                result.Frame,
                result.LocalButtonRect,
                result.Name,
                censored: result.Censored,
                appHint: effectiveAppHint,
                recordedWindowState: result.WindowState);

        var items = store.List().Select(t => ToDto(store, t)).ToArray();
        return new
        {
            cancelled = false,
            template = ToDto(store, saved),
            items
        };
    }

    private object ImportPng(JsonElement body)
    {
        string? path = GetString(body, "path");
        if (string.IsNullOrWhiteSpace(path))
            path = _pngFilePicker();
        if (string.IsNullOrWhiteSpace(path))
            return new { cancelled = true };

        string? requestedName = GetString(body, "name");
        string finalName = string.IsNullOrWhiteSpace(requestedName)
            ? Path.GetFileNameWithoutExtension(path)
            : requestedName.Trim();
        if (string.IsNullOrWhiteSpace(finalName))
            finalName = "Imported target";

        var store = _engineFactory().GetStore();
        var saved = store.ImportFromPng(path, finalName);
        var items = store.List().Select(t => ToDto(store, t)).ToArray();
        return new
        {
            cancelled = false,
            template = ToDto(store, saved),
            items
        };
    }

    private object UpdatePolicy(JsonElement body)
    {
        string id = RequireString(body, "id");
        var store = _engineFactory().GetStore();
        var existing = store.Get(id) ?? throw new InvalidOperationException("Image target not found: " + id);

        string nextName = GetString(body, "name")?.Trim() is { Length: > 0 } n ? n : existing.Name;

        SearchScopeMode nextScope = existing.SearchScope.Mode;
        if (GetString(body, "searchScopeMode") is { Length: > 0 } scopeStr && Enum.TryParse<SearchScopeMode>(scopeStr, true, out var parsedScope))
            nextScope = parsedScope;

        string? nextQuadrant = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("quadrant", out var qProp)
            ? (qProp.ValueKind == JsonValueKind.String ? qProp.GetString() : null)
            : existing.SearchScope.Quadrant;

        DisambiguationMode nextDisamb = existing.Disambiguation.Mode;
        if (GetString(body, "disambiguationMode") is { Length: > 0 } disambStr && Enum.TryParse<DisambiguationMode>(disambStr, true, out var parsedDisamb))
            nextDisamb = parsedDisamb;

        var matching = existing.Matching with
        {
            EnableColorGate = GetBool(body, "enableColorGate") ?? existing.Matching.EnableColorGate,
            ThemeInvariant = GetBool(body, "themeInvariant") ?? existing.Matching.ThemeInvariant,
            EnableClearTypeFilter = GetBool(body, "enableClearTypeFilter") ?? existing.Matching.EnableClearTypeFilter,
            EnableMultiScale = GetBool(body, "enableMultiScale") ?? existing.Matching.EnableMultiScale,
            MinScore = GetDouble(body, "minScore") is { } ms ? Math.Clamp(ms, 0.50, 0.99) : existing.Matching.MinScore
        };

        var updated = existing with
        {
            Name = nextName,
            UpdatedAtUtc = DateTime.UtcNow,
            SearchScope = existing.SearchScope with
            {
                Mode = nextScope,
                Quadrant = nextScope == SearchScopeMode.Quadrant ? (string.IsNullOrWhiteSpace(nextQuadrant) ? "TopLeft" : nextQuadrant) : null
            },
            Disambiguation = existing.Disambiguation with { Mode = nextDisamb },
            Matching = matching
        };

        store.Save(updated);
        var items = store.List().Select(t => ToDto(store, t)).ToArray();
        return new
        {
            template = ToDto(store, updated),
            items
        };
    }

    private object DeleteTemplate(JsonElement body)
    {
        string id = RequireString(body, "id");
        var store = _engineFactory().GetStore();
        bool deleted = store.Delete(id);
        var items = store.List().Select(t => ToDto(store, t)).ToArray();
        return new { deleted, items };
    }

    private async Task<object> TestFindAsync(JsonElement body)
    {
        string id = RequireString(body, "id");
        bool hideWindow = GetBool(body, "hideSettingsWindow") ?? true;

        var engine = _engineFactory();
        List<Form>? hidden = null;
        try
        {
            if (hideWindow)
            {
                hidden = HideSettingsFormsTemporarily();
                if (hidden.Count > 0)
                    await Task.Delay(180);
            }

            var res = engine.FindOnce(id, fallbackToVirtualDesktop: true);
            if (res.Found && res.Match != null)
            {
                _highlightMatch(res.Match.ScreenBounds);
                if (hidden != null && hidden.Count > 0)
                    await Task.Delay(1900);
            }

            return new
            {
                found = res.Found,
                reason = res.Reason,
                stage = res.Stage.ToString(),
                elapsedMs = Math.Round(res.ElapsedMs, 2),
                bestScore = Math.Round(res.BestScore, 4),
                secondBestScore = Math.Round(res.SecondBestScore, 4),
                secondBestMargin = Math.Round(res.SecondBestMargin, 4),
                clickX = res.Match?.ClickPoint.X,
                clickY = res.Match?.ClickPoint.Y,
                bounds = res.Match == null ? null : new
                {
                    x = res.Match.ScreenBounds.X,
                    y = res.Match.ScreenBounds.Y,
                    width = res.Match.ScreenBounds.Width,
                    height = res.Match.ScreenBounds.Height
                },
                candidateCount = res.Candidates.Count
            };
        }
        finally
        {
            if (hidden != null && hidden.Count > 0)
                RestoreHiddenSettingsForms(hidden);
        }
    }

    private static object ToDto(ImageTemplateStore store, ImageTemplate t) => new
    {
        id = t.Id,
        name = t.Name,
        width = t.Geometry.ButtonWidth,
        height = t.Geometry.ButtonHeight,
        censored = t.Context.Censored,
        appHint = t.AppHint ?? "",
        searchScopeMode = t.SearchScope.Mode.ToString(),
        quadrant = t.SearchScope.Quadrant ?? "TopLeft",
        disambiguationMode = t.Disambiguation.Mode.ToString(),
        enableColorGate = t.Matching.EnableColorGate,
        themeInvariant = t.Matching.ThemeInvariant,
        enableClearTypeFilter = t.Matching.EnableClearTypeFilter,
        enableMultiScale = t.Matching.EnableMultiScale,
        minScore = t.Matching.MinScore,
        previewDataUrl = ReadPreviewDataUrl(store, t.Id)
    };

    private static string? ReadPreviewDataUrl(ImageTemplateStore store, string id)
    {
        byte[]? bytes = store.ReadPreviewPng(id);
        return bytes is { Length: > 0 } ? "data:image/png;base64," + Convert.ToBase64String(bytes) : null;
    }

    private async Task<FreezeCaptureResult?> RunDefaultFreezeCaptureAsync(string? defaultName)
    {
        var capture = _engineFactory().CaptureProvider;
        Form? anchor = Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        var host = Program.SettingsHost;
        List<(Form Form, FormWindowState PreviousState)>? minimized = null;
        if (host != null)
        {
            void SuspendAndShowHud()
            {
                host.SuspendForElementPicker(true);
                PickerMiniHudForm.UpdateSimple(
                    "AltGr + click: Select window to capture",
                    "AltGr + left-click a window to open region capture · Esc: Cancel");
            }
            if (anchor != null && anchor.InvokeRequired)
                anchor.BeginInvoke(SuspendAndShowHud);
            else
                SuspendAndShowHud();
        }
        else
        {
            minimized = MinimizeSettingsForms();
        }
        try
        {
            IntPtr? pickedHwnd = await PickWindowWithAltGrAsync(anchor);
            if (pickedHwnd is not { } hwnd || hwnd == IntPtr.Zero)
                return null;

            // AltGr seçim kenarlığının ekrandan tamamen temizlenmesi için kısa bekleme
            await Task.Delay(60);

            if (anchor != null && anchor.InvokeRequired)
            {
                var tcs = new TaskCompletionSource<FreezeCaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
                anchor.BeginInvoke(() =>
                {
                    try { tcs.SetResult(FreezeCaptureOverlayForm.CaptureAndSelect(capture, hwnd, defaultName)); }
                    catch (Exception ex) { tcs.SetException(ex); }
                });
                return await tcs.Task;
            }

            return FreezeCaptureOverlayForm.CaptureAndSelect(capture, hwnd, defaultName);
        }
        finally
        {
            if (host != null)
            {
                if (anchor != null && anchor.InvokeRequired)
                    anchor.BeginInvoke(() => host.SuspendForElementPicker(false));
                else
                    host.SuspendForElementPicker(false);
            }
            else if (minimized != null)
            {
                RestoreSettingsForms(minimized);
            }
        }
    }

    internal static Task<IntPtr?> PickWindowWithAltGrAsync(Form? anchor, string? statusText = null)
    {
        var tcs = new TaskCompletionSource<IntPtr?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void StartOnUi()
        {
            AltGrWindowPicker? picker = null;
            try
            {
                picker = new AltGrWindowPicker();
                void Finish(IntPtr? hwnd)
                {
                    if (picker != null)
                    {
                        try
                        {
                            picker.ClearElement();
                            picker.Dispose();
                        }
                        catch
                        {
                        }
                        picker = null;
                    }
                    tcs.TrySetResult(hwnd);
                }

                picker.Selected += hwnd => Finish(hwnd);
                picker.Notice += msg =>
                {
                    if (picker != null && !picker.IsArmed && (msg == null || !msg.Contains("selected", StringComparison.OrdinalIgnoreCase) && !msg.Contains("seçildi", StringComparison.OrdinalIgnoreCase)))
                        Finish(null);
                };
                picker.Arm(windowOnly: true);
                if (!picker.IsArmed)
                    Finish(null);
                else
                    Program.SetStatus(statusText ?? "Hold Ctrl (or AltGr) and click the window containing the target; Esc to cancel.");
            }
            catch (Exception ex)
            {
                try { picker?.Dispose(); } catch { }
                tcs.TrySetException(ex);
            }
        }

        if (anchor != null && !anchor.IsDisposed && anchor.InvokeRequired)
            anchor.BeginInvoke(StartOnUi);
        else
            StartOnUi();

        return tcs.Task;
    }

    private static string? PickPngFileOnUiThread()
    {
        Control? anchor = Application.OpenForms.Cast<Control?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        string? ShowDialog()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Select target image (PNG)",
                Filter = "Image Files (*.png;*.bmp;*.jpg;*.jpeg)|*.png;*.bmp;*.jpg;*.jpeg",
                Multiselect = false
            };
            return (anchor != null ? dlg.ShowDialog(anchor) : dlg.ShowDialog()) == DialogResult.OK ? dlg.FileName : null;
        }

        if (anchor != null && anchor.InvokeRequired)
        {
            string? selected = null;
            Exception? failure = null;
            var done = new ManualResetEventSlim(false);
            anchor.BeginInvoke(() =>
            {
                try { selected = ShowDialog(); }
                catch (Exception ex) { failure = ex; }
                finally { done.Set(); }
            });
            done.Wait();
            if (failure != null) throw failure;
            return selected;
        }

        return ShowDialog();
    }

    private static List<Form> HideSettingsFormsTemporarily()
    {
        var result = new List<Form>();
        Form? first = Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        if (first == null)
            return result;

        void Work()
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToArray())
            {
                if (f.IsDisposed || !f.Visible || f is CanvasForm || f is MatchHighlightOverlayForm)
                    continue;
                result.Add(f);
                f.Visible = false;
            }
        }

        if (first.InvokeRequired)
        {
            var done = new ManualResetEventSlim(false);
            first.BeginInvoke(() => { try { Work(); } finally { done.Set(); } });
            done.Wait();
        }
        else
        {
            Work();
        }

        return result;
    }

    private static void RestoreHiddenSettingsForms(List<Form> list)
    {
        if (list.Count == 0)
            return;
        Form anchor = list[0];
        if (anchor.IsDisposed)
            return;

        void Work()
        {
            foreach (var form in list)
            {
                if (form.IsDisposed) continue;
                form.Visible = true;
                form.Activate();
            }
        }

        if (anchor.InvokeRequired)
            anchor.BeginInvoke(Work);
        else
            Work();
    }

    private static List<(Form Form, FormWindowState PreviousState)> MinimizeSettingsForms()
    {
        var result = new List<(Form, FormWindowState)>();
        Form? first = Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        if (first == null)
            return result;

        void Work()
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToArray())
            {
                if (f.IsDisposed || !f.Visible || f is CanvasForm || f.WindowState == FormWindowState.Minimized)
                    continue;
                result.Add((f, f.WindowState));
                f.WindowState = FormWindowState.Minimized;
            }
        }

        if (first.InvokeRequired)
        {
            var done = new ManualResetEventSlim(false);
            first.BeginInvoke(() => { try { Work(); } finally { done.Set(); } });
            done.Wait();
        }
        else
        {
            Work();
        }

        return result;
    }

    private static void RestoreSettingsForms(List<(Form Form, FormWindowState PreviousState)> list)
    {
        if (list.Count == 0)
            return;
        Form anchor = list[0].Form;
        if (anchor.IsDisposed)
            return;

        void Work()
        {
            foreach (var (form, prev) in list)
            {
                if (form.IsDisposed) continue;
                form.WindowState = prev == FormWindowState.Minimized ? FormWindowState.Normal : prev;
                form.Activate();
            }
        }

        if (anchor.InvokeRequired)
            anchor.BeginInvoke(Work);
        else
            Work();
    }

    private static void ShowDefaultMatchHighlight(Rectangle screenBounds)
    {
        if (screenBounds.Width <= 0 || screenBounds.Height <= 0)
            return;
        Form? anchor = Application.OpenForms.Cast<Form?>().FirstOrDefault(f => f != null && !f.IsDisposed);
        if (anchor == null)
            return;

        void Spawn()
        {
            var overlay = new MatchHighlightOverlayForm(screenBounds);
            overlay.Show();
        }

        if (anchor.InvokeRequired)
            anchor.BeginInvoke(Spawn);
        else
            Spawn();
    }

    private sealed class MatchHighlightOverlayForm : Form
    {
        private const int HoldMs = 2100;
        private const int FadeMs = 400;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly long _startTick;

        public MatchHighlightOverlayForm(Rectangle screenBounds)
        {
            var expanded = Rectangle.Inflate(screenBounds, 6, 6);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = expanded;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Opacity = 1.0;

            _startTick = Environment.TickCount64;
            _timer = new System.Windows.Forms.Timer { Interval = 30 };
            _timer.Tick += (_, _) =>
            {
                long elapsed = Environment.TickCount64 - _startTick;
                if (elapsed >= HoldMs + FadeMs)
                {
                    _timer.Stop();
                    Close();
                    Dispose();
                    return;
                }
                if (elapsed > HoldMs)
                {
                    float t = Math.Clamp((elapsed - HoldMs) / (float)FadeMs, 0f, 1f);
                    Opacity = Math.Max(0.0, 1.0 - t * t);
                }
            };
            _timer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            using var outerPen = new Pen(Color.FromArgb(255, 21, 20, 18), 2f);
            using var innerPen = new Pen(Color.FromArgb(255, 212, 163, 94), 3f);
            using var cornerPen = new Pen(Color.FromArgb(255, 242, 192, 87), 3f);
            e.Graphics.DrawRectangle(outerPen, 1, 1, w - 3, h - 3);
            e.Graphics.DrawRectangle(innerPen, 3, 3, w - 7, h - 7);

            int tick = Math.Min(12, Math.Min(w, h) / 3);
            if (tick >= 4)
            {
                e.Graphics.DrawLine(cornerPen, 3, 3, 3 + tick, 3);
                e.Graphics.DrawLine(cornerPen, 3, 3, 3, 3 + tick);
                e.Graphics.DrawLine(cornerPen, w - 4, 3, w - 4 - tick, 3);
                e.Graphics.DrawLine(cornerPen, w - 4, 3, w - 4, 3 + tick);
                e.Graphics.DrawLine(cornerPen, 3, h - 4, 3 + tick, h - 4);
                e.Graphics.DrawLine(cornerPen, 3, h - 4, 3, h - 4 - tick);
                e.Graphics.DrawLine(cornerPen, w - 4, h - 4, w - 4 - tick, h - 4);
                e.Graphics.DrawLine(cornerPen, w - 4, h - 4, w - 4, h - 4 - tick);
            }
        }
    }

    private static string RequireString(JsonElement obj, string name)
        => GetString(obj, name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Eksik alan: {name}");

    private static string? GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool? GetBool(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : null;

    private static double? GetDouble(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number
            ? prop.GetDouble()
            : null;
}
