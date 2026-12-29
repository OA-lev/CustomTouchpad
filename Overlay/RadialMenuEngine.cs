namespace CustomTouchpad;

public enum CompassSlot : byte
{
    North = 0,     // -90° (Global anchor)
    NorthEast = 1, // -45° (Context slot)
    East = 2,      //   0° (Global anchor)
    SouthEast = 3, //  45° (Context slot)
    South = 4,     //  90° (Global anchor)
    SouthWest = 5, // 135° (Context slot)
    West = 6,      // 180° (Global anchor)
    NorthWest = 7  // 225° (Context slot)
}

public sealed record RadialSlotItem(
    CompassSlot Slot,
    string MacroId,
    string Title,
    string Subtitle,
    bool IsContextSlot);

public sealed record RadialPhysicsConfig(
    float DeadzoneRadiusDip = 26f,
    float RingCenterRadiusDip = 108f,
    float OuterVisualRadiusDip = 158f,
    float HysteresisAngleDeg = 3.5f,
    float HysteresisRadiusDip = 5f,
    int VisualRevealDelayMs = 55,
    int TapToToggleMaxMs = 180,
    float BlindFlickMinDistanceDip = 44f,
    int TapBackForwardMaxMs = 175,
    float TapBackForwardMaxDistDip = 22f,
    float MouseRawGain = 0.85f,
    float TouchpadDeadzoneMm = 3.5f,
    float TouchpadFullRadiusMm = 14f,
    int TouchpadLiftOffDiscardMs = 35,
    int HoldTimeoutMs = 30_000,
    int ToggleTimeoutMs = 12_000);

public enum RadialSessionPhase
{
    Idle,
    HoldPendingReveal,
    HoldVisible,
    ToggleOpen
}

public enum RadialOutcomeKind
{
    None,
    RevealVisual,
    SelectionChanged,
    Confirm,
    Cancel,
    ReinjectOriginalTrigger
}

public sealed record RadialStepOutcome(
    RadialOutcomeKind Kind,
    int ActiveSlot = -1,
    RadialSlotItem? ConfirmedItem = null);

/// <summary>
/// 8-slot sabit pusula yerleştirici: ana yönler (K, D, G, B) küresel/sistem makroları için sabit çapa,
/// ara yönler (KD, GD, GB, KB) aktif uygulama bağlam makroları içindir.
/// </summary>
public static class RadialCompassBuilder
{
    public const int SlotCount = 8;
    private static readonly int[] CardinalSlots = { 0, 2, 4, 6 };
    private static readonly int[] DiagonalSlots = { 1, 3, 5, 7 };

    public static RadialSlotItem?[] BuildRing(
        ProfileDocument doc,
        IReadOnlyList<AutomationMacroDefinition> macros,
        TriggerContext fg,
        string filterMode = "Otomatik (aktif uygulama + genel)",
        string?[]? pinnedSlots = null)
    {
        var slots = new RadialSlotItem?[SlotCount];
        if (doc == null || macros == null) return slots;

        var entries = CustomContextMenuBuilder.BuildEntries(doc, macros, fg, filterMode);
        if (entries.Count == 0) return slots;

        var entryById = entries.ToDictionary(e => e.MacroId, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);

        // 1. Kullanıcının sabitlediği global slotları önce yerleştir.
        if (pinnedSlots != null)
        {
            int limit = Math.Min(SlotCount, pinnedSlots.Length);
            for (int i = 0; i < limit; i++)
            {
                string? id = pinnedSlots[i];
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (entryById.TryGetValue(id.Trim(), out var entry) && used.Add(entry.MacroId))
                {
                    slots[i] = new RadialSlotItem((CompassSlot)i, entry.MacroId, entry.Title, entry.Subtitle, entry.IsContextMatch);
                }
            }
        }

        var matched = entries.Where(e => e.IsContextMatch && !used.Contains(e.MacroId)).ToList();
        var general = entries.Where(e => !e.IsContextMatch && !used.Contains(e.MacroId)).ToList();
        bool onlyApp = string.Equals(filterMode, "Sadece bu uygulama", StringComparison.OrdinalIgnoreCase);

        int mIdx = 0;
        int gIdx = 0;

        // 2. Ara yönleri (KD, GD, GB, KB) uygulama bağlamıyla doldur.
        foreach (int idx in DiagonalSlots)
        {
            if (slots[idx] != null || mIdx >= matched.Count) continue;
            var e = matched[mIdx++];
            used.Add(e.MacroId);
            slots[idx] = new RadialSlotItem((CompassSlot)idx, e.MacroId, e.Title, e.Subtitle, true);
        }

        // 3. Ana yönleri (K, D, G, B) sabit küresel/sistem makrolarıyla doldur.
        foreach (int idx in CardinalSlots)
        {
            if (slots[idx] != null) continue;
            if (gIdx < general.Count)
            {
                var e = general[gIdx++];
                used.Add(e.MacroId);
                slots[idx] = new RadialSlotItem((CompassSlot)idx, e.MacroId, e.Title, e.Subtitle, false);
            }
            else if (onlyApp && mIdx < matched.Count)
            {
                var e = matched[mIdx++];
                used.Add(e.MacroId);
                slots[idx] = new RadialSlotItem((CompassSlot)idx, e.MacroId, e.Title, e.Subtitle, true);
            }
        }

        // 4. Kalan boş ara yönleri (sadece uygulama değilse) kalan genel makrolarla doldur.
        if (!onlyApp)
        {
            foreach (int idx in DiagonalSlots)
            {
                if (slots[idx] != null || gIdx >= general.Count) continue;
                var e = general[gIdx++];
                used.Add(e.MacroId);
                slots[idx] = new RadialSlotItem((CompassSlot)idx, e.MacroId, e.Title, e.Subtitle, false);
            }
            // Hâlâ yer varsa kalan bağlam makrolarını boş ana yönlere al.
            foreach (int idx in CardinalSlots)
            {
                if (slots[idx] != null || mIdx >= matched.Count) continue;
                var e = matched[mIdx++];
                used.Add(e.MacroId);
                slots[idx] = new RadialSlotItem((CompassSlot)idx, e.MacroId, e.Title, e.Subtitle, true);
            }
        }

        return slots;
    }
}

/// <summary>
/// Bağıl vektör (RawInput / Touchpad mm) tabanlı halka menü seçim durum makinesi.
/// </summary>
public sealed class RadialSelectionStateMachine
{
    private const int HistoryCap = 16;
    private readonly struct SlotSample
    {
        public readonly long TimeMs;
        public readonly int Slot;
        public SlotSample(long timeMs, int slot) { TimeMs = timeMs; Slot = slot; }
    }

    private readonly SlotSample[] _history = new SlotSample[HistoryCap];
    private int _historyHead;
    private int _historyCount;

    public RadialPhysicsConfig Config { get; }
    public RadialSessionPhase Phase { get; private set; } = RadialSessionPhase.Idle;
    public RadialSlotItem?[] Slots { get; private set; } = new RadialSlotItem?[RadialCompassBuilder.SlotCount];
    public float Vx { get; private set; }
    public float Vy { get; private set; }
    public float MaxDistDip { get; private set; }
    public int ActiveSlot { get; private set; } = -1;
    public long StartedAtMs { get; private set; }
    public long LastActivityAtMs { get; private set; }
    public bool PreserveOriginalTap { get; private set; }

    public RadialSelectionStateMachine(RadialPhysicsConfig? config = null)
    {
        Config = config ?? new RadialPhysicsConfig();
    }

    public bool IsActive => Phase != RadialSessionPhase.Idle;

    public RadialStepOutcome BeginHold(RadialSlotItem?[] slots, long nowMs, bool preserveOriginalTap)
    {
        ResetState(slots, nowMs);
        PreserveOriginalTap = preserveOriginalTap;
        Phase = RadialSessionPhase.HoldPendingReveal;
        RecordSample(nowMs, -1);
        return new RadialStepOutcome(RadialOutcomeKind.None, -1);
    }

    public RadialStepOutcome BeginToggle(RadialSlotItem?[] slots, long nowMs)
    {
        ResetState(slots, nowMs);
        PreserveOriginalTap = false;
        Phase = RadialSessionPhase.ToggleOpen;
        RecordSample(nowMs, -1);
        return new RadialStepOutcome(RadialOutcomeKind.RevealVisual, -1);
    }

    public RadialStepOutcome ApplyMouseDelta(float dxDip, float dyDip, long nowMs)
    {
        if (!IsActive) return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);
        Vx += dxDip;
        Vy += dyDip;
        // Dış yarıçapı aşan hareketi kırp ki yön değiştirirken aşırı kaydırmayı geri sarmak gerekmesin.
        float dist = MathF.Sqrt(Vx * Vx + Vy * Vy);
        if (dist > Config.OuterVisualRadiusDip && dist > 0.001f)
        {
            float scale = Config.OuterVisualRadiusDip / dist;
            Vx *= scale;
            Vy *= scale;
            dist = Config.OuterVisualRadiusDip;
        }
        return UpdateVector(dist, nowMs);
    }

    public RadialStepOutcome ApplyTouchpadPositionMm(float relXMm, float relYMm, long nowMs)
    {
        if (!IsActive) return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);
        float fullMm = MathF.Max(1f, Config.TouchpadFullRadiusMm);
        float scale = Config.OuterVisualRadiusDip / fullMm;
        Vx = relXMm * scale;
        Vy = relYMm * scale;
        float dist = MathF.Sqrt(Vx * Vx + Vy * Vy);
        if (dist > Config.OuterVisualRadiusDip && dist > 0.001f)
        {
            float clamp = Config.OuterVisualRadiusDip / dist;
            Vx *= clamp;
            Vy *= clamp;
            dist = Config.OuterVisualRadiusDip;
        }
        return UpdateVector(dist, nowMs);
    }

    private RadialStepOutcome UpdateVector(float distDip, long nowMs)
    {
        LastActivityAtMs = nowMs;
        if (distDip > MaxDistDip) MaxDistDip = distDip;

        float exitDead = Config.DeadzoneRadiusDip;
        float enterDead = MathF.Max(4f, Config.DeadzoneRadiusDip - Config.HysteresisRadiusDip);

        int nextSlot;
        if (ActiveSlot >= 0 ? distDip < enterDead : distDip < exitDead)
        {
            nextSlot = -1;
        }
        else
        {
            nextSlot = AngleToSlot(Vx, Vy, ActiveSlot, Config.HysteresisAngleDeg);
        }

        RecordSample(nowMs, nextSlot);
        if (nextSlot != ActiveSlot)
        {
            ActiveSlot = nextSlot;
            return new RadialStepOutcome(RadialOutcomeKind.SelectionChanged, ActiveSlot);
        }
        return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);
    }

    public RadialStepOutcome OnTick(long nowMs)
    {
        if (Phase == RadialSessionPhase.Idle)
            return new RadialStepOutcome(RadialOutcomeKind.None, -1);

        long elapsed = nowMs - StartedAtMs;
        if (Phase == RadialSessionPhase.HoldPendingReveal && elapsed >= Config.VisualRevealDelayMs)
        {
            Phase = RadialSessionPhase.HoldVisible;
            return new RadialStepOutcome(RadialOutcomeKind.RevealVisual, ActiveSlot);
        }

        if (Phase is RadialSessionPhase.HoldPendingReveal or RadialSessionPhase.HoldVisible)
        {
            if (elapsed >= Config.HoldTimeoutMs)
                return ForceCancel();
        }
        else if (Phase == RadialSessionPhase.ToggleOpen)
        {
            if (nowMs - LastActivityAtMs >= Config.ToggleTimeoutMs)
                return ForceCancel();
        }

        return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);
    }

    public RadialStepOutcome OnTriggerReleased(long nowMs, bool isTouchpadLift = false)
    {
        if (Phase is not (RadialSessionPhase.HoldPendingReveal or RadialSessionPhase.HoldVisible))
            return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);

        int chosenSlot = isTouchpadLift
            ? ResolveHistoricalSlot(nowMs - Config.TouchpadLiftOffDiscardMs, ActiveSlot)
            : ActiveSlot;

        long elapsed = nowMs - StartedAtMs;

        if (PreserveOriginalTap && elapsed <= Config.TapBackForwardMaxMs && MaxDistDip <= Config.TapBackForwardMaxDistDip)
        {
            ResetToIdle();
            return new RadialStepOutcome(RadialOutcomeKind.ReinjectOriginalTrigger);
        }

        if (Phase == RadialSessionPhase.HoldPendingReveal)
        {
            if (MaxDistDip >= Config.BlindFlickMinDistanceDip && chosenSlot >= 0 && Slots[chosenSlot] != null)
            {
                var item = Slots[chosenSlot];
                ResetToIdle();
                return new RadialStepOutcome(RadialOutcomeKind.Confirm, chosenSlot, item);
            }
            if (elapsed <= Config.TapToToggleMaxMs && MaxDistDip <= Config.DeadzoneRadiusDip)
            {
                Phase = RadialSessionPhase.ToggleOpen;
                LastActivityAtMs = nowMs;
                return new RadialStepOutcome(RadialOutcomeKind.RevealVisual, ActiveSlot);
            }
            return ForceCancel();
        }

        if (elapsed <= Config.TapToToggleMaxMs && MaxDistDip <= Config.DeadzoneRadiusDip)
        {
            Phase = RadialSessionPhase.ToggleOpen;
            LastActivityAtMs = nowMs;
            return new RadialStepOutcome(RadialOutcomeKind.None, ActiveSlot);
        }

        if (chosenSlot >= 0 && Slots[chosenSlot] != null)
        {
            var item = Slots[chosenSlot];
            ResetToIdle();
            return new RadialStepOutcome(RadialOutcomeKind.Confirm, chosenSlot, item);
        }

        return ForceCancel();
    }

    public RadialStepOutcome OnConfirmClick()
    {
        if (!IsActive) return new RadialStepOutcome(RadialOutcomeKind.None, -1);
        if (ActiveSlot >= 0 && Slots[ActiveSlot] != null)
        {
            var item = Slots[ActiveSlot];
            int idx = ActiveSlot;
            ResetToIdle();
            return new RadialStepOutcome(RadialOutcomeKind.Confirm, idx, item);
        }
        return ForceCancel();
    }

    public RadialStepOutcome ForceCancel()
    {
        ResetToIdle();
        return new RadialStepOutcome(RadialOutcomeKind.Cancel, -1);
    }

    public static int AngleToSlot(double dx, double dy, int currentSlot = -1, float hysteresisDeg = 3.5f)
    {
        if (dx == 0 && dy == 0) return -1;
        // Kuzey (-Y) = 0°, saat yönünde artar: N=0°, NE=45°, E=90°, SE=135°, S=180°, SW=225°, W=270°, NW=315°
        double angle = Math.Atan2(dx, -dy) * (180.0 / Math.PI);
        if (angle < 0) angle += 360.0;

        if (currentSlot >= 0 && currentSlot < RadialCompassBuilder.SlotCount)
        {
            double center = currentSlot * 45.0;
            double diff = Math.Abs(angle - center);
            if (diff > 180.0) diff = 360.0 - diff;
            if (diff <= 22.5 + hysteresisDeg)
                return currentSlot;
        }

        int slot = (int)Math.Floor((angle + 22.5) / 45.0) % RadialCompassBuilder.SlotCount;
        return slot;
    }

    private void RecordSample(long timeMs, int slot)
    {
        _history[_historyHead] = new SlotSample(timeMs, slot);
        _historyHead = (_historyHead + 1) % HistoryCap;
        if (_historyCount < HistoryCap) _historyCount++;
    }

    private int ResolveHistoricalSlot(long targetTimeMs, int fallback)
    {
        if (_historyCount == 0) return fallback;
        int bestSlot = fallback;
        bool found = false;
        for (int i = 0; i < _historyCount; i++)
        {
            int idx = (_historyHead - 1 - i + HistoryCap) % HistoryCap;
            var s = _history[idx];
            if (s.TimeMs <= targetTimeMs)
            {
                bestSlot = s.Slot;
                found = true;
                break;
            }
        }
        return found ? bestSlot : fallback;
    }

    private void ResetState(RadialSlotItem?[] slots, long nowMs)
    {
        var copy = new RadialSlotItem?[RadialCompassBuilder.SlotCount];
        if (slots != null)
            Array.Copy(slots, copy, Math.Min(slots.Length, RadialCompassBuilder.SlotCount));
        Slots = copy;
        Vx = 0;
        Vy = 0;
        MaxDistDip = 0;
        ActiveSlot = -1;
        StartedAtMs = nowMs;
        LastActivityAtMs = nowMs;
        _historyHead = 0;
        _historyCount = 0;
    }

    private void ResetToIdle()
    {
        Phase = RadialSessionPhase.Idle;
        Vx = 0;
        Vy = 0;
        MaxDistDip = 0;
        ActiveSlot = -1;
        PreserveOriginalTap = false;
        _historyHead = 0;
        _historyCount = 0;
    }
}
