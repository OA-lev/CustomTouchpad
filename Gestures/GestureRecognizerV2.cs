#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

/// <summary>
/// V2 Açık-Küme (Open-Set) Matematiksel Jest Tanıyıcı.
/// Dört katmanlı karar: (1) Ön eleme, (2) Kısıtlı Procrustes + Çok-kanallı bantlı DTW,
/// (3) Çift yönlü 3D Yönelimli Mesafe Alanı (OCM), (4) Sentetik 3-shot kalibrasyon + T-Norm Z_OOD + konformal veto.
/// </summary>
public sealed class GestureRecognizerV2
{
    public const float MaxPosErrorHardCap = 0.92f;
    public const float MaxConformalNonconformity = 3.8f;
    public const float MinZoodScore = 1.75f;
    public const float MaxRivalRatio = 0.88f;

    public static GestureRecognizerV2 Empty { get; } = new(Array.Empty<CompiledGestureClass>());

    private sealed class CompiledSample
    {
        public required GestureDescriptor Descriptor { get; init; }
        public required OrientedChamferField Field { get; init; }
    }

    private sealed class CompiledGestureClass
    {
        public required string Name { get; init; }
        public required CompiledSample[] Samples { get; init; }
        public float TauComposite { get; init; }
        public float MeanMu { get; init; }
        public float MeanSigma { get; init; }
        public float TailMu { get; init; }
        public float TailSigma { get; init; }
        public float OhMu { get; init; }
        public float OhSigma { get; init; }
        public bool[] ExcludedImpostors { get; init; } = Array.Empty<bool>();
    }

    private readonly record struct SampleEval(
        CompiledGestureClass ClassRef,
        CompiledSample SampleRef,
        DtwAlignmentResult Dtw,
        float Ocm,
        float Oh,
        float DeltaK,
        float DeltaLevy,
        float Composite);

    private readonly CompiledGestureClass[] _classes;

    private GestureRecognizerV2(CompiledGestureClass[] classes)
    {
        _classes = classes;
    }

    public int ClassCount => _classes.Length;

    public static GestureRecognizerV2 Compile(IReadOnlyList<GestureTemplate>? templates)
    {
        if (templates == null || templates.Count == 0)
            return Empty;

        var grouped = new Dictionary<string, List<CompiledSample>>(StringComparer.Ordinal);
        foreach (var t in templates)
        {
            if (t == null || string.IsNullOrWhiteSpace(t.Name) || !Dollar1.IsValidTemplate(t.Points))
                continue;

            if (!GestureDescriptor.TryExtract(t.Points, trimHooks: false, out var desc, out _))
                continue;

            if (!grouped.TryGetValue(t.Name, out var list))
            {
                list = new List<CompiledSample>(3);
                grouped[t.Name] = list;
            }
            list.Add(new CompiledSample
            {
                Descriptor = desc,
                Field = OrientedChamferField.Build(desc)
            });
        }

        if (grouped.Count == 0)
            return Empty;

        // Adım 1: Her sınıf için kinematik sentetik pertürbasyon ve Ampirik Bayes kalibrasyonu
        var prelim = new List<CompiledGestureClass>(grouped.Count);
        var impostors = UniversalImpostorPool.Entries;

        foreach (var kv in grouped.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var samples = kv.Value.ToArray();
            var compiled = CalibrateClass(kv.Key, samples, impostors);
            prelim.Add(compiled);
        }

        // Adım 2: En yakın rakip sınıf mesafesine göre TauComposite üst tıraşlama
        var finalClasses = new CompiledGestureClass[prelim.Count];
        for (int i = 0; i < prelim.Count; i++)
        {
            var cls = prelim[i];
            float bestRival = float.PositiveInfinity;

            for (int j = 0; j < prelim.Count; j++)
            {
                if (i == j) continue;
                var other = prelim[j];
                if (other.Samples[0].Descriptor.StrokeCount != cls.Samples[0].Descriptor.StrokeCount)
                    continue;

                for (int a = 0; a < cls.Samples.Length; a++)
                {
                    for (int b = 0; b < other.Samples.Length; b++)
                    {
                        var sa = cls.Samples[a];
                        var sb = other.Samples[b];
                        var dtw = GestureDtw.Align(sa.Descriptor, sb.Descriptor, refineAngle: true);
                        var (ocm, _) = OrientedChamferField.ComputeBidirectional(
                            sa.Descriptor, sa.Field, sb.Descriptor, sb.Field, dtw.OptimalAngleRad);
                        float dk = MathF.Abs(sa.Descriptor.MaxSharpness - sb.Descriptor.MaxSharpness);
                        float dl = MathF.Abs(sa.Descriptor.LevyArea - sb.Descriptor.LevyArea);
                        float sVal = ComputeComposite(dtw.MeanCost, dtw.TailCostP90, ocm, dk, dl);
                        if (sVal < bestRival) bestRival = sVal;
                    }
                }
            }

            float shavedTau = cls.TauComposite;
            if (float.IsFinite(bestRival))
            {
                float muComposite = ComputeComposite(cls.MeanMu, cls.TailMu, cls.MeanMu * 0.9f, 0.08f, 0.12f);
                float rivalCap = 0.58f * bestRival + 0.42f * muComposite;
                if (rivalCap < shavedTau)
                    shavedTau = MathF.Max(0.18f, rivalCap);
            }

            finalClasses[i] = new CompiledGestureClass
            {
                Name = cls.Name,
                Samples = cls.Samples,
                TauComposite = shavedTau,
                MeanMu = cls.MeanMu,
                MeanSigma = cls.MeanSigma,
                TailMu = cls.TailMu,
                TailSigma = cls.TailSigma,
                OhMu = cls.OhMu,
                OhSigma = cls.OhSigma,
                ExcludedImpostors = cls.ExcludedImpostors
            };
        }

        return new GestureRecognizerV2(finalClasses);
    }

    public GestureRecognitionResult Recognize(IReadOnlyList<PointF2D>? rawPoints, int strictnessPercent = GestureStrictnessPolicy.DefaultPercent)
    {
        if (rawPoints == null || rawPoints.Count < 3)
            return new GestureRecognitionResult(Dollar1.NoMatch, 0f, 0f, false, "Geçersiz çizim.");

        if (_classes.Length == 0)
            return new GestureRecognitionResult(Dollar1.NoMatch, 0f, 0f, false, "Kayıtlı jest şablonu yok.");

        // Aşama 0: Ön işleme + uç çengel budama + diferansiyel geometri
        if (!GestureDescriptor.TryExtract(rawPoints, trimHooks: true, out var query, out string err))
            return new GestureRecognitionResult(Dollar1.NoMatch, 0f, 0f, false, string.IsNullOrWhiteSpace(err) ? "Geçersiz çizim." : err);

        // Aşama 1: Yumuşak yapısal ön eleme (çizgi sayısı + yol karmaşıklığı oranı)
        var dtwPass1 = new List<(CompiledGestureClass Cls, CompiledSample Sample, DtwAlignmentResult Dtw)>(_classes.Length * 3);
        for (int c = 0; c < _classes.Length; c++)
        {
            var cls = _classes[c];
            for (int s = 0; s < cls.Samples.Length; s++)
            {
                var sample = cls.Samples[s];
                if (sample.Descriptor.StrokeCount != query.StrokeCount)
                    continue;

                float ratio = query.ComplexityRatio / MathF.Max(0.25f, sample.Descriptor.ComplexityRatio);
                if (ratio < 0.55f || ratio > 1.82f)
                    continue;

                var dtw = GestureDtw.Align(query, sample.Descriptor, refineAngle: false);
                if (float.IsFinite(dtw.MeanCost))
                    dtwPass1.Add((cls, sample, dtw));
            }
        }

        if (dtwPass1.Count == 0)
            return new GestureRecognitionResult(Dollar1.NoMatch, 0f, 0f, false, "Şeklin yapısı hiçbir kayıtlı jeste uymuyor.");

        // Top-8 aday için ikinci tur açı rafinmanı
        dtwPass1.Sort((a, b) =>
        {
            float sa = 0.58f * a.Dtw.MeanCost + 0.42f * a.Dtw.TailCostP90;
            float sb = 0.58f * b.Dtw.MeanCost + 0.42f * b.Dtw.TailCostP90;
            return sa.CompareTo(sb);
        });

        int refineLimit = Math.Min(8, dtwPass1.Count);
        var refined = new List<(CompiledGestureClass Cls, CompiledSample Sample, DtwAlignmentResult Dtw)>(refineLimit);
        for (int i = 0; i < refineLimit; i++)
        {
            var item = dtwPass1[i];
            var rDtw = GestureDtw.Align(query, item.Sample.Descriptor, refineAngle: true);
            refined.Add((item.Cls, item.Sample, rDtw));
        }

        refined.Sort((a, b) =>
        {
            float sa = 0.58f * a.Dtw.MeanCost + 0.42f * a.Dtw.TailCostP90;
            float sb = 0.58f * b.Dtw.MeanCost + 0.42f * b.Dtw.TailCostP90;
            return sa.CompareTo(sb);
        });

        // Aşama 3: Sorgu 3D yönelimli mesafe alanını 1 kez kur ve Top-6 adayda çift yönlü doğrulama yap
        var queryField = OrientedChamferField.Build(query);
        int ocmLimit = Math.Min(6, refined.Count);
        var bestByClass = new Dictionary<string, SampleEval>(StringComparer.Ordinal);

        for (int i = 0; i < ocmLimit; i++)
        {
            var (cls, sample, dtw) = refined[i];
            var (ocm, oh) = OrientedChamferField.ComputeBidirectional(
                query, queryField, sample.Descriptor, sample.Field, dtw.OptimalAngleRad);
            float dk = MathF.Abs(query.MaxSharpness - sample.Descriptor.MaxSharpness);
            float dl = MathF.Abs(query.LevyArea - sample.Descriptor.LevyArea);
            float comp = ComputeComposite(dtw.MeanCost, dtw.TailCostP90, ocm, dk, dl);

            var eval = new SampleEval(cls, sample, dtw, ocm, oh, dk, dl, comp);
            if (!bestByClass.TryGetValue(cls.Name, out var prev) || comp < prev.Composite)
                bestByClass[cls.Name] = eval;
        }

        var ranked = bestByClass.Values.OrderBy(e => e.Composite).ToArray();
        if (ranked.Length == 0)
            return new GestureRecognitionResult(Dollar1.NoMatch, 0f, 0f, false, "Uygun jest adayı bulunamadı.");

        var best = ranked[0];
        int pct = Math.Clamp(strictnessPercent, GestureStrictnessPolicy.MinPercent, GestureStrictnessPolicy.MaxPercent);
        float t = (pct - GestureStrictnessPolicy.DefaultPercent) / 10f;
        float tauScale = t >= 0f ? 1f - 0.22f * t : 1f - 0.24f * t;
        float posCap = t >= 0f ? MaxPosErrorHardCap - 0.20f * t : MaxPosErrorHardCap - 0.16f * t;
        float zoodMin = MinZoodScore + 0.30f * t;
        float rivalRatio = t >= 0f ? MaxRivalRatio - 0.13f * t : MaxRivalRatio - 0.08f * t;

        float bestDisplay = ToDisplayScore(best.Composite, best.ClassRef.TauComposite);
        float secondDisplay = ranked.Length > 1
            ? ToDisplayScore(ranked[1].Composite, ranked[1].ClassRef.TauComposite)
            : 0f;

        // Aşama 4: Çok-kapılı açık-küme (OOD) kararı
        if (best.Composite > best.ClassRef.TauComposite * tauScale)
            return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, false, "Şekil yeterince benzemiyor.");

        if (best.Dtw.MaxPosError > posCap)
            return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, false, "Şeklin bir bölümü şablondan fazla sapıyor.");

        float zMean = (best.Dtw.MeanCost - best.ClassRef.MeanMu) / best.ClassRef.MeanSigma;
        float zTail = (best.Dtw.TailCostP90 - best.ClassRef.TailMu) / best.ClassRef.TailSigma;
        float zOh = (best.Oh - best.ClassRef.OhMu) / best.ClassRef.OhSigma;
        float conformalA = MathF.Max(zMean, MathF.Max(zTail, zOh));
        if (conformalA > MaxConformalNonconformity)
            return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, false, "Kuyruk veya kaplama sapması yüksek; karalama olarak reddedildi.");

        float zOod = UniversalImpostorPool.ComputeTNormZ(
            query, queryField, best.Ocm, best.ClassRef.ExcludedImpostors, query.StrokeCount);
        if (zOod < zoodMin)
            return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, false, "Çizim genel şekil havuzundan yeterince ayrışmıyor.");

        if (ranked.Length >= 2)
        {
            float secondComp = ranked[1].Composite;
            if (secondComp > 1e-5f && best.Composite / secondComp > rivalRatio)
                return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, false, "Şekil belirsiz: iki farklı jest birbirine çok yakın.");
        }

        return new GestureRecognitionResult(best.ClassRef.Name, bestDisplay, secondDisplay, true, "Şekil eşleşti.");
    }

    private static CompiledGestureClass CalibrateClass(
        string name,
        CompiledSample[] samples,
        IReadOnlyList<UniversalImpostorPool.ImpostorEntry> impostors)
    {
        const int SyntheticCount = 24;
        var synComp = new List<float>(SyntheticCount);
        var synMean = new List<float>(SyntheticCount);
        var synTail = new List<float>(SyntheticCount);
        var synOh = new List<float>(SyntheticCount);
        var synOcm = new List<float>(SyntheticCount);

        uint seed = (uint)(0x9E3779B9u ^ name.GetHashCode(StringComparison.Ordinal));
        for (int k = 0; k < SyntheticCount; k++)
        {
            var baseSample = samples[k % samples.Length];
            var perturbedDesc = CreateSyntheticPerturbation(baseSample.Descriptor, ref seed);
            var perturbedField = OrientedChamferField.Build(perturbedDesc);

            float bestComp = float.PositiveInfinity;
            float bestM = 0f, bestT = 0f, bestOh = 0f, bestOcm = 0f;

            for (int s = 0; s < samples.Length; s++)
            {
                var refSample = samples[s];
                var dtw = GestureDtw.Align(perturbedDesc, refSample.Descriptor, refineAngle: true);
                var (ocm, oh) = OrientedChamferField.ComputeBidirectional(
                    perturbedDesc, perturbedField, refSample.Descriptor, refSample.Field, dtw.OptimalAngleRad);
                float dk = MathF.Abs(perturbedDesc.MaxSharpness - refSample.Descriptor.MaxSharpness);
                float dl = MathF.Abs(perturbedDesc.LevyArea - refSample.Descriptor.LevyArea);
                float comp = ComputeComposite(dtw.MeanCost, dtw.TailCostP90, ocm, dk, dl);

                if (comp < bestComp)
                {
                    bestComp = comp;
                    bestM = dtw.MeanCost;
                    bestT = dtw.TailCostP90;
                    bestOh = oh;
                    bestOcm = ocm;
                }
            }

            synComp.Add(bestComp);
            synMean.Add(bestM);
            synTail.Add(bestT);
            synOh.Add(bestOh);
            synOcm.Add(bestOcm);
        }

        float sSyn = Percentile(synComp, 0.95f);
        float sObs = sSyn;
        if (samples.Length >= 2)
        {
            float maxPair = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                for (int j = i + 1; j < samples.Length; j++)
                {
                    var dtw = GestureDtw.Align(samples[i].Descriptor, samples[j].Descriptor, refineAngle: true);
                    var (ocm, _) = OrientedChamferField.ComputeBidirectional(
                        samples[i].Descriptor, samples[i].Field, samples[j].Descriptor, samples[j].Field, dtw.OptimalAngleRad);
                    float dk = MathF.Abs(samples[i].Descriptor.MaxSharpness - samples[j].Descriptor.MaxSharpness);
                    float dl = MathF.Abs(samples[i].Descriptor.LevyArea - samples[j].Descriptor.LevyArea);
                    float comp = ComputeComposite(dtw.MeanCost, dtw.TailCostP90, ocm, dk, dl);
                    if (comp > maxPair) maxPair = comp;
                }
            }
            sObs = maxPair;
        }

        // Ampirik Bayes büzüştürme: prior s0=0.25, v0=2, vsyn=5, vobs=3
        const float s0 = 0.25f;
        float tauIntra = MathF.Sqrt((2f * s0 * s0 + 5f * sSyn * sSyn + 3f * sObs * sObs) / 10f);
        float tauComposite = Math.Clamp(1.24f * tauIntra, 0.20f, 0.42f);

        var (meanMu, meanSig) = MeanStd(synMean, minStd: 0.055f);
        var (tailMu, tailSig) = MeanStd(synTail, minStd: 0.11f);
        var (ohMu, ohSig) = MeanStd(synOh, minStd: 0.10f);
        float ocmP95 = MathF.Max(0.20f, Percentile(synOcm, 0.95f));

        // Bu sınıfa çok benzeyen evrensel sahtekarları T-Norm arka planından hariç tut
        var excluded = new bool[impostors.Count];
        float exclLimit = 1.35f * ocmP95;
        int excludedCount = 0;
        for (int i = 0; i < impostors.Count; i++)
        {
            var imp = impostors[i];
            if (imp.Descriptor.StrokeCount != samples[0].Descriptor.StrokeCount)
                continue;

            float bestImpOcm = float.PositiveInfinity;
            for (int s = 0; s < samples.Length; s++)
            {
                float angle = GestureDtw.ComputeBoundedProcrustesAngle(imp.Descriptor, samples[s].Descriptor);
                var (ocm, _) = OrientedChamferField.ComputeBidirectional(
                    imp.Descriptor, imp.Field, samples[s].Descriptor, samples[s].Field, angle);
                if (ocm < bestImpOcm) bestImpOcm = ocm;
            }
            if (bestImpOcm < exclLimit)
            {
                excluded[i] = true;
                excludedCount++;
            }
        }

        // Emniyet: havuzun aşırı daralmaması için en az 20 sahtekarı açık bırak
        if (impostors.Count - excludedCount < 20)
            Array.Fill(excluded, false);

        return new CompiledGestureClass
        {
            Name = name,
            Samples = samples,
            TauComposite = tauComposite,
            MeanMu = meanMu,
            MeanSigma = meanSig,
            TailMu = tailMu,
            TailSigma = tailSig,
            OhMu = ohMu,
            OhSigma = ohSig,
            ExcludedImpostors = excluded
        };
    }

    private static GestureDescriptor CreateSyntheticPerturbation(GestureDescriptor src, ref uint seed)
    {
        float warpA = NextRange(ref seed, -0.14f, 0.14f);
        float warpB = NextRange(ref seed, -0.06f, 0.06f);
        float angle = NextRange(ref seed, -18f, 18f) * MathF.PI / 180f;
        float sx = NextRange(ref seed, 0.88f, 1.12f);
        float sy = NextRange(ref seed, 0.88f, 1.12f);
        float dx1 = NextRange(ref seed, -0.045f, 0.045f);
        float dy1 = NextRange(ref seed, -0.045f, 0.045f);
        float dx2 = NextRange(ref seed, -0.035f, 0.035f);
        float dy2 = NextRange(ref seed, -0.035f, 0.035f);
        float trimStart = NextRange(ref seed, 0f, 0.03f);
        float trimEnd = NextRange(ref seed, 0f, 0.03f);

        float cos = MathF.Cos(angle);
        float sin = MathF.Sin(angle);

        var pts = new List<PointF2D>(GestureDescriptor.NumPoints);
        for (int s = 0; s < src.StrokeCount; s++)
        {
            (int start, int count) = src.Strokes[s];
            for (int k = 0; k < count; k++)
            {
                float u = (float)k / Math.Max(1, count - 1);
                // %3 uç kırpma + düzgün zaman bükülmesi
                float trimmed = trimStart + u * (1f - trimStart - trimEnd);
                float gamma = Math.Clamp(
                    trimmed + warpA * MathF.Sin(MathF.PI * trimmed) + warpB * MathF.Sin(2f * MathF.PI * trimmed),
                    0f, 1f);

                float fIdx = gamma * (count - 1);
                int i0 = Math.Clamp((int)MathF.Floor(fIdx), 0, count - 1);
                int i1 = Math.Clamp(i0 + 1, 0, count - 1);
                float frac = fIdx - i0;

                float px = src.X[start + i0] + (src.X[start + i1] - src.X[start + i0]) * frac;
                float py = src.Y[start + i0] + (src.Y[start + i1] - src.Y[start + i0]) * frac;

                // Düşük frekanslı yumuşak el titremesi + hafif anizotropik ölçek + bilek eğimi
                px += dx1 * MathF.Sin(MathF.PI * u) + dx2 * MathF.Sin(2f * MathF.PI * u);
                py += dy1 * MathF.Sin(MathF.PI * u) + dy2 * MathF.Sin(2f * MathF.PI * u);

                px *= sx;
                py *= sy;

                float rx = px * cos - py * sin;
                float ry = px * sin + py * cos;
                pts.Add(new PointF2D(rx, ry, s));
            }
        }

        return GestureDescriptor.TryExtract(pts, trimHooks: false, out var perturbed, out _)
            ? perturbed
            : src;
    }

    private static float ComputeComposite(float dMean, float dTail, float dOcm, float deltaK, float deltaLevy)
        => 0.35f * dMean + 0.25f * dTail + 0.25f * dOcm + 0.10f * deltaK + 0.05f * deltaLevy;

    private static float ToDisplayScore(float composite, float tau)
    {
        float denom = MathF.Max(0.45f, tau * 1.45f);
        return Math.Clamp(1f - composite / denom, 0f, 1f);
    }

    private static float Percentile(List<float> values, float q)
    {
        var copy = values.OrderBy(v => v).ToArray();
        int idx = Math.Clamp((int)MathF.Floor(q * (copy.Length - 1)), 0, copy.Length - 1);
        return copy[idx];
    }

    private static (float Mu, float Sigma) MeanStd(List<float> values, float minStd)
    {
        double sum = 0;
        for (int i = 0; i < values.Count; i++) sum += values[i];
        double mu = sum / Math.Max(1, values.Count);
        double varSum = 0;
        for (int i = 0; i < values.Count; i++)
        {
            double diff = values[i] - mu;
            varSum += diff * diff;
        }
        float sigma = MathF.Max(minStd, (float)Math.Sqrt(varSum / Math.Max(1, values.Count)));
        return ((float)mu, sigma);
    }

    private static float NextRange(ref uint state, float min, float max)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        float u = (state & 0xFFFF) / 65535f;
        return min + u * (max - min);
    }
}
