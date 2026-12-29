#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CustomTouchpad;

public enum EbruSoundProfile
{
    Ebru,
    Basit
}

public enum EbruSoundKind
{
    Tap1,
    Tap2,
    Tap3,
    ValidAbsorb,
    InvalidSwirl,
    CornerTap,
    Flick,
    Pinch,
    Spread,
    CornerPull,
    EdgeDetent,
    DictationStart,
    DictationStop
}

/// <summary>
/// Ardışık hızlı tekrarlı hareketlerde (kenar çentiği / fiske / büz-aç) işitsel yorgunluğu yumuşatır.
/// </summary>
public sealed class AntiFatigueGate
{
    private readonly object _gate = new();
    private long _lastTickMs = long.MinValue;
    private double _heat;

    public bool TryAcquire(long nowMs, int minIntervalMs, out float gainScale)
    {
        lock (_gate)
        {
            if (_lastTickMs != long.MinValue)
            {
                long dt = nowMs - _lastTickMs;
                if (dt < 0) dt = 0;
                if (dt < minIntervalMs)
                {
                    gainScale = 0f;
                    return false;
                }
                _heat *= Math.Exp(-dt / 250.0);
                if (dt < 180)
                    _heat = Math.Min(1.0, _heat + 0.22);
            }
            _lastTickMs = nowMs;
            gainScale = (float)Math.Pow(10.0, (-8.0 * _heat) / 20.0);
            return true;
        }
    }
}

public static class EbruAudioEngine
{
    public const int SampleRate = 48_000;
    public const int TrailingSilenceSamples = SampleRate * 25 / 1000;
    public const int VariantCount = 4;

    private static readonly int KindCount = Enum.GetValues<EbruSoundKind>().Length;
    private static readonly int ProfileCount = Enum.GetValues<EbruSoundProfile>().Length;

    // [profile][kind][variant] ön-üretimli PCM-ready mono float havuzu (çalışma zamanı sıfır DSP maliyeti)
    private static readonly Lazy<float[][][][]> Bank = new(BuildBank, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly int[] LastVariant = new int[KindCount];
    private static readonly AntiFatigueGate FatigueGate = new();
    private static readonly EbruWaveMixer Mixer = new();

    public static bool PlaybackEnabled { get; set; }

    public static void Shutdown() => Mixer.Shutdown();

    public static void PlayTap(int tapCount)
    {
        var kind = tapCount switch
        {
            <= 1 => EbruSoundKind.Tap1,
            2 => EbruSoundKind.Tap2,
            _ => EbruSoundKind.Tap3
        };
        Play(kind, useFatigueGate: false, minIntervalMs: 0);
    }

    public static void PlayValid() => Play(EbruSoundKind.ValidAbsorb, useFatigueGate: false, minIntervalMs: 0);
    public static void PlayInvalid() => Play(EbruSoundKind.InvalidSwirl, useFatigueGate: false, minIntervalMs: 0);
    public static void PlayCornerTap() => Play(EbruSoundKind.CornerTap, useFatigueGate: false, minIntervalMs: 0);
    public static void PlayCornerPull() => Play(EbruSoundKind.CornerPull, useFatigueGate: false, minIntervalMs: 0);
    public static void PlayDictation(bool started)
        => Play(started ? EbruSoundKind.DictationStart : EbruSoundKind.DictationStop, useFatigueGate: false, minIntervalMs: 0);

    public static void PlayFlick() => Play(EbruSoundKind.Tap1, useFatigueGate: true, minIntervalMs: 28);
    public static void PlayPinch() => Play(EbruSoundKind.Pinch, useFatigueGate: true, minIntervalMs: 32);
    public static void PlaySpread() => Play(EbruSoundKind.Spread, useFatigueGate: true, minIntervalMs: 32);
    public static void PlayEdgeDetent() => Play(EbruSoundKind.EdgeDetent, useFatigueGate: true, minIntervalMs: 32);

    public static void PlayPreview(EbruSoundProfile profile, float gain)
    {
        if (Program.Exiting || gain <= 0f) return;
        var bank = Bank.Value;
        float[] tap = bank[(int)profile][(int)EbruSoundKind.Tap1][0];
        float[] valid = bank[(int)profile][(int)EbruSoundKind.ValidAbsorb][0];
        float[] invalid = bank[(int)profile][(int)EbruSoundKind.InvalidSwirl][0];

        _ = Task.Run(() =>
        {
            try
            {
                Mixer.Enqueue(tap, gain);
                Thread.Sleep(150);
                if (Program.Exiting) return;
                Mixer.Enqueue(valid, gain);
                Thread.Sleep(240);
                if (Program.Exiting) return;
                Mixer.Enqueue(invalid, gain);
            }
            catch { }
        });
    }

    private static void Play(EbruSoundKind kind, bool useFatigueGate, int minIntervalMs)
    {
        if (!PlaybackEnabled || Program.Exiting || Program.Mode == CalismaModu.Duraklatildi) return;
        float gain = EbruSoundPolicy.GainOf(AyarlarYoneticisi.AktifAyarlar.ebru_ses_duzeyi);
        if (gain <= 0f) return;

        long nowMs = Environment.TickCount64;
        if (useFatigueGate)
        {
            if (!FatigueGate.TryAcquire(nowMs, minIntervalMs, out float fatigueScale))
                return;
            gain *= fatigueScale;
        }

        var profile = EbruSoundCharacterPolicy.Resolve(AyarlarYoneticisi.AktifAyarlar.ebru_ses_karakteri) == "Basit"
            ? EbruSoundProfile.Basit
            : EbruSoundProfile.Ebru;

        int kIdx = (int)kind;
        int prev = Volatile.Read(ref LastVariant[kIdx]);
        int variant = (prev + 1 + ((int)(nowMs & 1))) % VariantCount;
        Volatile.Write(ref LastVariant[kIdx], variant);

        float[] samples = Bank.Value[(int)profile][kIdx][variant];
        Mixer.Enqueue(samples, gain);
    }

    public static byte[] BuildPcm16(EbruSoundKind kind, int variant, float gain)
        => BuildPcm16(kind, variant, gain, EbruSoundProfile.Ebru);

    public static byte[] BuildPcm16(EbruSoundKind kind, int variant, float gain, EbruSoundProfile profile)
    {
        float g = EbruNoise.Clamp(gain, 0f, 1f);
        float[] src = Bank.Value[(int)profile][(int)kind][Math.Abs(variant) % VariantCount];
        var pcm = new byte[(src.Length + TrailingSilenceSamples) * 2];
        for (int i = 0; i < src.Length; i++)
        {
            int sample = (int)MathF.Round(src[i] * g * 32760f);
            if (sample > 32760) sample = 32760;
            else if (sample < -32760) sample = -32760;
            pcm[i * 2] = (byte)(sample & 0xFF);
            pcm[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return pcm;
    }

    public static float[] Synthesize(EbruSoundKind kind, int variant)
        => Synthesize(kind, variant, EbruSoundProfile.Ebru);

    public static float[] Synthesize(EbruSoundKind kind, int variant, EbruSoundProfile profile)
    {
        int v = Math.Abs(variant) % VariantCount;
        bool isEbru = profile == EbruSoundProfile.Ebru;
        uint seed = unchecked(0x9E3779B9u + (uint)kind * 7919u + (uint)v * 104729u + (uint)profile * 31337u);
        var rng = new Random(unchecked((int)seed));

        bool narrowJitter = kind is EbruSoundKind.Tap1 or EbruSoundKind.Tap2 or EbruSoundKind.Tap3 or EbruSoundKind.DictationStart or EbruSoundKind.DictationStop;
        double jitterAmt = narrowJitter ? 0.008 : 0.022;
        double centered = (v - 1.5) / 1.5;
        double pitchMul = 1.0 + centered * jitterAmt;
        double cutoffMul = 1.0 + centered * 0.08;

        double[] raw = (isEbru, kind) switch
        {
            // --- EBRU PROFILI (kitreli su / ebru teknesi / aharli kagit emilimi / girdap dagilmasi) ---
            (true, EbruSoundKind.Tap1) => SynthEbruDropTap(1, corner: false, pitchMul, rng),
            (true, EbruSoundKind.Tap2) => SynthEbruDropTap(2, corner: false, pitchMul, rng),
            (true, EbruSoundKind.Tap3) => SynthEbruDropTap(3, corner: false, pitchMul, rng),
            (true, EbruSoundKind.CornerTap) => SynthEbruDropTap(1, corner: true, pitchMul, rng),
            (true, EbruSoundKind.Flick) => SynthEbruFlick(cutoffMul, rng),
            (true, EbruSoundKind.ValidAbsorb) => SynthEbruValidAbsorb(pitchMul, rng),
            (true, EbruSoundKind.InvalidSwirl) => SynthEbruInvalidSwirl(pitchMul, rng),
            (true, EbruSoundKind.Pinch) => SynthEbruPinchSpread(isSpread: false, cutoffMul, rng),
            (true, EbruSoundKind.Spread) => SynthEbruPinchSpread(isSpread: true, cutoffMul, rng),
            (true, EbruSoundKind.CornerPull) => SynthEbruCornerPull(cutoffMul, pitchMul, rng),
            (true, EbruSoundKind.EdgeDetent) => SynthEbruEdgeDetent(pitchMul, rng),
            (true, EbruSoundKind.DictationStart) => SynthEbruDictation(start: true, pitchMul, rng),
            (true, EbruSoundKind.DictationStop) => SynthEbruDictation(start: false, pitchMul, rng),

            // --- BASIT PROFILI (ultra kisa, tekil, notr haptik tiklar - kuyruksuz) ---
            (false, EbruSoundKind.Tap1) => SynthCrispTick(1120.0 * pitchMul, 0.0, 0.0085, 0.52, rng),
            (false, EbruSoundKind.Tap2) => SynthCrispTick(1300.0 * pitchMul, 0.0, 0.0085, 0.52, rng),
            (false, EbruSoundKind.Tap3) => SynthCrispTick(1500.0 * pitchMul, 0.0, 0.0085, 0.54, rng),
            (false, EbruSoundKind.CornerTap) => SynthCrispTick(1640.0 * pitchMul, 0.0, 0.0080, 0.52, rng),
            (false, EbruSoundKind.Flick) => SynthPaperSweep(680.0 * cutoffMul, 1750.0 * cutoffMul, 0.024, 1.25, 0.36, false, rng),
            (false, EbruSoundKind.ValidAbsorb) => SynthCrispTick(980.0 * pitchMul, 0.0, 0.0110, 0.50, rng),
            (false, EbruSoundKind.InvalidSwirl) => SynthCrispTick(320.0 * pitchMul, 0.0, 0.0140, 0.48, rng),
            (false, EbruSoundKind.Pinch) => SynthPaperSweep(1300.0 * cutoffMul, 520.0 * cutoffMul, 0.026, 1.25, 0.36, false, rng),
            (false, EbruSoundKind.Spread) => SynthPaperSweep(520.0 * cutoffMul, 1300.0 * cutoffMul, 0.026, 1.25, 0.36, false, rng),
            (false, EbruSoundKind.CornerPull) => SynthPaperSweep(580.0 * cutoffMul, 1480.0 * cutoffMul, 0.028, 1.25, 0.36, false, rng),
            (false, EbruSoundKind.EdgeDetent) => SynthCrispTick(1200.0 * pitchMul, 0.0, 0.0070, 0.24, rng),
            (false, EbruSoundKind.DictationStart) => SynthCrispTick(1040.0 * pitchMul, 0.0, 0.0120, 0.50, rng),
            (false, EbruSoundKind.DictationStop) => SynthCrispTick(620.0 * pitchMul, 0.0, 0.0120, 0.46, rng),
            _ => SynthCrispTick(1120.0, 0.0, 0.0085, 0.52, rng)
        };

        double lpf = isEbru
            ? kind switch
            {
                EbruSoundKind.Tap1 => 3800.0,
                EbruSoundKind.Tap2 => 3900.0,
                EbruSoundKind.Tap3 => 4000.0,
                EbruSoundKind.CornerTap => 4100.0,
                EbruSoundKind.Flick => 4200.0,
                EbruSoundKind.CornerPull => 3600.0,
                EbruSoundKind.Pinch => 3400.0,
                EbruSoundKind.Spread => 3900.0,
                EbruSoundKind.ValidAbsorb => 2800.0,
                EbruSoundKind.InvalidSwirl => 2400.0,
                EbruSoundKind.EdgeDetent => 3200.0,
                EbruSoundKind.DictationStart => 3300.0,
                EbruSoundKind.DictationStop => 2100.0,
                _ => 3800.0
            }
            : kind switch
            {
                EbruSoundKind.InvalidSwirl => 1100.0,
                EbruSoundKind.DictationStop => 1750.0,
                _ => 5000.0
            };

        double targetPeak = isEbru
            ? kind switch
            {
                EbruSoundKind.EdgeDetent => 0.20,
                EbruSoundKind.Pinch or EbruSoundKind.Spread => 0.34,
                EbruSoundKind.Flick or EbruSoundKind.CornerPull => 0.38,
                EbruSoundKind.CornerTap or EbruSoundKind.DictationStart or EbruSoundKind.DictationStop => 0.40,
                EbruSoundKind.ValidAbsorb or EbruSoundKind.InvalidSwirl => 0.44,
                EbruSoundKind.Tap1 or EbruSoundKind.Tap2 or EbruSoundKind.Tap3 => 0.46,
                _ => 0.42
            }
            : kind switch
            {
                EbruSoundKind.EdgeDetent => 0.24,
                EbruSoundKind.Flick or EbruSoundKind.Pinch or EbruSoundKind.Spread or EbruSoundKind.CornerPull => 0.38,
                _ => 0.52
            };

        return FinalizeFloat(raw, lpf, (float)targetPeak);
    }

    private static float[][][][] BuildBank()
    {
        var bank = new float[ProfileCount][][][];
        for (int p = 0; p < ProfileCount; p++)
        {
            bank[p] = new float[KindCount][][];
            for (int k = 0; k < KindCount; k++)
            {
                bank[p][k] = new float[VariantCount][];
                for (int v = 0; v < VariantCount; v++)
                    bank[p][k][v] = Synthesize((EbruSoundKind)k, v, (EbruSoundProfile)p);
            }
        }
        return bank;
    }

    // --- Ebru Profili (Sakin, sade Minnaert su damlasi tarifleri) ---

    private static double[] SynthEbruDropTap(int tapCount, bool corner, double pitchMul, Random rng)
    {
        double durSec = corner ? 0.028 : (0.036 + (tapCount - 1) * 0.004);
        int n = (int)(SampleRate * durSec);
        var buf = new double[n];

        double baseF = (corner ? 640.0 : tapCount switch { 1 => 420.0, 2 => 510.0, _ => 610.0 }) * pitchMul;
        double decay = corner ? 0.009 : 0.013;
        AddViscousDrop(buf, 0, baseF, riseFraction: 0.09,
            riseTauSec: 0.007, decayTauSec: decay, attackMs: 1.0, amp: 0.85);
        return buf;
    }

    private static double[] SynthEbruFlick(double cutoffMul, Random rng)
    {
        int n = (int)(SampleRate * 0.038);
        var buf = new double[n];
        AddViscousDrop(buf, 0, 560.0 * cutoffMul, riseFraction: 0.22,
            riseTauSec: 0.014, decayTauSec: 0.011, attackMs: 1.4, amp: 0.65);
        return buf;
    }

    private static double[] SynthEbruCornerPull(double cutoffMul, double pitchMul, Random rng)
    {
        int n = (int)(SampleRate * 0.048);
        var buf = new double[n];
        AddViscousDrop(buf, 0, 460.0 * pitchMul, riseFraction: 0.24,
            riseTauSec: 0.018, decayTauSec: 0.014, attackMs: 1.6, amp: 0.68);
        return buf;
    }

    private static double[] SynthEbruPinchSpread(bool isSpread, double cutoffMul, Random rng)
    {
        int n = (int)(SampleRate * 0.045);
        var buf = new double[n];
        double f0 = (isSpread ? 420.0 : 620.0) * cutoffMul;
        double rise = isSpread ? 0.26 : -0.22;
        AddViscousDrop(buf, 0, f0, riseFraction: rise,
            riseTauSec: 0.018, decayTauSec: 0.013, attackMs: 1.5, amp: 0.62);
        return buf;
    }

    private static double[] SynthEbruValidAbsorb(double pitchMul, Random rng)
    {
        int n = (int)(SampleRate * 0.092);
        var buf = new double[n];
        AddViscousDrop(buf, 0, 440.0 * pitchMul, riseFraction: 0.06, riseTauSec: 0.010,
            decayTauSec: 0.022, attackMs: 1.8, amp: 0.58);
        AddViscousDrop(buf, (int)(SampleRate * 0.028), 660.0 * pitchMul, riseFraction: 0.05, riseTauSec: 0.012,
            decayTauSec: 0.026, attackMs: 1.8, amp: 0.62);
        return buf;
    }

    private static double[] SynthEbruInvalidSwirl(double pitchMul, Random rng)
    {
        int n = (int)(SampleRate * 0.072);
        var buf = new double[n];
        AddViscousDrop(buf, 0, 270.0 * pitchMul, riseFraction: -0.14, riseTauSec: 0.022,
            decayTauSec: 0.024, attackMs: 2.0, amp: 0.72);
        return buf;
    }

    private static double[] SynthEbruEdgeDetent(double pitchMul, Random rng)
    {
        int n = (int)(SampleRate * 0.014);
        var buf = new double[n];
        AddViscousDrop(buf, 0, 780.0 * pitchMul, riseFraction: 0.04, riseTauSec: 0.004,
            decayTauSec: 0.0045, attackMs: 0.6, amp: 0.55);
        return buf;
    }

    private static double[] SynthEbruDictation(bool start, double pitchMul, Random rng)
    {
        int n = (int)(SampleRate * 0.058);
        var buf = new double[n];
        if (start)
            AddViscousDrop(buf, 0, 480.0 * pitchMul, riseFraction: 0.16, riseTauSec: 0.016,
                decayTauSec: 0.020, attackMs: 1.6, amp: 0.66);
        else
            AddViscousDrop(buf, 0, 520.0 * pitchMul, riseFraction: -0.16, riseTauSec: 0.016,
                decayTauSec: 0.020, attackMs: 1.6, amp: 0.64);
        return buf;
    }

    // --- Basit Profil (Tekil, Nötr Haptik Tıklar & Süpürmeler) Sentez Tarifleri ---

    private static double[] SynthCrispTick(double fMain, double fSub, double durSec, double peakScale, Random rng)
    {
        int n = Math.Max(64, (int)(SampleRate * durSec));
        var buf = new double[n];
        var m1 = new ModalResonator(fMain, durSec * 0.58);
        var pink = new PinkNoise();
        var bpf = new Biquad();
        bpf.SetBandPass(fMain, 1.4);

        int pulseSamples = Math.Max(16, (int)(SampleRate * 0.0007));
        for (int i = 0; i < n; i++)
        {
            double ex = i < pulseSamples ? Math.Sin(Math.PI * i / pulseSamples) + 0.14 * bpf.Process(pink.Next(rng)) : 0.0;
            buf[i] = m1.Process(ex) * peakScale;
        }
        return buf;
    }

    private static double[] SynthPaperSweep(double fStart, double fEnd, double durSec, double q, double peakScale, bool withInitialTouch, Random rng)
    {
        int n = Math.Max(128, (int)(SampleRate * durSec));
        var buf = new double[n];
        var pink = new PinkNoise();
        var bpf = new Biquad();
        var touchRes = withInitialTouch ? new ModalResonator(560.0, 0.008) : default;
        int touchSamples = (int)(SampleRate * 0.0014);

        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Math.Max(1, n - 1);
            if ((i & 15) == 0)
            {
                double fc = fStart * Math.Pow(Math.Max(80.0, fEnd) / Math.Max(80.0, fStart), t);
                bpf.SetBandPass(fc, q);
            }
            double env = Math.Pow(Math.Sin(Math.PI * t), 0.72) * (1.0 - 0.30 * t);
            double sweep = env * bpf.Process(pink.Next(rng));
            double touch = withInitialTouch && i < touchSamples ? 0.35 * touchRes.Process(Math.Sin(Math.PI * i / touchSamples)) : (withInitialTouch ? 0.35 * touchRes.Process(0.0) : 0.0);
            buf[i] = (sweep + touch) * peakScale;
        }
        return buf;
    }

    private static double[] SynthDoubleSeal(double f1, double f2, double gapSec, double durSec, bool withPaperBreath, double lpfHz, double peakScale, Random rng)
    {
        int n = Math.Max(256, (int)(SampleRate * durSec));
        var buf = new double[n];
        var pink = new PinkNoise();
        var breathBpf = new Biquad();
        breathBpf.SetBandPass(1350.0, 1.2);
        int breathLen = (int)(SampleRate * 0.018);

        int offset1 = withPaperBreath ? (int)(SampleRate * 0.012) : 0;
        int offset2 = offset1 + (int)(SampleRate * gapSec);
        int pulseLen = (int)(SampleRate * 0.0018);

        var m1a = new ModalResonator(f1, 0.045);
        var m1b = new ModalResonator(f1 * 2.76, 0.014);
        var m2a = new ModalResonator(f2, 0.055);
        var m2b = new ModalResonator(f2 * 2.76, 0.016);
        var toneLpf = new Biquad();
        toneLpf.SetLowPass(lpfHz);

        for (int i = 0; i < n; i++)
        {
            double breath = 0.0;
            if (withPaperBreath && i < breathLen)
            {
                double env = Math.Sin(Math.PI * i / breathLen);
                breath = 0.24 * env * breathBpf.Process(pink.Next(rng));
            }
            int i1 = i - offset1;
            double ex1 = (i1 >= 0 && i1 < pulseLen) ? Math.Sin(Math.PI * i1 / pulseLen) + 0.14 * pink.Next(rng) : 0.0;
            int i2 = i - offset2;
            double ex2 = (i2 >= 0 && i2 < pulseLen) ? Math.Sin(Math.PI * i2 / pulseLen) + 0.14 * pink.Next(rng) : 0.0;

            double hit1 = m1a.Process(ex1) + 0.28 * m1b.Process(ex1);
            double hit2 = m2a.Process(ex2) + 0.28 * m2b.Process(ex2);
            buf[i] = toneLpf.Process(breath + hit1 * 0.85 + hit2) * peakScale;
        }
        return buf;
    }

    private static double[] SynthDoubleKnock(double f1a, double f1b, double f2a, double f2b, double gapSec, double durSec, double lpfHz, double peakScale, Random rng)
    {
        int n = Math.Max(256, (int)(SampleRate * durSec));
        var buf = new double[n];
        int hit2Offset = (int)(SampleRate * gapSec);
        int pulseLen = (int)(SampleRate * 0.0020);
        var k1a = new ModalResonator(f1a, 0.022);
        var k1b = new ModalResonator(f1b, 0.009);
        var k2a = new ModalResonator(f2a, 0.028);
        var k2b = new ModalResonator(f2b, 0.010);
        var pink = new PinkNoise();
        var lpf = new Biquad();
        lpf.SetLowPass(lpfHz);

        for (int i = 0; i < n; i++)
        {
            double ex1 = i < pulseLen ? Math.Sin(Math.PI * i / pulseLen) + 0.12 * pink.Next(rng) : 0.0;
            int j = i - hit2Offset;
            double ex2 = (j >= 0 && j < pulseLen) ? 0.82 * (Math.Sin(Math.PI * j / pulseLen) + 0.10 * pink.Next(rng)) : 0.0;
            double s1 = k1a.Process(ex1) + 0.30 * k1b.Process(ex1);
            double s2 = k2a.Process(ex2) + 0.25 * k2b.Process(ex2);
            buf[i] = lpf.Process(s1 + s2) * peakScale;
        }
        return buf;
    }

    private static double[] SynthCornerPull(double fStart, double fEnd, double settleHz, double durSec, double peakScale, Random rng)
    {
        int n = Math.Max(256, (int)(SampleRate * durSec));
        var buf = new double[n];
        var pink = new PinkNoise();
        var bpf = new Biquad();
        var settleA = new ModalResonator(settleHz, 0.016);
        var settleB = new ModalResonator(settleHz * 2.76, 0.007);
        int slideEnd = (int)(n * 0.72);
        int pulseLen = (int)(SampleRate * 0.0012);

        for (int i = 0; i < n; i++)
        {
            double slide = 0.0;
            if (i < slideEnd)
            {
                double t = (double)i / Math.Max(1, slideEnd - 1);
                if ((i & 15) == 0)
                    bpf.SetBandPass(fStart * Math.Pow(fEnd / fStart, t), 1.4);
                slide = Math.Sin(Math.PI * t) * 0.55 * bpf.Process(pink.Next(rng));
            }
            int j = i - slideEnd;
            double ex = (j >= 0 && j < pulseLen) ? Math.Sin(Math.PI * j / pulseLen) + 0.15 * pink.Next(rng) : 0.0;
            double settle = settleA.Process(ex) + 0.35 * settleB.Process(ex);
            buf[i] = (slide + settle) * peakScale;
        }
        return buf;
    }

    private static float[] FinalizeFloat(double[] buf, double lpfHz, float targetPeak)
    {
        var hpf = new Biquad();
        hpf.SetHighPass(110.0);
        var lpf = new Biquad();
        lpf.SetLowPass(lpfHz);

        double maxAbs = 1e-9;
        int tailFade = Math.Min(buf.Length / 4, (int)(SampleRate * 0.003));
        for (int i = 0; i < buf.Length; i++)
        {
            double s = lpf.Process(hpf.Process(buf[i]));
            if (i >= buf.Length - tailFade)
            {
                double u = (double)(buf.Length - 1 - i) / Math.Max(1, tailFade);
                s *= u;
            }
            buf[i] = s;
            double a = Math.Abs(s);
            if (a > maxAbs) maxAbs = a;
        }

        double norm = targetPeak / maxAbs;
        var outBuf = new float[buf.Length];
        double tanhDiv = Math.Tanh(1.15);
        for (int i = 0; i < buf.Length; i++)
        {
            double v = Math.Tanh(buf[i] * norm * 1.15) / tanhDiv;
            outBuf[i] = (float)v;
        }
        return outBuf;
    }

    // --- Düşük Maliyetli DSP Yapı Taşları ---

    private struct FirstOrderAllpass
    {
        private double _a, _x1, _y1;

        public void SetFreq(double fc)
        {
            double t = Math.Tan(Math.PI * Math.Clamp(fc, 40.0, SampleRate * 0.45) / SampleRate);
            _a = (t - 1.0) / (t + 1.0);
        }

        public double Process(double x)
        {
            double y = _a * x + _x1 - _a * _y1;
            _x1 = x;
            _y1 = y;
            return y;
        }
    }

    private static void AddViscousDrop(
        double[] buf, int startSample, double f0, double riseFraction,
        double riseTauSec, double decayTauSec, double attackMs, double amp)
    {
        if (startSample < 0 || startSample >= buf.Length) return;
        int attackN = Math.Max(1, (int)(SampleRate * attackMs * 0.001));
        int len = Math.Min(buf.Length - startSample, (int)(SampleRate * decayTauSec * 5.5));
        double phase = 0.0;
        double tauR = Math.Max(0.003, riseTauSec);

        for (int k = 0; k < len; k++)
        {
            double t = (double)k / SampleRate;
            double f = f0 * (1.0 + riseFraction * (1.0 - Math.Exp(-t / tauR)));
            phase += 2.0 * Math.PI * f / SampleRate;

            double atk = k < attackN ? 0.5 * (1.0 - Math.Cos(Math.PI * k / attackN)) : 1.0;
            double env = atk * Math.Exp(-t / decayTauSec);
            buf[startSample + k] += amp * env * Math.Sin(phase);
        }
    }

    private static void AddWetImpact(
        double[] buf, int startSample, double pulseMs, double noiseMs,
        double bpfHz, double q, double amp, Random rng)
    {
        if (startSample < 0 || startSample >= buf.Length) return;
        int pulseN = Math.Max(1, (int)(SampleRate * pulseMs * 0.001));
        int noiseN = Math.Max(1, (int)(SampleRate * noiseMs * 0.001));
        int len = Math.Min(buf.Length - startSample, Math.Max(pulseN, noiseN));

        var pink = new PinkNoise();
        var bpf = new Biquad();
        bpf.SetBandPass(bpfHz, q);

        for (int k = 0; k < len; k++)
        {
            double s = 0.0;
            if (k < pulseN)
                s += 0.55 * Math.Sin(Math.PI * k / pulseN);
            if (k < noiseN)
            {
                double env = Math.Exp(-4.0 * k / noiseN);
                s += 0.85 * env * bpf.Process(pink.Next(rng));
            }
            buf[startSample + k] += amp * s;
        }
    }

    private struct ModalResonator
    {
        private readonly double _a1, _a2, _g;
        private double _x1, _x2, _y1, _y2;

        public ModalResonator(double freqHz, double t60Seconds)
        {
            double w0 = 2.0 * Math.PI * Math.Clamp(freqHz, 40.0, SampleRate * 0.45) / SampleRate;
            double r = Math.Exp(-6.907755279 / (SampleRate * Math.Max(0.001, t60Seconds)));
            _a1 = 2.0 * r * Math.Cos(w0);
            _a2 = r * r;
            _g = 1.0 - r;
            _x1 = _x2 = _y1 = _y2 = 0;
        }

        public double Process(double x)
        {
            double y = _g * (x - _x2) + _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }
    }

    private struct PinkNoise
    {
        private double _b0, _b1, _b2, _b3, _b4, _b5, _b6;

        public double Next(Random rng)
        {
            double white = rng.NextDouble() * 2.0 - 1.0;
            _b0 = 0.99886 * _b0 + white * 0.0555179;
            _b1 = 0.99332 * _b1 + white * 0.0750759;
            _b2 = 0.96900 * _b2 + white * 0.1538520;
            _b3 = 0.86650 * _b3 + white * 0.3104856;
            _b4 = 0.55000 * _b4 + white * 0.5329522;
            _b5 = -0.7616 * _b5 - white * 0.0168980;
            double pink = _b0 + _b1 + _b2 + _b3 + _b4 + _b5 + _b6 + white * 0.5362;
            _b6 = white * 0.115926;
            return pink * 0.11;
        }
    }

    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2;
        private double _x1, _x2, _y1, _y2;

        public void SetLowPass(double fc, double q = 0.7071)
        {
            double w0 = 2.0 * Math.PI * Math.Clamp(fc, 40.0, SampleRate * 0.45) / SampleRate;
            double cosW = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q);
            double a0 = 1.0 + alpha;
            _b0 = (1.0 - cosW) * 0.5 / a0;
            _b1 = (1.0 - cosW) / a0;
            _b2 = _b0;
            _a1 = (-2.0 * cosW) / a0;
            _a2 = (1.0 - alpha) / a0;
        }

        public void SetHighPass(double fc, double q = 0.7071)
        {
            double w0 = 2.0 * Math.PI * Math.Clamp(fc, 20.0, SampleRate * 0.45) / SampleRate;
            double cosW = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q);
            double a0 = 1.0 + alpha;
            _b0 = (1.0 + cosW) * 0.5 / a0;
            _b1 = -(1.0 + cosW) / a0;
            _b2 = _b0;
            _a1 = (-2.0 * cosW) / a0;
            _a2 = (1.0 - alpha) / a0;
        }

        public void SetBandPass(double fc, double q)
        {
            double w0 = 2.0 * Math.PI * Math.Clamp(fc, 40.0, SampleRate * 0.45) / SampleRate;
            double cosW = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q);
            double a0 = 1.0 + alpha;
            _b0 = alpha / a0;
            _b1 = 0.0;
            _b2 = -alpha / a0;
            _a1 = (-2.0 * cosW) / a0;
            _a2 = (1.0 - alpha) / a0;
        }

        public double Process(double x)
        {
            double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }
    }

    // --- Kalıcı 10 ms Ring-Buffer Mikseri (sıfır boşta CPU, sıfır aygıt uyandırma kaybı) ---

    private sealed class EbruWaveMixer
    {
        private const int BlockSamples = 480; // 10 ms @ 48 kHz
        private const int RingCount = 4;
        private const int MaxVoices = 6;
        private const int IdleWarmMs = 4000;
        private const uint WaveMapper = 0xFFFFFFFF;
        private const uint CallbackEvent = 0x00050000;
        private const uint WhdrDone = 0x00000001;

        private sealed class Voice
        {
            public float[] Samples = Array.Empty<float>();
            public float Gain;
            public int Cursor;
        }

        private readonly object _lock = new();
        private readonly List<Voice> _voices = new(MaxVoices);
        private readonly AutoResetEvent _wakeEvent = new(false);
        private readonly AutoResetEvent _doneEvent = new(false);
        private readonly float[] _mixBuf = new float[BlockSamples];
        private Thread? _thread;
        private volatile bool _stop;
        private long _lastAudioMs;

        public void Enqueue(float[] samples, float gain)
        {
            if (_stop || samples == null || samples.Length == 0 || gain <= 0f) return;
            lock (_lock)
            {
                if (_stop) return;
                EnsureThreadStarted();
                if (_voices.Count >= MaxVoices) _voices.RemoveAt(0);
                _voices.Add(new Voice { Samples = samples, Gain = gain, Cursor = 0 });
                _lastAudioMs = Environment.TickCount64;
            }
            _wakeEvent.Set();
        }

        public void Shutdown()
        {
            Thread? t;
            lock (_lock)
            {
                if (_stop) return;
                _stop = true;
                _voices.Clear();
                t = _thread;
            }
            _wakeEvent.Set();
            _doneEvent.Set();
            if (t != null && t.IsAlive)
            {
                try { t.Join(300); } catch { }
            }
        }

        private void EnsureThreadStarted()
        {
            if (_thread != null) return;
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "EbruWaveMixer",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }

        private void RunLoop()
        {
            while (!_stop)
            {
                bool hasWork;
                lock (_lock) { hasWork = _voices.Count > 0; }
                if (!hasWork)
                {
                    _wakeEvent.WaitOne();
                    if (_stop) break;
                    lock (_lock) { hasWork = _voices.Count > 0; }
                    if (!hasWork) continue;
                }

                StreamUntilIdle();
            }
        }

        private void StreamUntilIdle()
        {
            var fmt = new WaveFormatEx
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = (uint)SampleRate,
                nAvgBytesPerSec = (uint)(SampleRate * 2),
                nBlockAlign = 2,
                wBitsPerSample = 16,
                cbSize = 0
            };

            IntPtr eventHandle = _doneEvent.SafeWaitHandle.DangerousGetHandle();
            if (waveOutOpen(out IntPtr hWaveOut, WaveMapper, ref fmt, eventHandle, IntPtr.Zero, CallbackEvent) != 0 || hWaveOut == IntPtr.Zero)
            {
                lock (_lock) { _voices.Clear(); }
                return;
            }

            var pcmRing = new byte[RingCount][];
            var dataHandles = new GCHandle[RingCount];
            var hdrPtrs = new IntPtr[RingCount];
            var prepared = new bool[RingCount];
            int hdrSize = Marshal.SizeOf<WaveHdr>();

            try
            {
                for (int r = 0; r < RingCount; r++)
                {
                    pcmRing[r] = new byte[BlockSamples * 2];
                    dataHandles[r] = GCHandle.Alloc(pcmRing[r], GCHandleType.Pinned);
                    hdrPtrs[r] = Marshal.AllocHGlobal(hdrSize);
                    var hdr = new WaveHdr
                    {
                        lpData = dataHandles[r].AddrOfPinnedObject(),
                        dwBufferLength = (uint)(BlockSamples * 2),
                        dwBytesRecorded = 0,
                        dwUser = IntPtr.Zero,
                        dwFlags = 0,
                        dwLoops = 0,
                        lpNext = IntPtr.Zero,
                        reserved = IntPtr.Zero
                    };
                    Marshal.StructureToPtr(hdr, hdrPtrs[r], false);
                    if (waveOutPrepareHeader(hWaveOut, hdrPtrs[r], (uint)hdrSize) != 0)
                        return;
                    prepared[r] = true;
                }

                // 2 sessiz 10 ms tamponla DAC/WASAPI koprusunu uyandir; 3. ve 4. tampondan itibaren karistir
                for (int r = 0; r < RingCount; r++)
                {
                    if (r >= 2) FillBlock(pcmRing[r]);
                    else Array.Clear(pcmRing[r], 0, pcmRing[r].Length);

                    if (waveOutWrite(hWaveOut, hdrPtrs[r], (uint)hdrSize) != 0)
                        return;
                }

                while (!_stop)
                {
                    bool submittedAny = false;
                    for (int r = 0; r < RingCount; r++)
                    {
                        var cur = Marshal.PtrToStructure<WaveHdr>(hdrPtrs[r]);
                        if ((cur.dwFlags & WhdrDone) != 0)
                        {
                            FillBlock(pcmRing[r]);
                            cur.dwFlags &= ~WhdrDone;
                            Marshal.StructureToPtr(cur, hdrPtrs[r], false);
                            if (waveOutWrite(hWaveOut, hdrPtrs[r], (uint)hdrSize) != 0)
                                return;
                            submittedAny = true;
                        }
                    }

                    bool shouldSleep = false;
                    lock (_lock)
                    {
                        if (_voices.Count == 0 && Environment.TickCount64 - _lastAudioMs >= IdleWarmMs)
                            shouldSleep = true;
                    }
                    if (shouldSleep) break;

                    if (!submittedAny)
                        _doneEvent.WaitOne(20);
                }
            }
            finally
            {
                try { waveOutReset(hWaveOut); } catch { }
                for (int r = 0; r < RingCount; r++)
                {
                    if (prepared[r])
                    {
                        try { waveOutUnprepareHeader(hWaveOut, hdrPtrs[r], (uint)hdrSize); } catch { }
                    }
                    if (hdrPtrs[r] != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtrs[r]);
                    if (dataHandles[r].IsAllocated) dataHandles[r].Free();
                }
                try { waveOutClose(hWaveOut); } catch { }
            }
        }

        private void FillBlock(byte[] dst)
        {
            Array.Clear(_mixBuf, 0, BlockSamples);
            bool anyMixed = false;

            lock (_lock)
            {
                for (int v = _voices.Count - 1; v >= 0; v--)
                {
                    var voice = _voices[v];
                    int rem = voice.Samples.Length - voice.Cursor;
                    int take = Math.Min(BlockSamples, rem);
                    float gain = voice.Gain;
                    float[] src = voice.Samples;
                    int cur = voice.Cursor;
                    for (int i = 0; i < take; i++)
                        _mixBuf[i] += src[cur + i] * gain;

                    voice.Cursor += take;
                    anyMixed = true;
                    if (voice.Cursor >= voice.Samples.Length)
                        _voices.RemoveAt(v);
                }
                if (anyMixed)
                    _lastAudioMs = Environment.TickCount64;
            }

            if (!anyMixed)
            {
                Array.Clear(dst, 0, dst.Length);
                return;
            }

            for (int i = 0; i < BlockSamples; i++)
            {
                int sample = (int)MathF.Round(_mixBuf[i] * 32760f);
                if (sample > 32760) sample = 32760;
                else if (sample < -32760) sample = -32760;
                dst[i * 2] = (byte)(sample & 0xFF);
                dst[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
}
