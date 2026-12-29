using System;

namespace CustomTouchpad;

public static class TapManager
{
    private static readonly TapSequenceEngine Sequence = Create();
    private static bool _sequenceStartedInClipboard;
    private static TapSequenceEngine Create()
    {
        var sequence = new TapSequenceEngine(TouchContactEngine.Width, TouchContactEngine.Height)
        {
            TimeoutProvider = () => TouchTunablesPolicy.ResolveTapTimeoutMs(AyarlarYoneticisi.AktifAyarlar.tap_bekleme_ms)
        };
        sequence.Completed += (region, count) => {
            bool startedInClip = _sequenceStartedInClipboard;
            _sequenceStartedInClipboard = false;
            if (startedInClip && !ClipboardLayer.IsOpen)
                return;
            if (Program.Mode == CalismaModu.Duraklatildi)
            {
                var trig = TriggerRef.Tap(region, count);
                if (WindowsMacroRuntime.IsWakeTrigger(trig))
                    Program.RequestMacro(trig);
                return;
            }
            var trigger = TriggerRef.Tap(region, count);
            bool isCornerFeedback = WindowsMacroRuntime.IsCornerFeedbackTrigger(trigger);
            bool valid = Program.Mode == CalismaModu.Tani
                || WindowsMacroRuntime.HasEnabledBinding(trigger)
                || (ClipboardLayer.IsActiveMode && region is >= 1 and <= ClipboardSlotService.SlotCount && count is 1 or 2);
            if (!isCornerFeedback)
            {
                Program.Tuval?.NotifyEbruTapResult(valid);
                if (!valid) EbruAudioEngine.PlayInvalid();
            }
            Program.RequestMacro(trigger);
        };
        sequence.Rejected += reason => {
            if (Program.Mode == CalismaModu.Duraklatildi) return;
            Program.Tuval?.NotifyEbruTapResult(false);
            EbruAudioEngine.PlayInvalid();
            Program.SetStatus("Dokunuş reddedildi: " + reason);
        };
        return sequence;
    }
    public static bool IsRecordingTap => Sequence.IsRecording;
    public static void RegisterTap(PointF2D point)
    {
        if (ClipboardLayer.IsOpen && !ClipboardLayer.IsActiveMode)
        {
            int region = Dollar1.GetTouchpadRegion(point, TouchContactEngine.Width, TouchContactEngine.Height);
            if (region > 0)
            {
                Program.Tuval?.NotifyEbruQuickSplash(true);
                EbruAudioEngine.PlayTap(1);
                Program.RequestMacro(TriggerRef.Tap(region, 1));
            }
            return;
        }
        bool startingNew = !Sequence.IsRecording;
        if (Sequence.RegisterTap(point, Environment.TickCount64))
        {
            if (startingNew) _sequenceStartedInClipboard = ClipboardLayer.IsOpen;
            if (Program.Mode != CalismaModu.Duraklatildi)
            {
                Program.Tuval?.NotifyEbruTap();
                EbruAudioEngine.PlayTap(Sequence.Count);
            }
        }
    }
    public static void RegisterSlotTap(int slot)
    {
        if (slot is < 1 or > 6) return;
        int col = (slot - 1) % 3;
        int row = (slot - 1) / 3;
        float cx = (col + 0.5f) * (TouchContactEngine.Width / 3f);
        float cy = (row + 0.5f) * (TouchContactEngine.Height / 2f);
        bool startingNew = !Sequence.IsRecording;
        if (Sequence.RegisterTap(new PointF2D(cx, cy), Environment.TickCount64))
        {
            if (startingNew) _sequenceStartedInClipboard = true;
            if (Program.Mode != CalismaModu.Duraklatildi)
            {
                Program.Tuval?.NotifyEbruTap();
                EbruAudioEngine.PlayTap(Sequence.Count);
            }
        }
    }
    public static void Tick(long milliseconds, bool contactPending) => Sequence.Tick(milliseconds, contactPending);
    public static void ResetTapQueue()
    {
        _sequenceStartedInClipboard = false;
        if (Sequence.IsRecording)
            Program.Tuval?.NotifyEbruTapResult(false);
        Sequence.Cancel();
    }
    public static void RegisterPhysicalClick(bool isLeftClick, PointF2D point)
    {
        _sequenceStartedInClipboard = false;
        Sequence.Cancel();
        int region = Dollar1.GetTouchpadRegion(point, TouchContactEngine.Width, TouchContactEngine.Height);
        if (region == 0) { Program.SetStatus("Fiziksel tık konumu geçersiz; komut gönderilmedi."); return; }
        if (DisabledRegionPolicy.IsDisabled(AyarlarYoneticisi.AktifAyarlar.kapali_bolgeler, region)) return;
        RegionButton button = isLeftClick ? RegionButton.Left : RegionButton.Right;
        var exact = TriggerRef.Click(region, button);
        var globalFallback = TriggerRef.Click(isLeftClick ? 4 : 6, button);
        TriggerRef trigger = exact;
        bool valid = Program.Mode == CalismaModu.Tani || WindowsMacroRuntime.HasEnabledBinding(exact);
        if (!valid && globalFallback.Region != region && WindowsMacroRuntime.HasEnabledBinding(globalFallback))
        {
            trigger = globalFallback;
            valid = true;
        }
        if (!WindowsMacroRuntime.IsCornerFeedbackTrigger(trigger))
        {
            Program.Tuval?.NotifyEbruQuickSplash(valid);
            if (valid) EbruAudioEngine.PlayTap(1);
            else EbruAudioEngine.PlayInvalid();
        }
        Program.RequestMacro(trigger);
    }
}
