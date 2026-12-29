#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad
{
    public sealed class AyarIslemSonucu
    {
        public bool Basarili { get; }
        public string? Hata { get; }
        public string DosyaYolu { get; }
        public IReadOnlyList<string> Uyarilar { get; }
        internal AyarIslemSonucu(bool basarili, string yol, string? hata = null, IEnumerable<string>? uyarilar = null)
        {
            Basarili = basarili; DosyaYolu = yol; Hata = hata;
            Uyarilar = (uyarilar ?? Array.Empty<string>()).ToArray();
        }
    }

    // Change a private copy with GuncelleVeKaydet. Publish only after the file is safely replaced.
    // AktifAyarlar stays source-compatible; direct mutation of the shared view is discouraged.
    public static class AyarlarYoneticisi
    {
        private static readonly object Sync = new object();
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            IncludeFields = true
        };
        private static string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CustomTouchpad", "ayarlar.json");
        private static string[]? _legacyPaths;
        private static JsonVeriModeli _active = new JsonVeriModeli();
        private static JsonVeriModeli? _lastSaved;
        private static string? _diskHash;
        private static string? _lastError;
        private static bool _loaded, _writeBlocked;
        public static JsonVeriModeli AktifAyarlar { get { lock (Sync) return _active; } }
        public static string DosyaYolu { get { lock (Sync) return _path; } }
        public static string? SonHata { get { lock (Sync) return _lastError; } }
        public static bool YazmaEngelli { get { lock (Sync) return _writeBlocked; } }

        // Explicit configuration disables implicit legacy discovery: tests never touch real AppData.
        public static void Yapilandir(string dosyaYolu, params string[] eskiDosyaAdaylari)
        {
            if (string.IsNullOrWhiteSpace(dosyaYolu)) throw new ArgumentException("Ayar dosyası yolu boş olamaz.", nameof(dosyaYolu));
            lock (Sync)
            {
                _path = Path.GetFullPath(dosyaYolu);
                _legacyPaths = (eskiDosyaAdaylari ?? Array.Empty<string>()).Select(Path.GetFullPath).ToArray();
                _active = new JsonVeriModeli(); _lastSaved = null; _diskHash = null;
                _lastError = null; _loaded = false; _writeBlocked = false;
            }
        }

        public static AyarIslemSonucu Yukle()
        {
            lock (Sync)
            {
                try
                {
                    if (Directory.Exists(_path)) return LoadFailure("Ayar dosyası yolunda bir klasör var; hiçbir dosya değiştirilmedi.");
                    if (File.Exists(_path))
                    {
                        byte[] bytes = File.ReadAllBytes(_path);
                        JsonVeriModeli model = ReadValidated(bytes);
                        _active = model; _lastSaved = Clone(model); _diskHash = Hash(bytes);
                        _loaded = true; _writeBlocked = false; _lastError = null;
                        return new AyarIslemSonucu(true, _path);
                    }
                    string[] candidates = (_legacyPaths ?? DiscoverLegacyPaths()).Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(p => !string.Equals(Path.GetFullPath(p), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToArray();
                    var warnings = new List<string>();
                    JsonVeriModeli candidate = new JsonVeriModeli();
                    if (candidates.Length > 0)
                    {
                        candidate = ReadValidated(File.ReadAllBytes(candidates[0]));
                        warnings.Add("Eski ayarlar içe aktarıldı; kaynak dosya korundu: " + candidates[0]);
                        if (candidates.Length > 1) warnings.Add("Birden fazla eski ayar dosyası bulundu. Diğer kaynaklar da korunuyor: " + string.Join(", ", candidates.Skip(1)));
                    }
                    _diskHash = null; _loaded = true; _writeBlocked = false;
                    AyarIslemSonucu result = WriteCandidate(candidate, warnings);
                    if (!result.Basarili) { _loaded = false; _writeBlocked = true; }
                    return result;
                }
                catch (Exception ex) when (ExpectedFailure(ex))
                { return LoadFailure("Ayarlar yüklenemedi. Mevcut dosya korunuyor: " + ex.Message); }
            }
        }

        public static AyarIslemSonucu Kaydet()
        {
            lock (Sync)
            {
                if (!_loaded || _writeBlocked) return Failure(_lastError ?? "Ayarlar başarıyla yüklenmeden kayıt yapılamaz.");
                try
                {
                    AyarIslemSonucu result = WriteCandidate(Clone(_active));
                    if (!result.Basarili && _lastSaved != null) _active = Clone(_lastSaved);
                    return result;
                }
                catch (Exception ex) when (ExpectedFailure(ex))
                {
                    if (_lastSaved != null) _active = Clone(_lastSaved);
                    return Failure("Ayarlar kaydedilemedi: " + ex.Message);
                }
            }
        }

        public static AyarIslemSonucu GuncelleVeKaydet(Action<JsonVeriModeli> guncelle)
        {
            if (guncelle == null) throw new ArgumentNullException(nameof(guncelle));
            lock (Sync)
            {
                if (!_loaded || _writeBlocked) return Failure(_lastError ?? "Ayarlar başarıyla yüklenmeden değişiklik yapılamaz.");
                try
                {
                    JsonVeriModeli candidate = Clone(_active);
                    guncelle(candidate);
                    return WriteCandidate(candidate);
                }
                catch (Exception ex) when (ExpectedFailure(ex))
                { return Failure("Değişiklik kaydedilemedi; önceki ayarlar korunuyor: " + ex.Message); }
            }
        }

        public static JsonVeriModeli KopyaAl() { lock (Sync) return Clone(_active); }

        private static AyarIslemSonucu WriteCandidate(JsonVeriModeli candidate, IEnumerable<string>? warnings = null)
        {
            string? temporary = null;
            try
            {
                Validate(candidate);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(candidate, Options);
                if (Directory.Exists(_path)) return Failure("Ayar dosyası yolunda bir klasör var; önceki ayarlar korunuyor.");
                bool exists = File.Exists(_path);
                if ((exists && (_diskHash == null || Hash(File.ReadAllBytes(_path)) != _diskHash)) || (!exists && _diskHash != null))
                {
                    _writeBlocked = true;
                    return Failure("Ayar dosyası başka bir işlem tarafından değiştirildi veya kaldırıldı. Üzerine yazılmadı; yeniden yükleyin.");
                }
                string directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
                Directory.CreateDirectory(directory);
                temporary = Path.Combine(directory, ".ayarlar-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (exists) File.Replace(temporary, _path, _path + ".bak", true);
                else File.Move(temporary, _path);
                temporary = null;
                _active = candidate; _lastSaved = Clone(candidate); _diskHash = Hash(bytes); _lastError = null;
                return new AyarIslemSonucu(true, _path, uyarilar: warnings);
            }
            catch (Exception ex) when (ExpectedFailure(ex))
            { return Failure("Ayarlar kaydedilemedi; önceki dosya korunuyor: " + ex.Message); }
            finally
            {
                if (temporary != null)
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static JsonVeriModeli ReadValidated(byte[] bytes)
        {
            JsonVeriModeli model = JsonSerializer.Deserialize<JsonVeriModeli>(bytes, Options) ?? throw new InvalidDataException("Ayar dosyası boş bir model içeriyor.");
            Validate(model); return model;
        }
        private static void Validate(JsonVeriModeli model)
        {
            if (model.surum != 1) throw new InvalidDataException("Bu ayar dosyasının sürümü desteklenmiyor; dosya değiştirilmedi.");
            if (model.ozel_sablonlar == null || model.uygulamalar == null) throw new InvalidDataException("Jest ve uygulama listeleri null olamaz.");
            if (!ValidMode(model.sol_kenar_modu) || !ValidMode(model.alt_kenar_modu)) throw new InvalidDataException("Kenar kontrol modu geçersiz.");
            foreach (var template in model.ozel_sablonlar)
            {
                if (string.IsNullOrWhiteSpace(template.Key)) throw new InvalidDataException("Her jestin adı ve tam 64 noktası olmalı: " + template.Key);
                ValidatePoints(template.Value, template.Key);
            }
            model.jest_profilleri ??= new Dictionary<string, JestProfili>();
            // Şablonu silinmiş veya eski sürümde yeniden eğitilmiş (bayat) profil türetilmiş veridir; atılır, şablon korunur.
            foreach (string stale in model.jest_profilleri.Where(pair => pair.Value == null
                || !model.ozel_sablonlar.TryGetValue(pair.Key, out var current) || !SamePoints(pair.Value.sablon, current)).Select(pair => pair.Key).ToList())
                model.jest_profilleri.Remove(stale);
            foreach (var profile in model.jest_profilleri)
            {
                if (profile.Value.ornekler == null || profile.Value.ornekler.Count < 1 || profile.Value.ornekler.Count > 3)
                    throw new InvalidDataException("Jest profili 1 ile 3 arasında örnek içermeli: " + profile.Key);
                foreach (var sample in profile.Value.ornekler) ValidatePoints(sample, profile.Key);
            }
            foreach (var app in model.uygulamalar)
            {
                if (string.IsNullOrWhiteSpace(app.Key) || app.Value == null) throw new InvalidDataException("Uygulama adı ve jest listesi geçerli olmalı.");
                foreach (var gesture in app.Value)
                {
                    MakroHedefi target = gesture.Value;
                    if (string.IsNullOrWhiteSpace(gesture.Key) || target == null || target.genel_ayarlar == null || target.infaz_plani == null)
                        throw new InvalidDataException("Makro ayarları eksik: " + app.Key + "/" + gesture.Key);
                    if (target.genel_ayarlar.pencere_odak_gecikmesi_ms < 0) throw new InvalidDataException("Odak gecikmesi negatif olamaz.");
                    foreach (InfazPlani step in target.infaz_plani)
                    {
                        if (step == null || string.IsNullOrWhiteSpace(step.tip) || step.tus == null || step.adim_gecikmesi_ms < 0 || (step.tus_dizisi != null && step.tus_dizisi.Any(t => t == null)))
                            throw new InvalidDataException("Makro adımı geçersiz: " + app.Key + "/" + gesture.Key);
                    }
                }
            }
        }
        private static void ValidatePoints(List<PointF2D>? points, string name)
        {
            if (points == null || points.Count != 64) throw new InvalidDataException("Her jestin adı ve tam 64 noktası olmalı: " + name);
            double length = 0;
            for (int i = 0; i < points.Count; i++)
            {
                PointF2D point = points[i];
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) throw new InvalidDataException("Jest koordinatları sonlu olmalı: " + name);
                if (i > 0)
                {
                    double dx = (double)point.X - points[i - 1].X, dy = (double)point.Y - points[i - 1].Y;
                    length += Math.Sqrt(dx * dx + dy * dy);
                }
            }
            if (length <= 0) throw new InvalidDataException("Hareketsiz jest şablonu kullanılamaz: " + name);
        }
        private static bool SamePoints(List<PointF2D>? first, List<PointF2D>? second)
        {
            if (first == null || second == null || first.Count != second.Count) return false;
            for (int i = 0; i < first.Count; i++)
                if (first[i].X != second[i].X || first[i].Y != second[i].Y || first[i].ID != second[i].ID) return false;
            return true;
        }
        private static bool ValidMode(string? value) => value == "Volume" || value == "Brightness" || value == "CustomMacro";
        private static JsonVeriModeli Clone(JsonVeriModeli value) => JsonSerializer.Deserialize<JsonVeriModeli>(JsonSerializer.SerializeToUtf8Bytes(value, Options), Options)!;
        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        private static bool ExpectedFailure(Exception ex) => ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException || ex is System.Security.SecurityException;
        private static AyarIslemSonucu LoadFailure(string error) { _loaded = false; _writeBlocked = true; return Failure(error); }
        private static AyarIslemSonucu Failure(string error) { _lastError = error; return new AyarIslemSonucu(false, _path, error); }
        private static string[] DiscoverLegacyPaths()
        {
            var paths = new List<string> { Path.Combine(AppContext.BaseDirectory, "ayarlar.json"), Path.Combine(Environment.CurrentDirectory, "ayarlar.json") };
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "N.csproj")))
                { paths.Add(Path.Combine(directory.FullName, "ayarlar.json")); break; }
            }
            return paths.ToArray();
        }
    }

    // Ek, isteğe bağlı jest bilgisi. Eski sürümler bu alanı JsonExtensionData ile korur ama güncellemez;
    // bu yüzden profil yalnız `sablon` alanı ozel_sablonlar'daki şablonla birebir aynıysa geçerlidir.
    public class JestProfili
    {
        public bool yon_duyarli { get; set; }
        public List<PointF2D>? sablon { get; set; }
        public List<List<PointF2D>> ornekler { get; set; } = new List<List<PointF2D>>();
        [JsonExtensionData] public Dictionary<string, JsonElement>? ek_alanlar { get; set; }
    }

    public partial class JsonVeriModeli
    {
        public int surum { get; set; } = 1;
        public Dictionary<string, List<PointF2D>> ozel_sablonlar { get; set; } = new Dictionary<string, List<PointF2D>>();
        public Dictionary<string, JestProfili> jest_profilleri { get; set; } = new Dictionary<string, JestProfili>();
        public Dictionary<string, Dictionary<string, MakroHedefi>> uygulamalar { get; set; } = new Dictionary<string, Dictionary<string, MakroHedefi>>();
        public bool bloke_jestleri { get; set; } = true;
        public bool imlec_yakalama { get; set; } = true;
        // Touchpad'in fiziksel tıkları Windows'a gitmez, yalnız makroya bağlanır (TouchpadClickGuard; varsayılan kapalı).
        public bool tik_engelleme { get; set; }
        public bool tepsiye_kucult { get; set; } = true;
        public string baslangic_modu { get; set; } = "Tani";   // "Tani" veya "Duraklatildi"; Etkin otomatik seçilemez
        public string tema { get; set; } = "Koyu";              // "Koyu", "Acik", "Sistem"
        public bool oyun_korumasi { get; set; } = true;   // tam ekran oyun / hile koruması varken makro gönderilmez
        public bool pano_onizleme { get; set; } = true;   // pano kaplamasında yuva içerik önizlemesi
        public bool ses_yayin { get; set; }               // sesler VB-Cable üzerinden karşı tarafa da gider (mikrofonla karışık)
        public bool ses_oyunlarda { get; set; }           // oyun korumasında yalnız ses makroları çalışır; diğerleri yine durur
        public string sol_kenar_modu { get; set; } = "Volume";
        public string alt_kenar_modu { get; set; } = "Brightness";
        [JsonExtensionData] public Dictionary<string, JsonElement>? ek_alanlar { get; set; }
    }
    public class MakroHedefi
    {
        public GenelAyarlar genel_ayarlar { get; set; } = new GenelAyarlar();
        public List<InfazPlani> infaz_plani { get; set; } = new List<InfazPlani>();
        [JsonExtensionData] public Dictionary<string, JsonElement>? ek_alanlar { get; set; }
    }
    public class GenelAyarlar
    {
        public bool one_getir { get; set; } = true;
        public bool islem_bitince_arkaya_gom { get; set; } = false;
        public int pencere_odak_gecikmesi_ms { get; set; } = 50;
        public bool aktif_mi { get; set; } = true;
        [JsonExtensionData] public Dictionary<string, JsonElement>? ek_alanlar { get; set; }
    }
    public class InfazPlani
    {
        public string tip { get; set; } = "kisayol";
        public string tus { get; set; } = "";
        public int oncelik { get; set; } = 1;
        public string[]? tus_dizisi { get; set; }
        public int adim_gecikmesi_ms { get; set; } = 0;
        [JsonExtensionData] public Dictionary<string, JsonElement>? ek_alanlar { get; set; }
    }
}
