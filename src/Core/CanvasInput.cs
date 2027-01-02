using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CustomTouchpad;

internal sealed record TrainingStateSnapshot(
    bool Active,
    string GestureName,
    bool OrientationSensitive,
    string Stage,
    int AcceptedCount,
    string Message,
    bool Finished,
    bool AwaitingFirstConfirm,
    bool AwaitingConflictConfirm,
    string? ConflictGestureName,
    float ConflictScore,
    IReadOnlyList<PointF2D>? FirstDrawing);

public partial class CanvasForm
{
    private readonly TouchContactEngine _contacts = new();
    private readonly GestureComposition _gesture = new();
    private readonly List<PointF2D> _trace = new();
    private readonly List<PointF2D> _pendingTrace = new();
    private int _traceStroke;
    private bool _traceDirty;
    private bool _ebruStrokeActive;
    private bool _deferDrawingForFlick;
    private long _contactStartTick;
    private int _pttHoldRegion;
    private int _holdDispatchedRegion;
    internal int PttHoldRegionForTest => _pttHoldRegion;
    internal int HoldDispatchedRegionForTest => _holdDispatchedRegion;
    internal void SeedHoldStateForTest(int pttRegion, int holdDispatchedRegion)
    {
        _pttHoldRegion = pttRegion;
        _holdDispatchedRegion = holdDispatchedRegion;
    }

    private void ClearActiveHoldState()
    {
        if (_pttHoldRegion > 0)
        {
            _pttHoldRegion = 0;
            EbruAudioEngine.PlayDictation(false);
            if (Program.Mode == CalismaModu.Etkin)
                OsSystemProvider.TrySendShortcut("dikte");
            Program.SetStatus("Push-to-talk dictation stopped.");
        }
        _holdDispatchedRegion = 0;
    }
    internal Func<long> InputClock { get; set; } = () => Environment.TickCount64;
    public bool HasPendingGesture => _gesture.HasPending;
    private ContextMenuStrip _trayMenu = null!;
    private bool _edgeStarted, _edgeMacroTriggered;
    private string _edgeMode = "";
    private DynamicBarActionKind _dynamicBarKind = DynamicBarActionKind.NavigateBackForward;
    private int _mediaSeekGear;
    private SwipeDirection? _mediaSeekLastDir;
    private long _mediaSeekLastLiftMs;
    private bool _mediaSeekGearLockedForStroke;
    private TouchpadEdge _activeEdge = TouchpadEdge.Left;
    private bool _sliderReady;
    private double _sliderDelta, _sliderValue, _macroDistance;
    private double _diagnosticDelta;
    private readonly SliderRailSession _appSliderRail = new();
    internal SliderRailSession AppSliderRail => _appSliderRail;
    private bool _appSliderActive;
    private sealed record AudioEdgeRequest(long SessionId, bool SysMic, int Flow, string Proc, int Pct);
    private readonly object _audioEdgeSync = new();
    private bool _audioEdgeActive;
    private bool _audioEdgeIsSystemMic;
    private int _audioEdgeDataFlow;
    private string _audioEdgeTargetProc = "";
    private double _audioEdgePercent = 50;
    private int _lastSentAudioEdgeInt = -1;
    private long _audioEdgeSessionId;
    private long _lastSentAudioEdgeSessionId;
    private long _lastAudioEdgeWriteTick;
    private bool _audioEdgeWorkerRunning;
    private AudioEdgeRequest? _pendingAudioEdgeRequest;
    internal Func<bool, int, string, int, bool>? AudioEdgeWriterForTest { get; set; }
    internal int LastSentAudioEdgeIntForTest
    {
        get { lock (_audioEdgeSync) return _lastSentAudioEdgeInt; }
    }
    internal void FlushAudioEdgeWriteForTest(int targetPct, bool force = false, bool sysMic = false, int dataFlow = 0, string proc = "Demo")
    {
        lock (_audioEdgeSync)
        {
            if (_audioEdgeIsSystemMic != sysMic
                || _audioEdgeDataFlow != dataFlow
                || !string.Equals(_audioEdgeTargetProc, proc, StringComparison.OrdinalIgnoreCase))
            {
                _audioEdgeIsSystemMic = sysMic;
                _audioEdgeDataFlow = dataFlow;
                _audioEdgeTargetProc = proc;
                _audioEdgeSessionId++;
                _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
                _lastSentAudioEdgeInt = -1;
                _lastAudioEdgeWriteTick = 0;
            }
        }
        FlushAudioEdgeWrite(targetPct, force);
    }
    internal void ResetAudioEdgeStateForTest()
    {
        lock (_audioEdgeSync)
        {
            _audioEdgeSessionId++;
            _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
            _lastSentAudioEdgeInt = -1;
            _lastAudioEdgeWriteTick = 0;
            _pendingAudioEdgeRequest = null;
            _audioEdgeIsSystemMic = false;
            _audioEdgeDataFlow = 0;
            _audioEdgeTargetProc = "";
        }
    }
    private long _lastEdgeRequest;
    private TouchpadEdge? _pendingEdgeTap;
    private int _pendingEdgeTapCount;
    private long _pendingEdgeTapDeadline;
    private const int HybridEdgeDoubleTapMs = 180;
    private int _sliderGeneration;
    private int _lastSentSliderInt = -1;
    private int _consecutiveSliderFailures;
    private GestureTrainingSession? _trainingSession;
    private GestureRecognizerV2 _recognizerV2 = GestureRecognizerV2.Empty;
    public bool IlkCizimOnayiBekleniyor => _trainingSession?.Stage == GestureTrainingStage.FirstConfirmation;
    public int EgitimOrnekSayisi => _trainingSession?.AcceptedCount ?? 0;
    // Three samples are complete but a similar gesture exists; nothing is saved until the user decides.
    private List<List<PointF2D>>? _conflictPendingSamples;
    private string? _conflictName;
    private float _conflictScore;
    private string _lastTrainingMessage = "";
    internal static event Action<TrainingStateSnapshot>? TrainingStateChanged;
    public bool CakismaOnayiBekleniyor => _conflictPendingSamples != null;
    // While either decision is open, the pad neither draws nor captures the cursor.
    public bool EgitimKarariBekleniyor => IlkCizimOnayiBekleniyor || CakismaOnayiBekleniyor;

    private void InitializeInputAndTray()
    {
        _contacts.IsRegionDisabled = region => !EgitimModundaMi && !_gesture.HasPending
            && DisabledRegionPolicy.IsDisabled(AyarlarYoneticisi.AktifAyarlar.kapali_bolgeler, region);
        _contacts.IsLongHoldAllowed = region => !EgitimModundaMi && !HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar) && WindowsMacroRuntime.IsPushToTalkHoldBinding(region);
        _contacts.IsCornerPullWanted = _ => false;
        _contacts.Changed += ContactChanged;
        _contacts.HoldArmed += point => {
            bool isHybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            if (isHybrid)
            {
                if (EgitimModundaMi) return;
                var hLayout = HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni);
                var hz = HybridFrameEngine.ClassifyPoint(point, hLayout);
                if (ClipboardLayer.IsActiveMode)
                {
                    if (ClipboardLayer.TryGetHybridSlot(hz, out int clipSlot))
                    {
                        _holdDispatchedRegion = clipSlot;
                        TapManager.ResetTapQueue();
                        _gesture.Cancel("hold-dispatched");
                        _ebru.OnHoldActionSplash(valid: true, radiusScale: 1.5f, bottomLeft: false);
                        EbruAudioEngine.PlayValid();
                        Program.RequestMacro(TriggerRef.Hold(clipSlot));
                    }
                    return;
                }
                if (hz == HybridZoneId.Center || HybridSurfacePolicy.ResolveZoneMode(AyarlarYoneticisi.AktifAyarlar, hz) != HybridZoneMode.Aktif)
                    return;
                TouchpadEdge? holdEdge = hz switch
                {
                    HybridZoneId.LeftRail => TouchpadEdge.Left,
                    HybridZoneId.RightRail => TouchpadEdge.Right,
                    HybridZoneId.TopCenter => TouchpadEdge.Top,
                    HybridZoneId.BottomCenter => TouchpadEdge.Bottom,
                    _ => null
                };
                if (!holdEdge.HasValue)
                    return;
                var edgeHold = TriggerRef.EdgeHold(holdEdge.Value);
                bool hasEdgeHoldBinding = WindowsMacroRuntime.HasEnabledBinding(edgeHold);
                if (Program.Mode == CalismaModu.Duraklatildi)
                {
                    if (WindowsMacroRuntime.IsWakeTrigger(edgeHold))
                    {
                        _holdDispatchedRegion = -1;
                        TapManager.ResetTapQueue();
                        _gesture.Cancel("hold-dispatched");
                        Program.RequestMacro(edgeHold);
                    }
                    return;
                }
                if (Program.Mode == CalismaModu.Tani)
                {
                    _holdDispatchedRegion = -1;
                    TapManager.ResetTapQueue();
                    _gesture.Cancel("hold-dispatched");
                    _ebru.OnHoldActionSplash(valid: hasEdgeHoldBinding, radiusScale: 1.5f, bottomLeft: false);
                    EbruAudioEngine.PlayValid();
                    Program.SetStatus($"Diagnostic: {hz} hold detected.");
                    return;
                }
                if (hasEdgeHoldBinding)
                {
                    _holdDispatchedRegion = -1;
                    TapManager.ResetTapQueue();
                    _gesture.Cancel("hold-dispatched");
                    if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(edgeHold))
                    {
                        _ebru.OnHoldActionSplash(valid: true, radiusScale: 1.5f, bottomLeft: false);
                        EbruAudioEngine.PlayValid();
                    }
                    Program.RequestMacro(edgeHold);
                    Program.SetStatus($"{hz} hold triggered.");
                }
                return;
            }
            int r = Dollar1.GetTouchpadRegion(point, TouchContactEngine.Width, TouchContactEngine.Height);
            if (r > 0 && !EgitimModundaMi && Program.Mode == CalismaModu.Etkin && WindowsMacroRuntime.IsPushToTalkHoldBinding(r))
            {
                _pttHoldRegion = r;
                _ebru.OnQuickActionSplash(true);
                EbruAudioEngine.PlayDictation(true);
                Program.RequestMacro(TriggerRef.Hold(r));
                Program.SetStatus($"Zone {r} push-to-talk dictation active; release to stop.");
                return;
            }
            if (r > 0 && !EgitimModundaMi && ClipboardLayer.IsActiveMode && r <= ClipboardSlotService.SlotCount)
            {
                _holdDispatchedRegion = r;
                TapManager.ResetTapQueue();
                _gesture.Cancel("hold-dispatched");
                _ebru.OnHoldActionSplash(valid: true, radiusScale: 1.5f, bottomLeft: false);
                EbruAudioEngine.PlayValid();
                Program.RequestMacro(TriggerRef.Hold(r));
                return;
            }
            if (r > 0 && !EgitimModundaMi && HoldWanted(r))
            {
                _holdDispatchedRegion = r;
                TapManager.ResetTapQueue();
                _gesture.Cancel("hold-dispatched");
                if (Program.Mode == CalismaModu.Duraklatildi)
                {
                    if (WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Hold(r)))
                        Program.RequestMacro(TriggerRef.Hold(r));
                    return;
                }
                bool isCornerFeedbackHold = WindowsMacroRuntime.IsCornerFeedbackTrigger(TriggerRef.Hold(r));
                if (!isCornerFeedbackHold)
                {
                    _ebru.OnHoldActionSplash(valid: true, radiusScale: 1.5f, bottomLeft: false);
                    EbruAudioEngine.PlayValid();
                }
                Program.RequestMacro(TriggerRef.Hold(r));
                Program.SetStatus($"Zone {r} hold triggered.");
            }
        };
        _gesture.CompletionDelayProvider = () => GestureCooldownPolicy.ResolveMs(AyarlarYoneticisi.AktifAyarlar.jest_bekleme_ms);
        _gesture.Completed += GestureCompleted;
        _gesture.Cancelled += reason => {
            _contacts.Cancel(reason);
            _ebruStrokeActive = false;
            if (reason != "flick" && _ebru.Gesture.IsActive && !_ebru.Gesture.IsClimaxActive)
                _ebru.OnGestureClimax(false);
            ClearDrawing();
        };
        _liftTimer.Start();
        _trayIcon.DoubleClick += (_, _) => Program.ShowSettings();
        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("Open Settings", null, (_, _) => Program.ShowSettings());
        _trayMenu.Items.Add("Live Log", null, (_, _) => MacroTraceLiveForm.ShowSingle());
        _trayMenu.Items.Add(MacroTimerMenu.Create(DesktopMacroLocalHost.SharedTimers));
        foreach (CalismaModu mode in Enum.GetValues<CalismaModu>())
        {
            var item = new ToolStripMenuItem(Program.ModeLabel(mode)) { Tag = mode };
            item.Click += (_, _) => Program.SetMode(mode);
            _trayMenu.Items.Add(item);
        }
        _trayMenu.Items.Add(new ToolStripSeparator());
        var surfaceMenu = new ToolStripMenuItem("Surface Layout");
        var fullSurfaceItem = new ToolStripMenuItem("Full Surface (3×2)") { Tag = "surface:" + HybridSurfacePolicy.SurfaceFull };
        fullSurfaceItem.Click += (_, _) => Program.SetSurfaceMode(HybridSurfacePolicy.SurfaceFull);
        var hybridSurfaceItem = new ToolStripMenuItem("Hybrid Frame") { Tag = "surface:" + HybridSurfacePolicy.SurfaceHybrid };
        hybridSurfaceItem.Click += (_, _) => Program.SetSurfaceMode(HybridSurfacePolicy.SurfaceHybrid);
        surfaceMenu.DropDownItems.Add(fullSurfaceItem);
        surfaceMenu.DropDownItems.Add(hybridSurfaceItem);
        _trayMenu.Items.Add(surfaceMenu);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Exit", null, (_, _) => Program.ExitApplication());
        _trayIcon.ContextMenuStrip = _trayMenu;
        UpdateTray();
    }

    internal void ShowDiagnosticModeNotice() => _trayIcon.ShowBalloonTip(3500, "Touchpad", DiagnosticModeNotice.Message, ToolTipIcon.Info);

    internal void ShowModeBadge(CalismaModu mode)
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(() => _ebru.ShowModeBadge(mode)); } catch (InvalidOperationException) { }
            return;
        }
        _ebru.ShowModeBadge(mode);
    }

    internal void ShowCornerPill(string text)
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(() => _ebru.ShowCornerPill(text)); } catch (InvalidOperationException) { }
            return;
        }
        _ebru.ShowCornerPill(text);
    }

    private bool _notifiedMinimizedToTray;

    internal void NotifyMinimizedToTrayOnce()
    {
        if (_notifiedMinimizedToTray || IsDisposed) return;
        _notifiedMinimizedToTray = true;
        void Show()
        {
            try { _trayIcon.ShowBalloonTip(3000, "CustomTouchpad", "Still running in the system tray. Double-click the tray icon to reopen.", ToolTipIcon.Info); }
            catch { }
        }
        if (IsHandleCreated && InvokeRequired) { try { BeginInvoke((Action)Show); } catch { } }
        else Show();
    }

    internal void ShowMacroErrorNotice(string title, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        void Show()
        {
            try { _ebru.ShowMacroFailBadge(); } catch { }
            try { _trayIcon.ShowBalloonTip(4000, string.IsNullOrWhiteSpace(title) ? "Macro" : title, message, ToolTipIcon.Warning); }
            catch { }
        }
        if (IsHandleCreated && InvokeRequired) { try { BeginInvoke((Action)Show); } catch { } }
        else Show();
    }

    public void UpdateTray()
    {
        string currentSurface = HybridSurfacePolicy.ResolveSurfaceMode(AyarlarYoneticisi.AktifAyarlar.yuzey_modu);
        foreach (ToolStripItem item in _trayMenu.Items)
        {
            if (item is ToolStripMenuItem menu && menu.Tag is CalismaModu mode) menu.Checked = mode == Program.Mode;
            else if (item is ToolStripMenuItem parent && parent.DropDownItems.Count > 0)
            {
                foreach (ToolStripItem sub in parent.DropDownItems)
                    if (sub is ToolStripMenuItem subItem && subItem.Tag is string tag && tag.StartsWith("surface:", StringComparison.Ordinal))
                        subItem.Checked = string.Equals(tag.Substring(8), currentSurface, StringComparison.Ordinal);
            }
        }
        var modeIcon = AppIcons.ForMode(Program.Mode);
        if (!ReferenceEquals(_trayIcon.Icon, modeIcon))
            _trayIcon.Icon = modeIcon;
        string surfaceSuffix = currentSurface == HybridSurfacePolicy.SurfaceHybrid ? " • Hybrid" : "";
        _trayIcon.Text = (Program.TestHookEnabled ? "TEST HOOK OPEN — " : "CustomTouchpad — ") + Program.ModeLabel(Program.Mode) + surfaceSuffix;
    }

    public void EgitimModunuBaslat(string jestAdi, bool yonDuyarli = false)
    {
        ClipboardLayer.Close("training started");
        if (Program.Mode == CalismaModu.Duraklatildi) Program.SetMode(CalismaModu.Tani);
        CancelContact("training-started");
        EgitimModundaMi = true;
        EgitilenJestAdi = jestAdi;
        _conflictPendingSamples = null;
        _conflictName = null;
        _conflictScore = 0;
        _trainingSession = new GestureTrainingSession(orientationSensitive: yonDuyarli);
        ClearDrawing();
        Program.KontrolMerkezi?.EgitimOrnegiGoster(null, false);
        _contacts.TrainingMode = true;
        TrainingStatus($"Draw shape 1. Keep pauses between strokes under {_gesture.CurrentCompletionDelayMs} ms; pause to finish." + (yonDuyarli ? " Direction-sensitive: draw in the same direction each time." : ""), false);
    }

    public void EgitimiIptalEt(string message = "Training canceled.")
    {
        EgitimModundaMi = false;
        _trainingSession = null;
        _conflictPendingSamples = null;
        _conflictName = null;
        _conflictScore = 0;
        Program.KontrolMerkezi?.CakismaOnayiGoster(false);
        _contacts.TrainingMode = false;
        CancelContact("training-finished");
        TrainingStatus(message, true);
    }

    public void IlkCizimiOnayla()
    {
        if (!EgitimModundaMi || _trainingSession?.ConfirmFirst() != true) return;
        Program.KontrolMerkezi?.EgitimOrnegiGoster(_trainingSession.FirstDrawing, false);
        ClearDrawing();
        TrainingStatus($"First drawing accepted. Draw it a second time; similarity threshold {_trainingSession.SimilarityThreshold:F2}.", false);
    }

    public void IlkCizimiTekrarCiz()
    {
        if (!EgitimModundaMi || _trainingSession?.RetryFirst() != true) return;
        Program.KontrolMerkezi?.EgitimOrnegiGoster(null, false);
        ClearDrawing();
        TrainingStatus("Redraw the first shape; lift your finger when finished.", false);
    }

    public void CakismayaRagmenKaydet()
    {
        if (!EgitimModundaMi || _trainingSession == null || _conflictPendingSamples == null) return;
        var samples = _conflictPendingSamples;
        _conflictPendingSamples = null;
        _conflictName = null;
        _conflictScore = 0;
        Program.KontrolMerkezi?.CakismaOnayiGoster(false);
        SaveTrainedGesture(samples, "");
    }

    public void CakismaliKaydiReddet()
    {
        if (!EgitimModundaMi || _conflictPendingSamples == null) return;
        EgitimiIptalEt("Gesture was not saved. You can retrain with a different shape or enable direction sensitivity.");
    }

    private void SaveTrainedGesture(List<List<PointF2D>> samples, string note)
    {
        bool oriented = _trainingSession!.OrientationSensitive;
        bool saved = SablonUretici.UcCizimiBirlestirVeKaydet(EgitilenJestAdi, samples, oriented);
        if (saved) SablonlariYenidenYukle();
        EgitimiIptalEt(saved ? "Template saved." + note : "Could not save training: " + SablonUretici.SonHata);
    }

    internal TrainingStateSnapshot GetTrainingSnapshot(string? messageOverride = null, bool finished = false)
    {
        if (messageOverride != null) _lastTrainingMessage = messageOverride;
        return new TrainingStateSnapshot(
            Active: EgitimModundaMi,
            GestureName: EgitimModundaMi ? EgitilenJestAdi : "",
            OrientationSensitive: _trainingSession?.OrientationSensitive ?? false,
            Stage: _trainingSession?.Stage.ToString() ?? "Idle",
            AcceptedCount: _trainingSession?.AcceptedCount ?? 0,
            Message: _lastTrainingMessage,
            Finished: finished,
            AwaitingFirstConfirm: IlkCizimOnayiBekleniyor,
            AwaitingConflictConfirm: CakismaOnayiBekleniyor,
            ConflictGestureName: _conflictName,
            ConflictScore: _conflictScore,
            FirstDrawing: _trainingSession?.FirstDrawing);
    }

    private void TrainingStatus(string message, bool finished)
    {
        _lastTrainingMessage = message;
        Program.RefreshClickGuard();
        Program.KontrolMerkezi?.EgitimDurumu(message, finished);
        Program.SetStatus(message);
        TrainingStateChanged?.Invoke(GetTrainingSnapshot(message, finished));
    }

    public void CancelContact(string reason)
    {
        Program.ReleaseCursor();
        _gesture.Cancel(reason);
        _contacts.Cancel(reason);
        ClearActiveHoldState();
        TapManager.ResetTapQueue();
        _pendingEdgeTap = null;
        _pendingEdgeTapCount = 0;
        _pendingEdgeTapDeadline = 0;
        if (_ebruStrokeActive || (_ebru.Gesture.HasContent && !_ebru.Gesture.IsClimaxActive))
        {
            _ebruStrokeActive = false;
            _ebru.OnGestureClimax(false);
        }
        _sliderGeneration++;
        _sliderReady = false;
        _appSliderRail.ForceRelease();
        _audioEdgeActive = false;
        lock (_audioEdgeSync)
        {
            _audioEdgeSessionId++;
            _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
            _lastSentAudioEdgeInt = -1;
            _pendingAudioEdgeRequest = null;
        }
        _isFingerDown = false;
        ClearDrawing();
    }

    public void ForgetDevice()
    {
        CancelContact("device-removed");
        _contacts.Reset();
    }

    public void ProcessExternalTouch(int rawX, int rawY, bool isTouching)
    {
        _gesture.Tick(InputClock());
        _contacts.Enabled = (Program.Mode != CalismaModu.Duraklatildi || WindowsMacroRuntime.HasWakeBinding()) && !EgitimKarariBekleniyor;
        _contacts.HybridEdgeMode = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
        _contacts.HybridLayout = _contacts.HybridEdgeMode
            ? HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni)
            : null;
        // Further paths belong to the drawing, never to taps or edge commands.
        _contacts.TrainingMode = EgitimModundaMi || _gesture.HasPending;
        _contacts.DrawingThreshold = EgitimModundaMi || _gesture.HasPending ? 35 : 120;
        _contacts.HoldMs = ClipboardLayer.IsActiveMode
            ? 700
            : TouchTunablesPolicy.ResolveHoldMs(AyarlarYoneticisi.AktifAyarlar.basili_tutma_ms);
        if (isTouching) LastTouchTime = DateTime.UtcNow;
        _contacts.Process(new PointF2D(rawX, rawY), isTouching, InputClock());
        _isFingerDown = _contacts.HasContact;
        Program.UpdateCursorContact(_contacts.HasContact);
    }

    private void LiftTimer_Tick(object? sender, EventArgs e)
        => TickInput();

    internal void TickInput()
    {
        long now = InputClock();
        _contacts.Tick(now);
        _gesture.Tick(now);
        TapManager.Tick(now, _contacts.HasContact);
        if (_pendingEdgeTap.HasValue && now >= _pendingEdgeTapDeadline)
        {
            var pendingEdge = _pendingEdgeTap.Value;
            int pendingCount = Math.Max(1, _pendingEdgeTapCount);
            _pendingEdgeTap = null;
            _pendingEdgeTapCount = 0;
            _pendingEdgeTapDeadline = 0;
            if (!EgitimModundaMi)
            {
                for (int c = pendingCount; c >= 1; c--)
                {
                    var trig = TriggerRef.EdgeTap(pendingEdge, c);
                    bool matched = Program.Mode != CalismaModu.Duraklatildi
                        ? WindowsMacroRuntime.HasEnabledBinding(trig)
                        : WindowsMacroRuntime.IsWakeTrigger(trig);
                    if (matched)
                    {
                        if (Program.Mode != CalismaModu.Duraklatildi && !WindowsMacroRuntime.IsCornerFeedbackTrigger(trig))
                        {
                            _ebru.OnQuickActionSplash(true);
                            EbruAudioEngine.PlayTap(c);
                        }
                        Program.RequestMacro(trig);
                        break;
                    }
                }
            }
        }
        _isFingerDown = _contacts.HasContact;
        Program.TickMultiFinger(Environment.TickCount64);
    }

    private static bool RegionHasAnyFlickBinding(int region)
    {
        return region > 0
            && (WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Flick(region, SwipeDirection.Left))
                || WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Flick(region, SwipeDirection.Right))
                || WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Flick(region, SwipeDirection.Up))
                || WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Flick(region, SwipeDirection.Down)));
    }

    private void ContactChanged(TouchContactEvent change)
    {
        _isFingerDown = _contacts.HasContact;
        // Release before recognition, saving a sample or presenting its confirmation controls.
        if (change.Phase is TouchContactPhase.Completed or TouchContactPhase.Cancelled) Program.UpdateCursorContact(false);
        else if (change.Phase == TouchContactPhase.Started)
        {
            Program.UpdateCursorContact(true);
            if (!_contacts.HasContact) return;
        }
        if (change.Phase == TouchContactPhase.Started)
        {
            if (_pttHoldRegion > 0 || _holdDispatchedRegion != 0)
                ClearActiveHoldState();
            if (!_gesture.HasPending) ClearDrawing();
            _pendingTrace.Clear();
            _ebruStrokeActive = false;
            _contactStartTick = InputClock();
            _deferDrawingForFlick = !HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar)
                && !EgitimModundaMi
                && _gesture.StrokeCount == 0
                && RegionHasAnyFlickBinding(Dollar1.GetTouchpadRegion(change.Point, TouchContactEngine.Width, TouchContactEngine.Height));
            _traceStroke = _gesture.StrokeCount;
            _gesture.BeginContact(_contactStartTick);
            _pendingTrace.Add(change.Point);
            _edgeStarted = false;
            _edgeMacroTriggered = false;
            _lastSentSliderInt = -1;
            _consecutiveSliderFailures = 0;
            _sliderGeneration++;
            _sliderDelta = _macroDistance = _diagnosticDelta = 0;
            _sliderReady = false;
            ModulatorDenetleyici.CancelPending();
            return;
        }
        if (change.Phase == TouchContactPhase.Cancelled)
        {
            _appSliderRail.ForceRelease();
            _audioEdgeActive = false;
            lock (_audioEdgeSync)
            {
                _audioEdgeSessionId++;
                _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
                _lastSentAudioEdgeInt = -1;
                _pendingAudioEdgeRequest = null;
            }
            if (_pttHoldRegion > 0)
            {
                _pttHoldRegion = 0;
                EbruAudioEngine.PlayDictation(false);
                if (Program.Mode == CalismaModu.Etkin)
                    OsSystemProvider.TrySendShortcut("dikte");
                Program.SetStatus("Push-to-talk dictation stopped.");
            }
            if (_holdDispatchedRegion != 0)
            {
                _holdDispatchedRegion = 0;
                ClearDrawing();
                return;
            }
            if (change.Reason == "hold-too-long" && !EgitimModundaMi)
            {
                int held = Dollar1.GetTouchpadRegion(change.Point, TouchContactEngine.Width, TouchContactEngine.Height);
                if (held > 0 && HoldWanted(held)) Program.SetStatus($"Zone {held} held too long (over 2.5 s); treated as a resting finger and ignored.");
            }
            _pendingTrace.Clear();
            _deferDrawingForFlick = false;
            _gesture.Cancel(change.Reason);
            TapManager.ResetTapQueue();
            if (_ebruStrokeActive || (_ebru.Gesture.HasContent && !_ebru.Gesture.IsClimaxActive))
            {
                _ebruStrokeActive = false;
                _ebru.OnGestureClimax(false);
            }
            ClearDrawing();
            _edgeStarted = false;
            _edgeMacroTriggered = false;
            _lastSentSliderInt = -1;
            _consecutiveSliderFailures = 0;
            _sliderGeneration++;
            ModulatorDenetleyici.CancelPending();
            if (EgitimModundaMi && !EgitimKarariBekleniyor && change.Reason is not "mode-changed" and not "training-finished")
                TrainingStatus("Drawing not accepted: " + change.Reason + ". Try again.", false);
            return;
        }
        if (change.Phase == TouchContactPhase.Moved)
        {
            if (change.Kind != TouchContactKind.Pending && (_pttHoldRegion > 0 || _holdDispatchedRegion != 0))
                ClearActiveHoldState();
            if (change.Kind == TouchContactKind.Pending)
            {
                _pendingTrace.Add(change.Point);
            }
            else if (change.Kind == TouchContactKind.Drawing)
            {
                if (Program.Mode == CalismaModu.Duraklatildi) return;
                TapManager.ResetTapQueue();
                if (_deferDrawingForFlick)
                {
                    if (TouchpadExtras.CanStillBeFlick(_pendingTrace, change.Point, InputClock() - _contactStartTick))
                    {
                        _pendingTrace.Add(change.Point);
                        return;
                    }
                    _deferDrawingForFlick = false;
                }
                if (!_ebruStrokeActive)
                {
                    _ebruStrokeActive = true;
                    _ebru.OnGestureStrokeStart(_pendingTrace, change.Point, isContinuation: _gesture.StrokeCount > 0);
                }
                else
                {
                    _ebru.OnGestureMove(change.Point);
                }
                if (_pendingTrace.Count > 0)
                {
                    foreach (var pendingPoint in _pendingTrace)
                        _trace.Add(new PointF2D(pendingPoint.X, pendingPoint.Y, _traceStroke));
                    _pendingTrace.Clear();
                }
                AddTracePoint(change.Point);
            }
            else if (change.Kind is TouchContactKind.LeftEdge or TouchContactKind.BottomEdge or TouchContactKind.RightEdge or TouchContactKind.TopEdge)
            {
                if (Program.Mode == CalismaModu.Duraklatildi) return;
                _pendingTrace.Clear();
                _deferDrawingForFlick = false;
                TapManager.ResetTapQueue();
                ClearDrawing();
                UpdateEdge(change);
            }
            else if (change.Kind == TouchContactKind.CornerPull)
            {
                _pendingTrace.Clear();
                _deferDrawingForFlick = false;
                TapManager.ResetTapQueue();
                ClearDrawing();
            }
            return;
        }
        if (change.Phase != TouchContactPhase.Completed) return;
        _deferDrawingForFlick = false;
        if (change.Kind != TouchContactKind.Hold && (_pttHoldRegion > 0 || _holdDispatchedRegion != 0))
            ClearActiveHoldState();
        if (change.Kind is TouchContactKind.LeftEdge or TouchContactKind.BottomEdge or TouchContactKind.RightEdge or TouchContactKind.TopEdge)
        {
            _gesture.Cancel("edge-completed");
            TapManager.ResetTapQueue();
            if (_edgeStarted && _edgeMode == "AppSlider")
            {
                _appSliderRail.End();
                _appSliderActive = false;
            }
            if (_edgeStarted && _audioEdgeActive)
            {
                FlushAudioEdgeWrite((int)Math.Round(_audioEdgePercent), force: true);
                _audioEdgeActive = false;
            }
            if (_edgeStarted && _edgeMode is "CustomMacro" or "DynamicBar" && !_edgeMacroTriggered && Math.Abs(_macroDistance) >= 55)
            {
                if (!ClipboardLayer.IsActiveMode)
                {
                    bool vertical = _activeEdge is TouchpadEdge.Left or TouchpadEdge.Right;
                    var dir = vertical ? (_macroDistance > 0 ? SwipeDirection.Up : SwipeDirection.Down)
                        : (_macroDistance > 0 ? SwipeDirection.Right : SwipeDirection.Left);
                    DispatchEdgeAction(dir);
                    _lastEdgeRequest = Environment.TickCount64;
                }
            }
            if (_edgeStarted && _edgeMode == "DynamicBar" && _dynamicBarKind == DynamicBarActionKind.MediaSeek && _mediaSeekGearLockedForStroke)
            {
                _mediaSeekLastLiftMs = Environment.TickCount64;
            }
            else
            {
                _mediaSeekGear = 0;
                _mediaSeekLastDir = null;
                _mediaSeekLastLiftMs = 0;
            }
            _edgeStarted = false;
            ClearDrawing();
            return;
        }
        if (change.Kind == TouchContactKind.CornerPull)
        {
            _gesture.Cancel("corner-pull");
            TapManager.ResetTapQueue();
            bool hybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            int corner = change.Points.Count > 0
                ? (hybrid ? HybridFrameEngine.CornerNumberOf(change.Points[0]) : TouchpadExtras.CornerOf(change.Points[0]))
                : 0;
            if (corner > 0 && !EgitimModundaMi)
            {
                if (Program.Mode == CalismaModu.Duraklatildi)
                {
                    if (WindowsMacroRuntime.IsWakeTrigger(TriggerRef.CornerPull(corner)))
                        Program.RequestMacro(TriggerRef.CornerPull(corner));
                    ClearDrawing();
                    return;
                }
                bool isLeftHand = HybridSurfacePolicy.ResolveHandedness(AyarlarYoneticisi.AktifAyarlar.hibrit_el) == HybridSurfacePolicy.HandLeft;
                int oneShotCorner = isLeftHand ? 2 : 1;
                if (hybrid
                    && corner == oneShotCorner
                    && HybridSurfacePolicy.ResolveDrawTrigger(AyarlarYoneticisi.AktifAyarlar.hibrit_cizim_tetigi) == HybridSurfacePolicy.DrawCornerPull
                    && !WindowsMacroRuntime.HasEnabledBinding(TriggerRef.CornerPull(corner)))
                {
                    Program.HybridEngine.ArmOneShotDraw(Environment.TickCount64);
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayCornerPull();
                    Program.SetStatus("One-shot drawing ready — draw your shape within 2.5 s.");
                    ClearDrawing();
                    return;
                }
                if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(TriggerRef.CornerPull(corner)))
                {
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayCornerPull();
                }
                Program.RequestMacro(TriggerRef.CornerPull(corner));
            }
            ClearDrawing();
            return;
        }
        if (change.Kind == TouchContactKind.Drawing)
        {
            if (Program.Mode == CalismaModu.Duraklatildi)
            {
                _pendingTrace.Clear();
                _gesture.Cancel("paused");
                ClearDrawing();
                return;
            }
            bool hadEbruStroke = _ebruStrokeActive;
            if (_ebruStrokeActive)
            {
                _ebruStrokeActive = false;
                _ebru.OnGestureStrokeEnd();
            }
            bool isHybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            if (!isHybrid && !EgitimModundaMi && _gesture.StrokeCount == 0 && TouchpadExtras.TryFlick(change.Points, change.DurationMilliseconds, out var dir))
            {
                int r = Dollar1.GetTouchpadRegion(change.Points[0], TouchContactEngine.Width, TouchContactEngine.Height);
                var flick = TriggerRef.Flick(r, dir);
                if (r > 0 && WindowsMacroRuntime.HasEnabledBinding(flick))
                {
                    _gesture.Cancel("flick");
                    TapManager.ResetTapQueue();
                    ClearDrawing();
                    _ebru.ClearGesture();
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayFlick();
                    Program.RequestMacro(flick);
                    return;
                }
            }
            if (!hadEbruStroke && !EgitimModundaMi && _gesture.StrokeCount == 0 && change.Points.Count >= 2)
            {
                float minX = change.Points[0].X, maxX = minX;
                float minY = change.Points[0].Y, maxY = minY;
                for (int i = 1; i < change.Points.Count; i++)
                {
                    var pt = change.Points[i];
                    if (pt.X < minX) minX = pt.X; else if (pt.X > maxX) maxX = pt.X;
                    if (pt.Y < minY) minY = pt.Y; else if (pt.Y > maxY) maxY = pt.Y;
                }
                float dxPct = (maxX - minX) / TouchContactEngine.Width * 100f;
                float dyPct = (maxY - minY) / TouchContactEngine.Height * 100f;
                if (Math.Max(dxPct, dyPct) < 7f)
                {
                    _pendingTrace.Clear();
                    _gesture.Cancel("flick-unmatched-short");
                    ClearDrawing();
                    return;
                }
            }
            if (_gesture.EndStroke(change.Points, InputClock()))
            {
                string message = $"{_gesture.StrokeCount} stroke(s) captured. Touch within {_gesture.CurrentCompletionDelayMs} ms to continue; pause to finish.";
                if (EgitimModundaMi) TrainingStatus(message, false); else Program.SetStatus(message);
            }
            return;
        }
        _gesture.Cancel("non-drawing-contact");
        if (change.Kind == TouchContactKind.Hold)
        {
            TapManager.ResetTapQueue();
            if (_pttHoldRegion > 0)
            {
                _pttHoldRegion = 0;
                EbruAudioEngine.PlayDictation(false);
                if (Program.Mode == CalismaModu.Etkin)
                    OsSystemProvider.TrySendShortcut("dikte");
                Program.SetStatus("Push-to-talk dictation stopped.");
                ClearDrawing();
                return;
            }
            if (_holdDispatchedRegion != 0)
            {
                _holdDispatchedRegion = 0;
                ClearDrawing();
                return;
            }
            if (!HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar))
            {
                int r = Dollar1.GetTouchpadRegion(change.Point, TouchContactEngine.Width, TouchContactEngine.Height);
                if (r > 0 && !EgitimModundaMi && ((ClipboardLayer.IsActiveMode && r <= ClipboardSlotService.SlotCount) || HoldWanted(r)))
                {
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayTap(1);
                    Program.RequestMacro(TriggerRef.Hold(r));
                }
            }
            else if (ClipboardLayer.IsActiveMode && !EgitimModundaMi)
            {
                var hLayout = HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni);
                var hz = HybridFrameEngine.ClassifyPoint(change.Point, hLayout);
                if (ClipboardLayer.TryGetHybridSlot(hz, out int clipSlot))
                {
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayTap(1);
                    Program.RequestMacro(TriggerRef.Hold(clipSlot));
                }
            }
            ClearDrawing();
            return;
        }
        if (change.Kind == TouchContactKind.Tap)
        {
            bool isHybrid = HybridSurfacePolicy.IsHybrid(AyarlarYoneticisi.AktifAyarlar);
            var layout = isHybrid ? HybridFrameLayoutPolicy.Normalize(AyarlarYoneticisi.AktifAyarlar.hibrit_cerceve_duzeni) : null;
            var hz = layout != null ? HybridFrameEngine.ClassifyPoint(change.Point, layout) : HybridZoneId.Center;
            int corner = isHybrid ? (hz switch { HybridZoneId.K1 => 1, HybridZoneId.K2 => 2, HybridZoneId.K3 => 3, HybridZoneId.K4 => 4, _ => 0 }) : TouchpadExtras.CornerOf(change.Point);
            if (Program.Mode == CalismaModu.Duraklatildi)
            {
                if (!EgitimModundaMi && corner > 0 && WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Corner(corner)))
                    Program.RequestMacro(TriggerRef.Corner(corner));
                else if (isHybrid && !EgitimModundaMi && hz is HybridZoneId.LeftRail or HybridZoneId.RightRail or HybridZoneId.TopCenter or HybridZoneId.BottomCenter)
                {
                    TouchpadEdge wakeEdge = hz switch
                    {
                        HybridZoneId.LeftRail => TouchpadEdge.Left,
                        HybridZoneId.RightRail => TouchpadEdge.Right,
                        HybridZoneId.TopCenter => TouchpadEdge.Top,
                        _ => TouchpadEdge.Bottom
                    };
                    long nowTick = InputClock();
                    var singleWake = TriggerRef.EdgeTap(wakeEdge, 1);
                    var doubleWake = TriggerRef.EdgeTap(wakeEdge, 2);
                    var tripleWake = TriggerRef.EdgeTap(wakeEdge, 3);
                    bool hasSingleWake = WindowsMacroRuntime.IsWakeTrigger(singleWake);
                    bool hasDoubleWake = WindowsMacroRuntime.IsWakeTrigger(doubleWake);
                    bool hasTripleWake = WindowsMacroRuntime.IsWakeTrigger(tripleWake);
                    if (_pendingEdgeTap == wakeEdge && nowTick < _pendingEdgeTapDeadline)
                    {
                        int nextCount = _pendingEdgeTapCount + 1;
                        if (nextCount == 2 && hasTripleWake)
                        {
                            _pendingEdgeTapCount = 2;
                            _pendingEdgeTapDeadline = nowTick + HybridEdgeDoubleTapMs;
                        }
                        else
                        {
                            _pendingEdgeTap = null;
                            _pendingEdgeTapCount = 0;
                            _pendingEdgeTapDeadline = 0;
                            if (nextCount >= 3 && hasTripleWake)
                                Program.RequestMacro(tripleWake);
                            else if (nextCount >= 2 && hasDoubleWake)
                                Program.RequestMacro(doubleWake);
                            else if (hasSingleWake)
                                Program.RequestMacro(singleWake);
                        }
                    }
                    else if (hasDoubleWake || hasTripleWake)
                    {
                        _pendingEdgeTap = wakeEdge;
                        _pendingEdgeTapCount = 1;
                        _pendingEdgeTapDeadline = nowTick + HybridEdgeDoubleTapMs;
                    }
                    else if (hasSingleWake)
                    {
                        Program.RequestMacro(singleWake);
                    }
                }
                else if (!isHybrid && !EgitimModundaMi)
                {
                    int region = Dollar1.GetTouchpadRegion(change.Point, TouchContactEngine.Width, TouchContactEngine.Height);
                    if (WindowsMacroRuntime.HasRegionTapWakeBinding(region))
                        TapManager.RegisterTap(change.Point);
                }
                ClearDrawing();
                return;
            }
            if (!EgitimModundaMi && isHybrid && ClipboardLayer.IsActiveMode)
            {
                if (ClipboardLayer.TryGetHybridSlot(hz, out int clipSlot))
                    TapManager.RegisterSlotTap(clipSlot);
                ClearDrawing();
                return;
            }
            if (!EgitimModundaMi && corner > 0 && !TapManager.IsRecordingTap && WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Corner(corner)))
            {
                if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(TriggerRef.Corner(corner)))
                {
                    _ebru.OnQuickActionSplash(true);
                    EbruAudioEngine.PlayCornerTap();
                }
                Program.RequestMacro(TriggerRef.Corner(corner));
                ClearDrawing();
                return;
            }
            if (isHybrid && !EgitimModundaMi && !TapManager.IsRecordingTap && hz is HybridZoneId.LeftRail or HybridZoneId.RightRail or HybridZoneId.TopCenter or HybridZoneId.BottomCenter)
            {
                TouchpadEdge edge = hz switch
                {
                    HybridZoneId.LeftRail => TouchpadEdge.Left,
                    HybridZoneId.RightRail => TouchpadEdge.Right,
                    HybridZoneId.TopCenter => TouchpadEdge.Top,
                    _ => TouchpadEdge.Bottom
                };
                long nowTick = InputClock();
                var singleTrig = TriggerRef.EdgeTap(edge, 1);
                var doubleTrig = TriggerRef.EdgeTap(edge, 2);
                var tripleTrig = TriggerRef.EdgeTap(edge, 3);
                bool hasSingle = WindowsMacroRuntime.HasEnabledBinding(singleTrig);
                bool hasDouble = WindowsMacroRuntime.HasEnabledBinding(doubleTrig);
                bool hasTriple = WindowsMacroRuntime.HasEnabledBinding(tripleTrig);
                if (_pendingEdgeTap == edge && nowTick < _pendingEdgeTapDeadline)
                {
                    int nextCount = _pendingEdgeTapCount + 1;
                    if (nextCount == 2 && hasTriple)
                    {
                        _pendingEdgeTapCount = 2;
                        _pendingEdgeTapDeadline = nowTick + HybridEdgeDoubleTapMs;
                        ClearDrawing();
                        return;
                    }
                    _pendingEdgeTap = null;
                    _pendingEdgeTapCount = 0;
                    _pendingEdgeTapDeadline = 0;
                    TriggerRef? fired = nextCount >= 3 && hasTriple ? tripleTrig
                        : nextCount >= 2 && hasDouble ? doubleTrig
                        : hasSingle ? singleTrig
                        : null;
                    if (fired != null)
                    {
                        int tapNum = fired.Count;
                        if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(fired))
                        {
                            _ebru.OnQuickActionSplash(true);
                            EbruAudioEngine.PlayTap(tapNum);
                        }
                        Program.RequestMacro(fired);
                    }
                    ClearDrawing();
                    return;
                }
                if (hasDouble || hasTriple)
                {
                    _pendingEdgeTap = edge;
                    _pendingEdgeTapCount = 1;
                    _pendingEdgeTapDeadline = nowTick + HybridEdgeDoubleTapMs;
                    ClearDrawing();
                    return;
                }
                if (hasSingle)
                {
                    if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(singleTrig))
                    {
                        _ebru.OnQuickActionSplash(true);
                        EbruAudioEngine.PlayTap(1);
                    }
                    Program.RequestMacro(singleTrig);
                    ClearDrawing();
                    return;
                }
            }
            if (isHybrid && !EgitimModundaMi && hz != HybridZoneId.Center
                && HybridSurfacePolicy.ResolveZoneMode(AyarlarYoneticisi.AktifAyarlar, hz) == HybridZoneMode.Aktif)
            {
                _ebru.OnQuickActionSplash(false);
                EbruAudioEngine.PlayTap(1);
                if (Program.Mode == CalismaModu.Tani)
                    Program.SetStatus($"Diagnostic: {hz} tap detected; no binding.");
                ClearDrawing();
                return;
            }
            if (!isHybrid)
                TapManager.RegisterTap(change.Point);
        }
        ClearDrawing();
    }

    // A resting finger is not a command: holds are reported only when bound (or in diagnosis, to show detection).
    private static bool HoldWanted(int region) => Program.Mode == CalismaModu.Duraklatildi
        ? WindowsMacroRuntime.IsWakeTrigger(TriggerRef.Hold(region))
        : Program.Mode == CalismaModu.Tani || WindowsMacroRuntime.HasEnabledBinding(TriggerRef.Hold(region)) || ClipboardLayer.IsOpen;

    private void GestureCompleted(IReadOnlyList<PointF2D> points)
    {
        if (EgitimModundaMi)
        {
            if (_trainingSession == null) return;
            var feedback = _trainingSession.Submit(points);
            _ebru.OnGestureClimax(feedback.Accepted);
            if (feedback.Accepted) EbruAudioEngine.PlayValid(); else EbruAudioEngine.PlayInvalid();
            Program.KontrolMerkezi?.EgitimOrnegiGoster(_trainingSession.FirstDrawing, IlkCizimOnayiBekleniyor);
            TrainingStatus(feedback.Message, false);
            if (IlkCizimOnayiBekleniyor) { ClearDrawing(); return; }
            if (_trainingSession.Stage == GestureTrainingStage.Completed)
            {
                bool oriented = _trainingSession.OrientationSensitive;
                var samples = _trainingSession.CopyCompletedSamples();
                var newTemplates = samples.Select(sample => new GestureTemplate(EgitilenJestAdi, sample, false, oriented)).ToList();
                if (SablonUretici.EnYakinCakismayiBul(samples, newTemplates, _templates, EgitilenJestAdi, out var conflictName, out var conflictScore))
                {
                    _conflictPendingSamples = samples;
                    _conflictName = conflictName;
                    _conflictScore = conflictScore;
                    _contacts.Enabled = false;
                    Program.KontrolMerkezi?.CakismaOnayiGoster(true);
                    TrainingStatus($"Warning: this shape may conflict with '{conflictName}' (similarity {conflictScore:F2}); neither gesture may be recognized reliably. Not saved yet. "
                        + (oriented ? "You can still save it or retrain with a different shape." : "You can still save it, enable direction sensitivity, or retrain with a different shape."), false);
                }
                else SaveTrainedGesture(samples, "");
            }
        }
        else
        {
            var result = _recognizerV2.Recognize(points, GestureStrictnessPolicy.ResolvePercent(AyarlarYoneticisi.AktifAyarlar.jest_tanima_sikiligi));
            DeviceTrace.Event("recognize", new { accepted = result.Accepted, name = result.Name, score = Math.Round(result.Score, 3), second = Math.Round(result.SecondScore, 3), points = points.Count });
            _ebru.OnGestureClimax(result.Accepted);
            if (result.Accepted)
            {
                EbruAudioEngine.PlayValid();
                Program.RequestMacro(result.Name);
            }
            else
            {
                EbruAudioEngine.PlayInvalid();
                Program.SetStatus(result.Reason + $" (en iyi {result.Score:F2}, ikinci {result.SecondScore:F2}).");
            }
        }
        ClearDrawing();
    }

    internal void SyncClipboardHoldMs()
    {
        _contacts.HoldMs = ClipboardLayer.IsActiveMode
            ? 700
            : TouchTunablesPolicy.ResolveHoldMs(AyarlarYoneticisi.AktifAyarlar.basili_tutma_ms);
    }

    private void UpdateEdge(TouchContactEvent change)
    {
        if (EgitimModundaMi || ClipboardLayer.IsActiveMode) return;
        if (!_edgeStarted)
        {
            _edgeStarted = true;
            _mediaSeekGearLockedForStroke = false;
            _activeEdge = change.Kind switch
            {
                TouchContactKind.LeftEdge => TouchpadEdge.Left,
                TouchContactKind.RightEdge => TouchpadEdge.Right,
                TouchContactKind.TopEdge => TouchpadEdge.Top,
                _ => TouchpadEdge.Bottom
            };
            var settings = AyarlarYoneticisi.AktifAyarlar;
            string? resolvedEdgeMode = HybridSurfacePolicy.ResolveEffectiveEdgeMode(settings, _activeEdge);
            if (resolvedEdgeMode == null)
            {
                _edgeStarted = false;
                return;
            }
            _edgeMode = resolvedEdgeMode;
            if (ClipboardLayer.IsOpen && _activeEdge == TouchpadEdge.Bottom) _edgeMode = "CustomMacro";
            if (_edgeMode == "DynamicBar")
            {
                var dynPlan = DynamicBarResolver.ResolveForeground();
                _dynamicBarKind = dynPlan.Kind;
                _hudTitle = dynPlan.HudTitle;
            }
            else
            {
                _hudTitle = _edgeMode == "Volume"
                    ? "VOLUME"
                    : _edgeMode == "Brightness"
                        ? "BRIGHTNESS"
                        : _edgeMode == "AppSlider"
                            ? "APP SLIDER"
                            : _edgeMode == "AppAudio"
                                ? "APP VOLUME"
                                : _edgeMode == "MicVolume"
                                    ? "MICROPHONE"
                                    : "CUSTOM MACRO";
            }
            _hudMode = _edgeMode is "Volume" or "AppSlider" or "AppAudio" or "MicVolume" ? 1 : _edgeMode == "Brightness" ? 2 : 3;
            if (_hudMode == 3) _hudAnimTime = 0f;
            _consecutiveSliderFailures = 0;
            if (_edgeMode == "AppSlider") BeginAppSlider(_activeEdge);
            else if (_edgeMode is "AppAudio" or "MicVolume") BeginAudioEdge(_activeEdge, _edgeMode);
            else if (_edgeMode is not "CustomMacro" and not "DynamicBar") BeginSlider();
        }
        int prevHudMode = _hudMode;
        int prevHudValue = _hudValue;
        string prevHudTitle = _hudTitle;
        float prevHudAlpha = _hudAlpha;
        float prevHudAnimTime = _hudAnimTime;
        bool vertical = _activeEdge is TouchpadEdge.Left or TouchpadEdge.Right;
        double delta = vertical ? -change.DeltaY : change.DeltaX;
        if (_edgeMode == "AppSlider")
        {
            double sens = TouchTunablesPolicy.ResolveEdgeSensitivity(AyarlarYoneticisi.AktifAyarlar.kenar_surgu_hassasiyet);
            double deltaPct = (delta * sens) * 100.0 / (vertical ? TouchContactEngine.Height : TouchContactEngine.Width);
            if (Program.Mode == CalismaModu.Tani)
            {
                _diagnosticDelta += deltaPct;
                Program.SetStatus($"Diagnostic: app slider delta {_diagnosticDelta:+0.0;-0.0;0}% — not sent.");
            }
            else if (_appSliderActive)
            {
                _appSliderRail.PushDelta(deltaPct);
                _hudValue = (int)Math.Round(_appSliderRail.CurrentPercent);
            }
        }
        else if (_edgeMode is "AppAudio" or "MicVolume")
        {
            double sens = TouchTunablesPolicy.ResolveEdgeSensitivity(AyarlarYoneticisi.AktifAyarlar.kenar_surgu_hassasiyet);
            double deltaPct = (delta * sens) * 100.0 / (vertical ? TouchContactEngine.Height : TouchContactEngine.Width);
            if (Program.Mode == CalismaModu.Tani)
            {
                _diagnosticDelta += deltaPct;
                string label = _edgeMode == "MicVolume" ? "microphone" : "app volume";
                Program.SetStatus($"Diagnostic: {label} delta {_diagnosticDelta:+0.0;-0.0;0}% — not sent.");
            }
            else if (_audioEdgeActive)
            {
                _audioEdgePercent = Math.Clamp(_audioEdgePercent + deltaPct, 0, 100);
                _hudValue = (int)Math.Round(_audioEdgePercent);
                FlushAudioEdgeWrite(_hudValue);
            }
        }
        else if (_edgeMode is "CustomMacro" or "DynamicBar")
        {
            double sens = Math.Clamp(TouchTunablesPolicy.ResolveEdgeSensitivity(AyarlarYoneticisi.AktifAyarlar.kenar_surgu_hassasiyet), 0.5, 2.0);
            var (baseThreshold, cooldownMs) = _edgeMode == "DynamicBar"
                ? ResolveDynamicBarTuning(_dynamicBarKind)
                : (105.0, 250L);
            double threshold = baseThreshold / sens;
            long now = Environment.TickCount64;
            if (StepEdgeDiscreteDistance(ref _macroDistance, delta, now, _lastEdgeRequest, cooldownMs, threshold, out int sign))
            {
                var dir = vertical ? (sign > 0 ? SwipeDirection.Up : SwipeDirection.Down)
                    : (sign > 0 ? SwipeDirection.Right : SwipeDirection.Left);
                DispatchEdgeAction(dir);
                _edgeMacroTriggered = true;
                _lastEdgeRequest = now;
            }
        }
        else
        {
            double sens = TouchTunablesPolicy.ResolveEdgeSensitivity(AyarlarYoneticisi.AktifAyarlar.kenar_surgu_hassasiyet);
            _sliderDelta += (delta * sens) * 100 / (vertical ? TouchContactEngine.Height : TouchContactEngine.Width);
            ApplySliderDelta();
        }
        bool hudChanged = _hudMode != prevHudMode
            || _hudValue != prevHudValue
            || _hudTitle != prevHudTitle
            || prevHudAlpha < 255f
            || _hudAnimTime != prevHudAnimTime;
        _hudAlpha = 255;
        EnsureRenderTimer();
        if (hudChanged) Invalidate();
    }

    internal const long MediaSeekClutchWindowMs = 800;
    internal static readonly int[] MediaSeekMultipliers = { 1, 2, 4, 6 };

    internal static (double Threshold, long CooldownMs) ResolveDynamicBarTuning(DynamicBarActionKind kind) => kind switch
    {
        DynamicBarActionKind.MediaSeek => (45.0, 75L),
        _ => (98.0, 190L)
    };

    internal static int AdvanceMediaSeekGear(
        int currentGear,
        SwipeDirection? lastLiftDir,
        long lastLiftTickMs,
        SwipeDirection currentDir,
        long nowTickMs,
        bool isNewStroke)
    {
        if (isNewStroke)
        {
            if (lastLiftDir == currentDir
                && lastLiftTickMs > 0
                && nowTickMs >= lastLiftTickMs
                && nowTickMs - lastLiftTickMs <= MediaSeekClutchWindowMs)
            {
                return Math.Min(Math.Clamp(currentGear, 0, MediaSeekMultipliers.Length - 1) + 1, MediaSeekMultipliers.Length - 1);
            }
            return 0;
        }
        if (lastLiftDir.HasValue && lastLiftDir.Value != currentDir)
            return 0;
        return Math.Clamp(currentGear, 0, MediaSeekMultipliers.Length - 1);
    }

    internal enum DynamicBarDispatchDecision { RunDynamicBar, RunBoundMacro, Suppress }

    internal static DynamicBarDispatchDecision DecideDynamicBarDispatch(BindingResolution resolution)
        => resolution.Kind switch
        {
            BindingResolutionKind.NoMatch => DynamicBarDispatchDecision.RunDynamicBar,
            BindingResolutionKind.Selected => DynamicBarDispatchDecision.RunBoundMacro,
            _ => DynamicBarDispatchDecision.Suppress
        };

    internal static bool StepEdgeDiscreteDistance(
        ref double distance,
        double delta,
        long nowTick,
        long lastTriggerTick,
        long cooldownMs,
        double threshold,
        out int directionSign)
    {
        if (lastTriggerTick > 0 && nowTick - lastTriggerTick < cooldownMs)
        {
            distance = 0;
            directionSign = 0;
            return false;
        }
        distance += delta;
        if (Math.Abs(distance) >= threshold)
        {
            directionSign = distance > 0 ? 1 : -1;
            distance = 0;
            return true;
        }
        directionSign = 0;
        return false;
    }

    private void DispatchEdgeAction(SwipeDirection dir)
    {
        EbruAudioEngine.PlayEdgeDetent();
        _hudAnimTime = 0f;
        var trigger = TriggerRef.Swipe(_activeEdge, dir);
        if (_edgeMode == "DynamicBar")
        {
            var context = ForegroundContextReader.Capture();
            var resolution = WindowsMacroRuntime.ResolveBindingForContext(trigger, context);
            var decision = DecideDynamicBarDispatch(resolution);
            if (decision == DynamicBarDispatchDecision.RunBoundMacro)
            {
                Program.RequestMacro(trigger);
                return;
            }
            if (decision == DynamicBarDispatchDecision.Suppress)
            {
                MacroTrace.Warn("gate", "dynamic-bar-suppressed", resolution.Message, new { trigger, kind = resolution.Kind.ToString() });
                Program.SetStatus("Dynamic Bar skipped: " + resolution.Message);
                return;
            }
            if (Program.MacroRequestBlockReason(Program.Mode, Program.Exiting, EgitimModundaMi, AltGrWindowPicker.IsAnyArmed) is { } blocked)
            {
                MacroTrace.Warn("gate", "dynamic-bar-blocked", blocked, new { trigger });
                Program.SetStatus("Blocked: Dynamic Bar • " + blocked);
                return;
            }
            int seekMult = 1;
            if (_dynamicBarKind == DynamicBarActionKind.MediaSeek)
            {
                long nowTick = Environment.TickCount64;
                _mediaSeekGear = AdvanceMediaSeekGear(
                    _mediaSeekGear,
                    _mediaSeekLastDir,
                    _mediaSeekLastLiftMs,
                    dir,
                    nowTick,
                    isNewStroke: !_mediaSeekGearLockedForStroke);
                _mediaSeekGearLockedForStroke = true;
                _mediaSeekLastDir = dir;
                seekMult = MediaSeekMultipliers[_mediaSeekGear];
            }
            if (Program.Mode == CalismaModu.Tani)
            {
                DynamicBarResolver.Execute(dir, true, context.ExecutablePath, out var diagPlan, seekMultiplier: seekMult);
                _dynamicBarKind = diagPlan.Kind;
                _hudTitle = diagPlan.Kind == DynamicBarActionKind.MediaSeek && seekMult > 1
                    ? $"{diagPlan.HudTitle} ×{seekMult}"
                    : diagPlan.HudTitle;
                string dirLabel = dir == SwipeDirection.Right ? diagPlan.RightLabel : diagPlan.LeftLabel;
                Program.SetStatus($"Diagnostic: {_hudTitle} ({dirLabel}) — no key sent.");
                return;
            }
            var gateError = Program.CheckDynamicBarKeyboardGate(
                Program.Mode,
                Program.Exiting,
                EgitimModundaMi,
                AltGrWindowPicker.IsAnyArmed,
                AyarlarYoneticisi.AktifAyarlar.oyun_korumasi,
                context,
                Win32SharedNative.GetForegroundWindow());
            if (gateError != null)
            {
                MacroTrace.Warn("gate", "dynamic-bar-blocked", gateError, new { trigger });
                Program.SetStatus(gateError + "; Dynamic Bar key skipped.");
                return;
            }
            DynamicBarResolver.Execute(dir, false, context.ExecutablePath, out var plan, seekMultiplier: seekMult);
            _dynamicBarKind = plan.Kind;
            _hudTitle = plan.Kind == DynamicBarActionKind.MediaSeek && seekMult > 1
                ? $"{plan.HudTitle} ×{seekMult}"
                : plan.HudTitle;
            return;
        }
        Program.RequestMacro(trigger);
    }

    private void BeginAudioEdge(TouchpadEdge edge, string mode)
    {
        _audioEdgeActive = false;
        lock (_audioEdgeSync)
        {
            _audioEdgeIsSystemMic = false;
            _audioEdgeTargetProc = "";
            _audioEdgeSessionId++;
            _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
            _lastSentAudioEdgeInt = -1;
            _pendingAudioEdgeRequest = null;
        }
        if (Program.Mode == CalismaModu.Tani)
        {
            _diagnosticDelta = 0;
            _hudTitle = mode == "MicVolume" ? "DIAGNOSTIC • MICROPHONE" : "DIAGNOSTIC • APP VOLUME";
            return;
        }

        var settings = AyarlarYoneticisi.AktifAyarlar;
        string edgeKey = edge.ToString();

        if (mode == "MicVolume")
        {
            string rawTarget = "system";
            if (settings.kenar_mikrofon_hedefleri != null
                && settings.kenar_mikrofon_hedefleri.TryGetValue(edgeKey, out var configured)
                && !string.IsNullOrWhiteSpace(configured))
                rawTarget = configured.Trim();

            if (string.Equals(rawTarget, "system", StringComparison.OrdinalIgnoreCase))
            {
                _audioEdgeIsSystemMic = true;
                _hudTitle = "MICROPHONE";
                if (MediaSystemProvider.TryReadMicEndpointVolume(out int cur))
                {
                    _audioEdgePercent = cur;
                    _hudValue = cur;
                    _audioEdgeActive = true;
                }
                else
                {
                    Program.SetStatus("Could not read system microphone level.");
                }
                return;
            }

            string proc = ResolveAudioTargetProcess(rawTarget);
            if (string.IsNullOrWhiteSpace(proc))
            {
                Program.SetStatus("Could not resolve microphone target.");
                return;
            }
            _audioEdgeDataFlow = 1;
            _audioEdgeTargetProc = proc;
            _hudTitle = $"MICROPHONE · {proc.ToUpperInvariant()}";
            if (MediaSystemProvider.TryReadAppVolume(new[] { proc }, out float curScalar, out _, dataFlow: 1))
            {
                _audioEdgePercent = Math.Round(curScalar * 100.0);
                _hudValue = (int)_audioEdgePercent;
                _audioEdgeActive = true;
            }
            else
            {
                Program.SetStatus($"No separate microphone session for {proc} (select 'System microphone' for the default mic).");
            }
            return;
        }

        string rawAudioTarget = "foreground";
        if (settings.kenar_ses_hedefleri != null
            && settings.kenar_ses_hedefleri.TryGetValue(edgeKey, out var configuredAudio)
            && !string.IsNullOrWhiteSpace(configuredAudio))
            rawAudioTarget = configuredAudio.Trim();

        string audioProc = ResolveAudioTargetProcess(rawAudioTarget);
        if (string.IsNullOrWhiteSpace(audioProc))
        {
            Program.SetStatus("Could not resolve audio target.");
            return;
        }
        _audioEdgeDataFlow = 0;
        _audioEdgeTargetProc = audioProc;
        _hudTitle = $"VOL · {audioProc.ToUpperInvariant()}";
        if (MediaSystemProvider.TryReadAppVolume(new[] { audioProc }, out float appScalar, out _, dataFlow: 0))
        {
            _audioEdgePercent = Math.Round(MediaSystemProvider.ScalarToPerceptualPercent(appScalar));
            _hudValue = (int)_audioEdgePercent;
            _audioEdgeActive = true;
        }
        else
        {
            Program.SetStatus($"No active audio session for {audioProc} (appears once audio starts playing).");
        }
    }

    private static string ResolveAudioTargetProcess(string rawTarget)
    {
        if (string.Equals(rawTarget, "foreground", StringComparison.OrdinalIgnoreCase))
        {
            string? exe = ForegroundContextReader.Capture().ExecutablePath;
            return string.IsNullOrWhiteSpace(exe) ? "" : System.IO.Path.GetFileNameWithoutExtension(exe);
        }
        string trimmed = rawTarget.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    private void FlushAudioEdgeWrite(int targetPct, bool force = false)
    {
        lock (_audioEdgeSync)
        {
            if (_lastSentAudioEdgeSessionId == _audioEdgeSessionId
                && targetPct == _lastSentAudioEdgeInt
                && _pendingAudioEdgeRequest == null)
                return;

            _pendingAudioEdgeRequest = new AudioEdgeRequest(_audioEdgeSessionId, _audioEdgeIsSystemMic, _audioEdgeDataFlow, _audioEdgeTargetProc, targetPct);
            long now = Environment.TickCount64;
            if (!force && !_audioEdgeWorkerRunning && now - _lastAudioEdgeWriteTick < 25)
                return;
            if (_audioEdgeWorkerRunning)
                return;
            _audioEdgeWorkerRunning = true;
            _lastAudioEdgeWriteTick = now;
        }
        StartAudioEdgeWorker();
    }

    private void StartAudioEdgeWorker()
    {
        var customWriter = AudioEdgeWriterForTest;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    AudioEdgeRequest? req;
                    lock (_audioEdgeSync)
                    {
                        req = _pendingAudioEdgeRequest;
                        _pendingAudioEdgeRequest = null;
                        if (req == null)
                        {
                            _audioEdgeWorkerRunning = false;
                            return;
                        }
                        if (req.SessionId != _audioEdgeSessionId)
                            continue;
                        if (req.SessionId == _lastSentAudioEdgeSessionId && req.Pct == _lastSentAudioEdgeInt)
                            continue;
                    }

                    bool ok;
                    try
                    {
                        if (customWriter != null)
                            ok = customWriter(req.SysMic, req.Flow, req.Proc, req.Pct);
                        else if (req.SysMic)
                            ok = MediaSystemProvider.TrySetMicEndpointVolume(req.Pct);
                        else
                            ok = MediaSystemProvider.ApplyAppVolumeToProcesses(new[] { req.Proc }, req.Pct, isRelativeDelta: false, System.Threading.CancellationToken.None, dataFlow: req.Flow, usePerceptualCurve: req.Flow == 0).Status == AutomationStatus.Verified;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        MacroTrace.Limited("audio-edge", "write-error", "Failed to adjust volume from edge rail.", error: ex);
                        ok = false;
                    }

                    if (ok)
                    {
                        lock (_audioEdgeSync)
                        {
                            if (req.SessionId == _audioEdgeSessionId)
                            {
                                _lastSentAudioEdgeSessionId = req.SessionId;
                                _lastSentAudioEdgeInt = req.Pct;
                            }
                        }
                    }
                }
            }
            catch
            {
                lock (_audioEdgeSync)
                    _audioEdgeWorkerRunning = false;
                throw;
            }
        });
    }

    private void BeginAppSlider(TouchpadEdge edge)
    {
        _appSliderActive = false;
        if (Program.Mode == CalismaModu.Tani)
        {
            _diagnosticDelta = 0;
            _hudTitle = "DIAGNOSTIC • APP SLIDER";
            return;
        }
        var settings = AyarlarYoneticisi.AktifAyarlar;
        var store = SliderTargetStore.DefaultStore();
        string edgeKey = edge.ToString();
        string? assignedId = null;
        if (settings.kenar_cubuklari != null && settings.kenar_cubuklari.TryGetValue(edgeKey, out var rawId))
            assignedId = rawId;

        SliderTargetSpec? spec = null;
        if (!string.IsNullOrWhiteSpace(assignedId) && !string.Equals(assignedId, "auto", StringComparison.OrdinalIgnoreCase))
        {
            spec = store.Get(assignedId);
        }
        else
        {
            var fgCtx = ForegroundContextReader.Capture();
            string? exe = fgCtx.ExecutablePath;
            spec = store.FindBestForProcess(exe);
        }

        if (spec == null)
        {
            _hudMode = 3;
            _hudAnimTime = 0f;
            _hudTitle = "SLIDER NOT SAVED";
            Program.SetStatus("No saved app slider was found for this edge.");
            return;
        }

        _appSliderRail.ProgressChanged -= OnAppSliderProgress;
        _appSliderRail.ProgressChanged += OnAppSliderProgress;
        _appSliderRail.SessionEnded -= OnAppSliderEnded;
        _appSliderRail.SessionEnded += OnAppSliderEnded;

        if (_appSliderRail.Begin(spec, sensitivity: 1.0, restoreCursor: true))
        {
            _appSliderActive = true;
            _hudMode = 1;
            _hudTitle = spec.Name.ToUpper(new System.Globalization.CultureInfo("tr-TR"));
            _hudValue = (int)Math.Round(_appSliderRail.CurrentPercent);
        }
        else
        {
            _hudMode = 3;
            _hudAnimTime = 0f;
            _hudTitle = "SLIDER NOT FOUND";
        }
    }

    private void OnAppSliderProgress(string name, int percent, bool isPointerDrag)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || _edgeMode != "AppSlider") return;
                string nextTitle = name.ToUpper(new System.Globalization.CultureInfo("tr-TR"));
                bool hudChanged = _hudTitle != nextTitle || _hudValue != percent || _hudAlpha < 255f;
                _hudTitle = nextTitle;
                _hudValue = percent;
                _hudAlpha = 255;
                EnsureRenderTimer();
                if (hudChanged) Invalidate();
            });
        }
        catch (InvalidOperationException) { }
    }

    private void OnAppSliderEnded(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        try
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(() => Program.SetStatus(message));
        }
        catch (InvalidOperationException) { }
    }

    private async void BeginSlider()
    {
        int generation = _sliderGeneration;
        if (Program.Mode == CalismaModu.Tani)
        {
            _sliderReady = true;
            _hudTitle = "DIAG • " + _hudTitle;
            return;
        }
        var result = await ModulatorDenetleyici.OkuAsync(_edgeMode);
        if (IsDisposed || generation != _sliderGeneration || Program.Mode != CalismaModu.Etkin) return;
        if (!result.Basarili)
        {
            _hudMode = 3;
            _hudAnimTime = 0f;
            _hudTitle = "CONTROL UNAVAILABLE";
            Program.SetStatus(result.Hata);
            return;
        }
        _sliderValue = result.Deger;
        _hudValue = result.Deger;
        _lastSentSliderInt = result.Deger;
        _hudMode = _edgeMode == "Volume" ? 1 : 2;
        _sliderReady = true;
        ApplySliderDelta();
    }

    private void ApplySliderDelta()
    {
        if (!_sliderReady) return;
        if (Program.Mode == CalismaModu.Tani)
        {
            _diagnosticDelta += _sliderDelta;
            _sliderDelta = 0;
            Program.SetStatus($"Diagnostic: {_edgeMode} delta {_diagnosticDelta:+0.0;-0.0;0} — not applied to device.");
            return;
        }
        _sliderValue = Math.Clamp(_sliderValue + _sliderDelta, 0, 100);
        _sliderDelta = 0;
        if (Program.Mode == CalismaModu.Etkin)
        {
            int desired = (int)Math.Round(_sliderValue);
            _hudValue = desired;
            _hudTitle = _edgeMode == "Volume" ? "VOLUME" : "BRIGHTNESS";
            if (desired != _lastSentSliderInt)
            {
                _lastSentSliderInt = desired;
                ModulatorDenetleyici.Yaz(_edgeMode, desired);
            }
        }
    }

    public void ApplySliderResult(string mode, ModulatorSonucu result)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) { try { BeginInvoke(() => ApplySliderResult(mode, result)); } catch (InvalidOperationException) { } return; }
        if (Program.Mode != CalismaModu.Etkin || mode != _edgeMode) return;
        int prevHudMode = _hudMode;
        int prevHudValue = _hudValue;
        string prevHudTitle = _hudTitle;
        float prevHudAlpha = _hudAlpha;
        if (!result.Basarili)
        {
            _consecutiveSliderFailures++;
            if (!_sliderReady || _consecutiveSliderFailures >= 2 || !_isFingerDown)
            {
                _hudMode = 3;
                _hudAnimTime = 0f;
                _hudTitle = "FAILED";
            }
            else
            {
                return;
            }
        }
        else
        {
            _consecutiveSliderFailures = 0;
            if (!_isFingerDown) _hudValue = result.Deger;
            _hudMode = mode == "Volume" ? 1 : 2;
            _hudTitle = mode == "Volume" ? "VOLUME" : "BRIGHTNESS";
        }
        bool hudChanged = _hudMode != prevHudMode
            || _hudValue != prevHudValue
            || _hudTitle != prevHudTitle
            || prevHudAlpha < 255f;
        _hudAlpha = 255;
        EnsureRenderTimer();
        if (hudChanged) Invalidate();
    }

    public void SablonlariYenidenYukle()
    {
        var settings = AyarlarYoneticisi.KopyaAl();
        // Gestures with a valid profile match against their own three samples (nearest sample); legacy gestures fall back to the averaged template.
        _templates = settings.ozel_sablonlar.SelectMany(pair =>
            settings.jest_profilleri != null && settings.jest_profilleri.TryGetValue(pair.Key, out var profile) && profile.ornekler is { Count: > 0 }
                ? profile.ornekler.Select(sample => new GestureTemplate(pair.Key, sample, true, profile.yon_duyarli))
                : new[] { new GestureTemplate(pair.Key, pair.Value, true) }).ToList();
        _recognizerV2 = GestureRecognizerV2.Compile(_templates);
    }

    private void ClearDrawing()
    {
        _pendingTrace.Clear();
        _trace.Clear();
        _traceDirty = false;
        _gfx.Clear(Color.Black);
        if (IlkCizimOnayiBekleniyor && _trainingSession != null)
        {
            GestureTraceRenderer.Draw(_gfx, _trainingSession.FirstDrawing, _drawPen, ToCanvas);
        }
        if (Visible) Invalidate();
    }

    private static PointF ToCanvas(PointF2D point) => new(point.X * 250 / TouchContactEngine.Width, point.Y * 250 / TouchContactEngine.Height);
    private void AddTracePoint(PointF2D point)
    {
        _trace.Add(new PointF2D(point.X, point.Y, _traceStroke));
        _traceDirty = true;
        Invalidate();
    }
    private void FlushTrace()
    {
        if (!_traceDirty) return;
        _traceDirty = false;
        // Draw each complete polyline once; alpha caps no longer accumulate with sample density.
        _gfx.Clear(Color.Black);
        GestureTraceRenderer.Draw(_gfx, _trace, _drawPen, ToCanvas);
    }

    internal Bitmap CopyTrace() { FlushTrace(); return (Bitmap)_canvas.Clone(); }

    private void ResetCanvas()
    {
        _appSliderRail.ForceRelease();
        _appSliderActive = false;
        _audioEdgeActive = false;
        lock (_audioEdgeSync)
        {
            _audioEdgeSessionId++;
            _lastSentAudioEdgeSessionId = _audioEdgeSessionId;
            _lastSentAudioEdgeInt = -1;
            _pendingAudioEdgeRequest = null;
        }
        _ebruStrokeActive = false;
        _ebru.CancelAll();
        _gesture.Cancel("reset");
        _contacts.Cancel("reset");
        ClearActiveHoldState();
        _pendingEdgeTap = null;
        _pendingEdgeTapCount = 0;
        _pendingEdgeTapDeadline = 0;
        _isFingerDown = false;
        ClearDrawing();
        Program.ReleaseCursor();
    }
}
