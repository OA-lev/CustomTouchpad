using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CustomTouchpad;

public sealed class SystemMacroForm : Form
{
    private readonly WindowsMacroService _service;
    private readonly List<AutomationStep> _steps = new();
    private string? _currentId;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _runCts;
    private Action? _onSoundLibraryChanged;
    private bool _disposed;
    private bool _busy;
    private bool _loadingStep;

    private readonly ComboBox _saved = new() { Name = "systemSaved", Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _name = new() { Name = "systemName", Width = 300 };
    private readonly ListBox _stepsList = new() { Name = "systemSteps", Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly ComboBox _command = new() { Name = "systemCommand", Width = 360, DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
    private readonly Label _commandHelp = new() { Name = "systemCommandHelp", AutoSize = true, MaximumSize = new Size(360, 0), Tag = "hint" };
    private readonly FlowLayoutPanel _paramsPanel = new() { Name = "systemParams", Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
    private readonly NumericUpDown _delayMs = new() { Name = "systemDelayMs", Minimum = 0, Maximum = 30000, Value = 500, Increment = 100, Width = 85 };
    private readonly Label _status = new() { Name = "systemStatus", Text = "Hazır.", Tag = "hint", AutoEllipsis = true, AutoSize = false, Height = 28, Width = 560 };

    private readonly Button _btnLoad = new() { Text = "Aç", Name = "systemLoad", AutoSize = true };
    private readonly Button _btnNew = new() { Text = "Yeni", Name = "systemNew", AutoSize = true };
    private readonly Button _btnDelete = new() { Text = "Kaydı sil", Name = "systemDelete", AutoSize = true };

    private readonly Button _addStep = new() { Text = "Adım ekle", Name = "systemAddStep", AutoSize = true };
    private readonly Button _updateStep = new() { Text = "Seçili adımı güncelle", Name = "systemUpdateStep", AutoSize = true };
    private readonly Button _addDelay = new() { Text = "Bekleme ekle", Name = "systemAddDelay", AutoSize = true };

    private readonly Button _btnUp = new() { Text = "↑", Name = "systemUp", AutoSize = true };
    private readonly Button _btnDown = new() { Text = "↓", Name = "systemDown", AutoSize = true };
    private readonly Button _btnRemove = new() { Text = "Adımı sil", Name = "systemRemove", AutoSize = true };

    private readonly Button _btnSave = new() { Text = "Kaydet", Name = "systemSave", AutoSize = true };
    private readonly Button _btnRun = new() { Text = "Çalıştır", Name = "systemRun", AutoSize = true };
    private readonly Button _btnCancel = new() { Text = "Durdur", Name = "systemCancel", AutoSize = true };

    internal IReadOnlyList<AutomationStep> StepsForTest => _steps;
    internal AutomationMacroDefinition BuildDefinitionForTest() => BuildDefinition(_name.Text.Trim());

    private void LoadSelectedDefinition()
    {
            if (_saved.SelectedItem is AutomationMacroDefinition def)
            {
                _currentId = def.Id;
                _name.Text = def.Name;
                _steps.Clear();
                _steps.AddRange(def.Steps.Select(s => s with { }));
                RefreshStepsList();
                _status.Text = $"'{def.Name}' yüklendi.";
            }
            else
            {
                _status.Text = "Açmak için kayıtlı bir makro seçin.";
            }
    }

    internal void OpenDefinition(string id)
    {
        _saved.SelectedItem = _saved.Items.Cast<AutomationMacroDefinition>().FirstOrDefault(d => d.Id == id);
        LoadSelectedDefinition();
    }

    public SystemMacroForm(WindowsMacroService service)
    {
        _service = service;
        Name = "systemMacroForm";
        Text = "Sistem makroları";
        Width = 900;
        Height = 640;
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterParent;
        Font = UiTheme.Body;
        BackColor = UiTheme.Back;
        ForeColor = UiTheme.Text;

        _status.ForeColor = UiTheme.Muted;
        _commandHelp.ForeColor = UiTheme.Muted;

        UiTheme.Style(_btnLoad, "secondary");
        UiTheme.Style(_btnNew, "secondary");
        UiTheme.Style(_btnDelete, "danger");

        UiTheme.Style(_addStep, "primary");
        UiTheme.Style(_updateStep, "secondary");
        UiTheme.Style(_addDelay, "secondary");

        UiTheme.Style(_btnUp, "secondary");
        UiTheme.Style(_btnDown, "secondary");
        UiTheme.Style(_btnRemove, "danger");

        UiTheme.Style(_btnSave, "primary");
        UiTheme.Style(_btnRun, "secondary");
        UiTheme.Style(_btnCancel, "secondary");

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(10)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Üst satır
        var topRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
        topRow.Controls.AddRange(new Control[] { _saved, _btnLoad, _btnNew, _btnDelete });
        table.Controls.Add(topRow, 0, 0);

        // 2. Makro adı satırı
        var nameRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
        var nameLabel = new Label { Text = "Makro adı", AutoSize = true, Margin = new Padding(3, 7, 6, 3) };
        nameRow.Controls.AddRange(new Control[] { nameLabel, _name });
        table.Controls.Add(nameRow, 0, 1);

        // 3. Orta bölüm: solda systemSteps, sağda "Adım düzenle" kartı
        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 6) };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        middle.Controls.Add(_stepsList, 0, 0);

        var card = UiTheme.Card("Adım düzenle");
        card.Dock = DockStyle.Fill;
        card.AutoSize = false;

        var cardInner = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0)
        };
        cardInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cardInner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cardInner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cardInner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        cardInner.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _command.Margin = new Padding(0, 0, 0, 6);
        _commandHelp.Margin = new Padding(0, 0, 0, 8);
        _paramsPanel.Margin = new Padding(0, 0, 0, 6);

        var stepButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        var delayLabel = new Label { Text = "Gecikme (ms):", AutoSize = true, Margin = new Padding(6, 7, 3, 3) };
        stepButtons.Controls.AddRange(new Control[] { _addStep, _updateStep, _addDelay, delayLabel, _delayMs });

        cardInner.Controls.Add(_command, 0, 0);
        cardInner.Controls.Add(_commandHelp, 0, 1);
        cardInner.Controls.Add(_paramsPanel, 0, 2);
        cardInner.Controls.Add(stepButtons, 0, 3);
        card.Controls.Add(cardInner);
        middle.Controls.Add(card, 1, 0);
        table.Controls.Add(middle, 0, 2);

        // 4. Adım sırası satırı
        var orderRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
        orderRow.Controls.AddRange(new Control[] { _btnUp, _btnDown, _btnRemove });
        table.Controls.Add(orderRow, 0, 3);

        // 5. Alt satır
        var bottomRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _status.Margin = new Padding(10, 6, 0, 0);
        bottomRow.Controls.AddRange(new Control[] { _btnSave, _btnRun, _btnCancel, _status });
        table.Controls.Add(bottomRow, 0, 4);

        Controls.Add(table);

        // Komut biçimlendirme ve seçim
        _command.Format += (_, e) =>
        {
            if (e.ListItem is SystemCommandInfo info)
                e.Value = $"{info.Category} • {info.Title}";
        };

        _command.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingStep) return;
            if (_command.SelectedItem is SystemCommandInfo info)
            {
                _commandHelp.Text = info.Description;
                RebuildParamControls(info);
            }
            else
            {
                _commandHelp.Text = _command.Items.Count == 0 ? "Yüklü sistem komutu yok." : "";
                RebuildParamControls(null);
            }
        };

        // Adım seçildiğinde editöre yükleme
        _stepsList.SelectedIndexChanged += (_, _) =>
        {
            int idx = _stepsList.SelectedIndex;
            bool hasSel = idx >= 0 && idx < _steps.Count;
            _btnUp.Enabled = hasSel && idx > 0;
            _btnDown.Enabled = hasSel && idx < _steps.Count - 1;
            _btnRemove.Enabled = hasSel;
            _updateStep.Enabled = hasSel && (_steps[idx].Kind == WindowsStepKind.Delay || _command.SelectedItem != null);

            if (!hasSel) return;
            var step = _steps[idx];
            if (step.Kind == WindowsStepKind.SystemCommand)
            {
                if (SystemCommandCall.TryParse(step.Text, out var call, out _))
                {
                    var info = SystemCommandRegistry.Find(call.Id);
                    if (info != null)
                    {
                        _loadingStep = true;
                        try
                        {
                            for (int i = 0; i < _command.Items.Count; i++)
                            {
                                if (_command.Items[i] is SystemCommandInfo sci && string.Equals(sci.Id, info.Id, StringComparison.OrdinalIgnoreCase))
                                {
                                    _command.SelectedIndex = i;
                                    break;
                                }
                            }
                            _commandHelp.Text = info.Description;
                            RebuildParamControls(info, call.Args);
                        }
                        finally
                        {
                            _loadingStep = false;
                        }
                    }
                    else
                    {
                        _status.Text = "Bu komutun sağlayıcısı yüklü değil.";
                    }
                }
            }
            else if (step.Kind == WindowsStepKind.Delay)
            {
                if (int.TryParse(step.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) && ms >= _delayMs.Minimum && ms <= _delayMs.Maximum)
                {
                    _delayMs.Value = ms;
                }
            }
        };

        // Adım ekle
        _addStep.Click += (_, _) =>
        {
            if (_command.SelectedItem is not SystemCommandInfo info)
            {
                _status.Text = "Bir komut seçin.";
                return;
            }
            var args = CollectArgs(info);
            var call = new SystemCommandCall(info.Id, args);
            string? err = SystemCommandRegistry.Validate(call);
            if (err != null)
            {
                _status.Text = err;
                return;
            }
            var step = new AutomationStep(WindowsStepKind.SystemCommand, null, call.ToJson(), 10000);
            _steps.Add(step);
            RefreshStepsList();
            _stepsList.SelectedIndex = _steps.Count - 1;
            _status.Text = $"'{info.Title}' adımı eklendi.";
        };

        // Seçili adımı güncelle
        _updateStep.Click += (_, _) =>
        {
            int idx = _stepsList.SelectedIndex;
            if (idx < 0 || idx >= _steps.Count)
            {
                _status.Text = "Güncellenecek bir adım seçin.";
                return;
            }
            if (_steps[idx].Kind == WindowsStepKind.Delay)
            {
                int ms = (int)_delayMs.Value;
                _steps[idx] = new AutomationStep(WindowsStepKind.Delay, null, ms.ToString(CultureInfo.InvariantCulture), 30000);
                RefreshStepsList();
                _stepsList.SelectedIndex = idx;
                _status.Text = "Seçili bekleme adımı güncellendi.";
                return;
            }
            if (_command.SelectedItem is not SystemCommandInfo info)
            {
                _status.Text = "Bir komut seçin.";
                return;
            }
            var args = CollectArgs(info);
            var call = new SystemCommandCall(info.Id, args);
            string? err = SystemCommandRegistry.Validate(call);
            if (err != null)
            {
                _status.Text = err;
                return;
            }
            var step = new AutomationStep(WindowsStepKind.SystemCommand, null, call.ToJson(), 10000);
            _steps[idx] = step;
            RefreshStepsList();
            _stepsList.SelectedIndex = idx;
            _status.Text = "Seçili adım güncellendi.";
        };

        // Bekleme ekle
        _addDelay.Click += (_, _) =>
        {
            int ms = (int)_delayMs.Value;
            var step = new AutomationStep(WindowsStepKind.Delay, null, ms.ToString(CultureInfo.InvariantCulture), 30000);
            _steps.Add(step);
            RefreshStepsList();
            _stepsList.SelectedIndex = _steps.Count - 1;
            _status.Text = $"Bekleme ({ms} ms) eklendi.";
        };

        // Adım sırası
        _btnUp.Click += (_, _) =>
        {
            int idx = _stepsList.SelectedIndex;
            if (idx > 0 && idx < _steps.Count)
            {
                var step = _steps[idx];
                _steps.RemoveAt(idx);
                _steps.Insert(idx - 1, step);
                RefreshStepsList();
                _stepsList.SelectedIndex = idx - 1;
            }
        };

        _btnDown.Click += (_, _) =>
        {
            int idx = _stepsList.SelectedIndex;
            if (idx >= 0 && idx < _steps.Count - 1)
            {
                var step = _steps[idx];
                _steps.RemoveAt(idx);
                _steps.Insert(idx + 1, step);
                RefreshStepsList();
                _stepsList.SelectedIndex = idx + 1;
            }
        };

        _btnRemove.Click += (_, _) =>
        {
            int idx = _stepsList.SelectedIndex;
            if (idx >= 0 && idx < _steps.Count)
            {
                _steps.RemoveAt(idx);
                RefreshStepsList();
                if (_steps.Count > 0)
                    _stepsList.SelectedIndex = Math.Min(idx, _steps.Count - 1);
                else
                    _stepsList.SelectedIndex = -1;
            }
        };

        // Aç
        _btnLoad.Click += (_, _) => LoadSelectedDefinition();

        // Yeni
        _btnNew.Click += (_, _) =>
        {
            _currentId = null;
            _name.Text = "";
            _steps.Clear();
            RefreshStepsList();
            _saved.SelectedIndex = -1;
            _status.Text = "Yeni makro.";
        };

        // Kaydı sil
        _btnDelete.Click += (_, _) =>
        {
            if (_saved.SelectedItem is AutomationMacroDefinition def)
            {
                try
                {
                    _service.Delete(AutomationTechnology.System, def.Id);
                    if (_currentId == def.Id)
                    {
                        _currentId = null;
                        _name.Text = "";
                        _steps.Clear();
                        RefreshStepsList();
                    }
                    RefreshSaved();
                    _status.Text = $"'{def.Name}' silindi.";
                }
                catch (Exception ex)
                {
                    _status.Text = ex.Message;
                }
            }
            else
            {
                _status.Text = "Silmek için bir kayıt seçin.";
            }
        };

        // Kaydet
        _btnSave.Click += (_, _) =>
        {
            ApplyPendingEditToSelectedStep();
            if (_steps.Count == 0)
            {
                _status.Text = "En az bir adım ekleyin.";
                return;
            }
            string name = _name.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                _status.Text = "Makro adı boş olamaz.";
                return;
            }
            try
            {
                var def = BuildDefinition(name);
                _service.Save(def);
                _currentId = def.Id;
                RefreshSaved();
                _status.Text = "Sistem makrosu kaydedildi. Jest bağlamak için Bağlar sayfasını kullanın.";
            }
            catch (Exception ex)
            {
                _status.Text = ex.Message;
            }
        };

        // Çalıştır
        _btnRun.Click += async (_, _) =>
        {
            if (_busy) return;
            ApplyPendingEditToSelectedStep();
            if (_steps.Count == 0)
            {
                _status.Text = "En az bir adım ekleyin.";
                return;
            }
            string name = string.IsNullOrWhiteSpace(_name.Text) ? "İsimsiz" : _name.Text.Trim();
            var def = BuildDefinition(name);
            _busy = true;
            _btnRun.Enabled = false;
            _runCts?.Dispose();
            _runCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            try
            {
                _status.Text = "Çalıştırılıyor…";
                var result = await _service.RunAsync(def, _runCts.Token);
                if (!IsDisposed)
                {
                    _status.Text = result.Status + " • " + result.Message;
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) _status.Text = "İşlem durduruldu.";
            }
            catch (Exception ex)
            {
                if (!IsDisposed) _status.Text = ex.Message;
            }
            finally
            {
                _busy = false;
                if (!IsDisposed) _btnRun.Enabled = true;
            }
        };

        // Durdur
        _btnCancel.Click += (_, _) =>
        {
            try
            {
                _runCts?.Cancel();
                _runCts?.Dispose();
                _runCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _status.Text = "İşlem durduruldu.";
            }
            catch (Exception ex)
            {
                _status.Text = ex.Message;
            }
        };

        FormClosed += (_, _) =>
        {
            try { _runCts?.Cancel(); } catch { }
            try { _lifetime.Cancel(); } catch { }
            if (_onSoundLibraryChanged != null)
            {
                try { SoundEngine.Library.Changed -= _onSoundLibraryChanged; } catch { }
                _onSoundLibraryChanged = null;
            }
        };

        _onSoundLibraryChanged = () =>
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed) return;
                    RefreshCommands();
                    int idx = _stepsList.SelectedIndex;
                    if (idx >= 0 && idx < _steps.Count && _steps[idx].Kind == WindowsStepKind.SystemCommand)
                    {
                        if (SystemCommandCall.TryParse(_steps[idx].Text, out var call, out _))
                        {
                            var info = SystemCommandRegistry.Find(call.Id);
                            if (info != null) RebuildParamControls(info, call.Args);
                        }
                    }
                });
            }
            catch { }
        };
        SoundEngine.Library.Changed += _onSoundLibraryChanged;

        RefreshCommands();
        RefreshSaved();
        RefreshStepsList();

        UiTheme.Apply(this);
    }

    private void RefreshCommands()
    {
        _command.Items.Clear();
        var commands = SystemCommandRegistry.Commands;
        if (commands.Count == 0)
        {
            _command.SelectedIndex = -1;
            _commandHelp.Text = "Yüklü sistem komutu yok.";
            _addStep.Enabled = false;
            _updateStep.Enabled = false;
            RebuildParamControls(null);
        }
        else
        {
            foreach (var cmd in commands)
            {
                _command.Items.Add(cmd);
            }
            _addStep.Enabled = true;
            _updateStep.Enabled = _stepsList.SelectedIndex >= 0;
            _command.SelectedIndex = 0;
        }
    }

    private void RefreshSaved()
    {
        _saved.Items.Clear();
        var list = _service.AutomationDefinitions
            .Where(d => d.Target.Technology == AutomationTechnology.System)
            .ToArray();
        int selIndex = -1;
        for (int i = 0; i < list.Length; i++)
        {
            _saved.Items.Add(list[i]);
            if (_currentId != null && list[i].Id == _currentId)
            {
                selIndex = i;
            }
        }
        _saved.SelectedIndex = selIndex;
    }

    private void RefreshStepsList()
    {
        _stepsList.BeginUpdate();
        try
        {
            int prevIdx = _stepsList.SelectedIndex;
            _stepsList.Items.Clear();
            for (int i = 0; i < _steps.Count; i++)
            {
                _stepsList.Items.Add(FormatStep(i, _steps[i]));
            }
            if (prevIdx >= 0 && prevIdx < _stepsList.Items.Count)
            {
                _stepsList.SelectedIndex = prevIdx;
            }
        }
        finally
        {
            _stepsList.EndUpdate();
        }
    }

    private static string FormatStep(int index, AutomationStep step)
    {
        int num = index + 1;
        if (step.Kind == WindowsStepKind.Delay)
        {
            return $"{num}. Bekle {step.Text} ms";
        }
        if (step.Kind == WindowsStepKind.SystemCommand)
        {
            if (SystemCommandCall.TryParse(step.Text, out var call, out _))
            {
                var info = SystemCommandRegistry.Find(call.Id);
                string title = info?.Title ?? call.Id;
                if (call.Args != null && call.Args.Count > 0)
                {
                    var summary = string.Join(", ", call.Args.Select(kv => $"{kv.Key}={kv.Value}"));
                    return $"{num}. {title} • {summary}";
                }
                return $"{num}. {title}";
            }
            return $"{num}. Sistem komutu";
        }
        return $"{num}. {step.Kind}";
    }

    private void RebuildParamControls(SystemCommandInfo? info, IReadOnlyDictionary<string, string>? values = null)
    {
        _paramsPanel.SuspendLayout();
        try
        {
            _paramsPanel.Controls.Clear();
            if (info == null) return;

            foreach (var param in info.Params)
            {
                string? existingVal = null;
                values?.TryGetValue(param.Name, out existingVal);

                var lbl = new Label
                {
                    Text = param.Title,
                    AutoSize = true,
                    Margin = new Padding(3, 7, 3, 3)
                };
                _paramsPanel.Controls.Add(lbl);

                Control inputCtrl;
                if (string.Equals(param.Kind, "choice", StringComparison.OrdinalIgnoreCase))
                {
                    var cb = new ComboBox
                    {
                        Name = "systemParam_" + param.Name,
                        Tag = param,
                        DropDownStyle = ComboBoxStyle.DropDownList,
                        Width = 200,
                        Margin = new Padding(3, 3, 8, 3)
                    };
                    if (!param.Required)
                    {
                        cb.Items.Add("");
                    }
                    if (param.Choices != null)
                    {
                        foreach (var c in param.Choices) cb.Items.Add(c);
                    }
                    if (existingVal != null && cb.Items.Contains(existingVal))
                    {
                        cb.SelectedItem = existingVal;
                    }
                    else
                    {
                        cb.SelectedIndex = cb.Items.Count > 0 ? 0 : -1;
                    }
                    cb.SelectedIndexChanged += (_, _) => ApplyPendingEditToSelectedStep();
                    inputCtrl = cb;
                }
                else if (string.Equals(param.Kind, "int", StringComparison.OrdinalIgnoreCase))
                {
                    var nud = new NumericUpDown
                    {
                        Name = "systemParam_" + param.Name,
                        Tag = param,
                        Minimum = param.Min,
                        Maximum = param.Max,
                        Width = 90,
                        Margin = new Padding(3, 3, 8, 3)
                    };
                    if (existingVal != null && int.TryParse(existingVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedVal) && parsedVal >= param.Min && parsedVal <= param.Max)
                    {
                        nud.Value = parsedVal;
                    }
                    else
                    {
                        nud.Value = Math.Clamp(param.Min, nud.Minimum, nud.Maximum);
                    }
                    nud.ValueChanged += (_, _) => ApplyPendingEditToSelectedStep();
                    inputCtrl = nud;
                }
                else
                {
                    var tb = new TextBox
                    {
                        Name = "systemParam_" + param.Name,
                        Tag = param,
                        Width = 200,
                        Margin = new Padding(3, 3, 8, 3),
                        Text = existingVal ?? ""
                    };
                    tb.TextChanged += (_, _) => ApplyPendingEditToSelectedStep();
                    inputCtrl = tb;
                }

                _paramsPanel.Controls.Add(inputCtrl);
                _paramsPanel.SetFlowBreak(inputCtrl, true);
            }
        }
        finally
        {
            _paramsPanel.ResumeLayout(true);
        }
        UiTheme.Apply(_paramsPanel);
    }

    private void ApplyPendingEditToSelectedStep()
    {
        if (_loadingStep) return;
        int idx = _stepsList.SelectedIndex;
        if (idx < 0 || idx >= _steps.Count) return;
        var currentStep = _steps[idx];
        if (currentStep.Kind == WindowsStepKind.SystemCommand)
        {
            if (_command.SelectedItem is not SystemCommandInfo info) return;
            var args = CollectArgs(info);
            var call = new SystemCommandCall(info.Id, args);
            string? err = SystemCommandRegistry.Validate(call);
            if (err == null)
            {
                _steps[idx] = new AutomationStep(WindowsStepKind.SystemCommand, null, call.ToJson(), 10000);
                RefreshStepsList();
            }
        }
    }

    private Dictionary<string, string> CollectArgs(SystemCommandInfo info)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Control c in _paramsPanel.Controls)
        {
            if (c.Tag is SystemCommandParam param)
            {
                if (c is NumericUpDown nud)
                {
                    args[param.Name] = ((int)nud.Value).ToString(CultureInfo.InvariantCulture);
                }
                else if (c is ComboBox cb)
                {
                    string val = (cb.SelectedItem?.ToString() ?? cb.Text).Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        args[param.Name] = val;
                    }
                }
                else if (c is TextBox tb)
                {
                    string val = tb.Text.Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        args[param.Name] = val;
                    }
                }
            }
        }
        return args;
    }

    private AutomationMacroDefinition BuildDefinition(string name)
    {
        return new AutomationMacroDefinition
        {
            Id = _currentId ?? Guid.NewGuid().ToString("N"),
            Name = name,
            ExecutionPolicy = ExecutionPolicy.ForegroundForbidden,
            BringToFrontBeforeRun = false,
            Target = new AutomationTarget(AutomationTechnology.System),
            Steps = _steps.Select(s => s with { }).ToList()
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_onSoundLibraryChanged != null)
            {
                try { SoundEngine.Library.Changed -= _onSoundLibraryChanged; } catch { }
                _onSoundLibraryChanged = null;
            }
            try { _runCts?.Cancel(); _runCts?.Dispose(); } catch { }
            try { _lifetime.Cancel(); _lifetime.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
