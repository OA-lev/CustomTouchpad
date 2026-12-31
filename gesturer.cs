#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad
{
    public static class SablonUretici
    {
        // A consistency guard, not a measured confidence/probability.
        public const float MinimumSampleSimilarity = 0.75f;
        // Overlap cutoff aligned with the recognition acceptance threshold (0.70); not a probability.
        public const float CakismaEsigi = 0.80f;
        public static string SonHata { get; private set; } = string.Empty;

        public static bool UcCizimiBirlestirVeKaydet(string yeniJestAdi, List<List<PointF2D>>? ucCizim, bool yonDuyarli = false)
            => UcCizimiBirlestirVeKaydet(yeniJestAdi, ucCizim, out _, yonDuyarli);

        public static bool UcCizimiBirlestirVeKaydet(string yeniJestAdi, List<List<PointF2D>>? ucCizim, out string hata, bool yonDuyarli = false)
        {
            if (!TryCreateTemplate(yeniJestAdi, ucCizim, out var template, out var normalizeOrnekler, out hata, yonDuyarli))
            {
                SonHata = hata;
                return false;
            }
            var sonuc = AyarlarYoneticisi.GuncelleVeKaydet(model =>
            {
                model.ozel_sablonlar[template.Name] = new List<PointF2D>(template.Points);
                model.jest_profilleri ??= new Dictionary<string, JestProfili>();
                model.jest_profilleri[template.Name] = new JestProfili
                {
                    yon_duyarli = yonDuyarli,
                    // Profile stays valid only while it matches this template; retraining on an older version invalidates it.
                    sablon = new List<PointF2D>(template.Points),
                    ornekler = normalizeOrnekler.Select(ornek => new List<PointF2D>(ornek)).ToList()
                };
            });
            hata = sonuc.Basarili ? string.Empty : (sonuc.Hata ?? "Could not save gesture template.");
            SonHata = hata;
            return sonuc.Basarili;
        }

        // Pure training: validate/preview samples without touching shared state or files.
        public static bool TryCreateTemplate(string? name, List<List<PointF2D>>? samples,
            out GestureTemplate template, out string hata, bool yonDuyarli = false)
            => TryCreateTemplate(name, samples, out template, out _, out hata, yonDuyarli);

        public static bool TryCreateTemplate(string? name, List<List<PointF2D>>? samples,
            out GestureTemplate template, out List<List<PointF2D>> normalizeOrnekler, out string hata,
            bool yonDuyarli = false)
        {
            template = new GestureTemplate(string.Empty, null);
            normalizeOrnekler = new List<List<PointF2D>>();
            hata = string.Empty;
            if (string.IsNullOrWhiteSpace(name)) { hata = "Gesture name cannot be empty."; return false; }
            if (samples == null || samples.Count != 3) { hata = "Exactly three drawings are required to train a gesture."; return false; }
            var normalized = new List<List<PointF2D>>(3);
            for (int i = 0; i < samples.Count; i++)
            {
                if (!Dollar1.TryNormalize(samples[i], yonDuyarli, out var points, out var sampleError))
                {
                    hata = $"Drawing #{i + 1} is invalid: {sampleError}";
                    return false;
                }
                normalized.Add(points);
            }
            for (int i = 0; i < normalized.Count; i++)
                for (int j = i + 1; j < normalized.Count; j++)
                    if (Dollar1.CompareNormalized(normalized[i], normalized[j], yonDuyarli) < MinimumSampleSimilarity)
                    {
                        hata = $"Drawings #{i + 1} and #{j + 1} do not match closely enough. Draw the shape with the same starting point and direction.";
                        return false;
                    }
            var averaged = new List<PointF2D>(Dollar1.NumPoints);
            for (int i = 0; i < Dollar1.NumPoints; i++)
            {
                double x = 0, y = 0;
                foreach (var points in normalized) { x += points[i].X; y += points[i].Y; }
                averaged.Add(new PointF2D((float)(x / 3), (float)(y / 3), normalized[0][i].ID));
            }
            if (!Dollar1.TryNormalize(averaged, yonDuyarli, out var result, out hata)) return false;
            template = new GestureTemplate(name.Trim(), result, true, yonDuyarli);
            normalizeOrnekler = normalized.Select(points => new List<PointF2D>(points)).ToList();
            return true;
        }

        // Overlap is checked both ways: new raw drawings against existing templates, and existing templates against new ones.
        // A direction-insensitive new gesture can also match a direction-sensitive existing gesture; one direction misses this.
        // The reverse direction feeds the existing template's normalized points; this is approximate for direction-insensitive old templates.
        public static bool EnYakinCakismayiBul(
            IReadOnlyList<List<PointF2D>>? hamOrnekler,
            IReadOnlyList<GestureTemplate>? yeniSablonlar,
            IReadOnlyList<GestureTemplate>? mevcutSablonlar,
            string? yeniAd,
            out string cakisanAd,
            out float benzerlik)
        {
            cakisanAd = string.Empty;
            benzerlik = 0f;
            if (mevcutSablonlar == null || mevcutSablonlar.Count == 0) return false;
            var kalanlar = mevcutSablonlar.Where(sablon => sablon != null &&
                (yeniAd == null || !StringComparer.OrdinalIgnoreCase.Equals(sablon.Name, yeniAd))).ToList();
            if (kalanlar.Count == 0) return false;

            bool gecerliSonucVar = false;
            string enYakinAd = string.Empty;
            float enYuksekPuan = 0f;
            void Degerlendir(string ad, float puan)
            {
                if (string.IsNullOrWhiteSpace(ad) || ad == Dollar1.NoMatch) return;
                if (!gecerliSonucVar || puan > enYuksekPuan) { enYuksekPuan = puan; enYakinAd = ad; gecerliSonucVar = true; }
            }

            if (hamOrnekler != null)
                foreach (var ornek in hamOrnekler)
                {
                    if (ornek == null) continue;
                    var sonuc = Dollar1.RecognizeDetailed(ornek, kalanlar, 0f);
                    Degerlendir(sonuc.Name, sonuc.Score);
                }
            if (yeniSablonlar != null && yeniSablonlar.Count > 0)
            {
                var yeniler = yeniSablonlar.Where(sablon => sablon != null).ToList();
                foreach (var mevcut in kalanlar)
                {
                    if (!Dollar1.IsValidTemplate(mevcut.Points)) continue;
                    var sonuc = Dollar1.RecognizeDetailed(new List<PointF2D>(mevcut.Points), yeniler, 0f);
                    if (sonuc.Name != Dollar1.NoMatch) Degerlendir(mevcut.Name, sonuc.Score);
                }
            }
            if (!gecerliSonucVar) return false;
            cakisanAd = enYakinAd;
            benzerlik = enYuksekPuan;
            return benzerlik >= CakismaEsigi;
        }
    }
}
