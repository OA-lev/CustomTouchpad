#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

/// <summary>
/// Kayıtlı uygulama çubuğu / kaydırıcı hedeflerini diske atomik olarak yazar ve okur.
/// </summary>
public sealed class SliderTargetStore
{
    private static readonly object FileGate = new();
    private string? _lastError;

    public string? LastError { get { lock (FileGate) return _lastError; } }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class StoreDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public List<SliderTargetSpec> Sliders { get; set; } = new();
    }

    public string RootDirectory { get; }
    private string FilePath => Path.Combine(RootDirectory, "sliders.json");

    internal static Func<SliderTargetStore> StoreFactory { get; set; } =
        () => new SliderTargetStore(DefaultRootForSettings(AyarlarYoneticisi.DosyaYolu));

    public static SliderTargetStore DefaultStore() => StoreFactory();

    public SliderTargetStore(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Çubuk depo dizini boş olamaz.", nameof(rootDirectory));
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public static string DefaultRootForSettings(string settingsFilePath)
    {
        if (string.IsNullOrWhiteSpace(settingsFilePath))
            throw new ArgumentException("Ayarlar dosya yolu boş olamaz.", nameof(settingsFilePath));
        string full = Path.GetFullPath(settingsFilePath);
        string dir = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
        return Path.Combine(dir, "cubuklar");
    }

    public static string AllocateId() => "cubuk-" + Guid.NewGuid().ToString("N")[..12];

    public IReadOnlyList<SliderTargetSpec> List()
    {
        lock (FileGate)
        {
            return LoadDocument(throwOnError: false).Sliders
                .OrderByDescending(s => s.UpdatedAtUtc)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public SliderTargetSpec? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string trimmed = id.Trim();
        lock (FileGate)
        {
            return LoadDocument(throwOnError: false).Sliders.FirstOrDefault(s =>
                string.Equals(s.Id, trimmed, StringComparison.Ordinal));
        }
    }

    public SliderTargetSpec Save(SliderTargetSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(spec.Id))
            throw new ArgumentException("Çubuk kimliği boş olamaz.", nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.Name))
            throw new ArgumentException("Çubuk adı boş olamaz.", nameof(spec));

        lock (FileGate)
        {
            var doc = LoadDocument(throwOnError: true);
            var now = DateTime.UtcNow;
            var normalized = spec with
            {
                Id = spec.Id.Trim(),
                Name = spec.Name.Trim(),
                ProcessName = (spec.ProcessName ?? "").Trim(),
                CreatedAtUtc = spec.CreatedAtUtc == default ? now : spec.CreatedAtUtc,
                UpdatedAtUtc = now
            };

            int idx = doc.Sliders.FindIndex(s => string.Equals(s.Id, normalized.Id, StringComparison.Ordinal));
            if (idx >= 0)
                doc.Sliders[idx] = normalized;
            else
                doc.Sliders.Add(normalized);

            SaveDocument(doc);
            _lastError = null;
            return normalized;
        }
    }

    public bool Delete(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim();
        lock (FileGate)
        {
            var doc = LoadDocument(throwOnError: true);
            int removed = doc.Sliders.RemoveAll(s => string.Equals(s.Id, trimmed, StringComparison.Ordinal));
            if (removed == 0) return false;
            SaveDocument(doc);
            _lastError = null;
            return true;
        }
    }

    public SliderTargetSpec? UpdateWriteHealth(string id, bool verified, bool broken)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string trimmed = id.Trim();
        lock (FileGate)
        {
            StoreDocument doc;
            try
            {
                doc = LoadDocument(throwOnError: true);
            }
            catch (IOException)
            {
                return null;
            }
            int idx = doc.Sliders.FindIndex(s => string.Equals(s.Id, trimmed, StringComparison.Ordinal));
            if (idx < 0) return null;
            var current = doc.Sliders[idx];
            var updated = current with
            {
                UiaWriteVerified = verified,
                UiaWriteBroken = broken,
                UpdatedAtUtc = DateTime.UtcNow
            };
            doc.Sliders[idx] = updated;
            SaveDocument(doc);
            _lastError = null;
            return updated;
        }
    }

    public SliderTargetSpec? FindBestForProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        string norm = NormalizeProcessName(processName);
        if (norm.Length == 0) return null;

        lock (FileGate)
        {
            return LoadDocument(throwOnError: false).Sliders
                .Where(s => string.Equals(NormalizeProcessName(s.ProcessName), norm, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.UpdatedAtUtc)
                .FirstOrDefault();
        }
    }

    internal static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim();
        try
        {
            trimmed = Path.GetFileNameWithoutExtension(trimmed);
        }
        catch
        {
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[..^4];
        }
        return trimmed.Trim();
    }

    private StoreDocument LoadDocument(bool throwOnError)
    {
        if (!File.Exists(FilePath))
        {
            _lastError = null;
            return new StoreDocument();
        }
        try
        {
            string json = File.ReadAllText(FilePath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<StoreDocument>(json, JsonOptions);
            if (doc == null)
                throw new InvalidDataException("Çubuk dosyası boş veya geçersiz.");
            _lastError = null;
            return doc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            _lastError = "Çubuk dosyası okunamadı; veri kaybını önlemek için üzerine yazılmadı: " + ex.Message;
            MacroTrace.Warn("slider", "slider.store-load-error", _lastError, error: ex);
            if (throwOnError)
                throw new IOException(_lastError, ex);
            return new StoreDocument();
        }
    }

    private void SaveDocument(StoreDocument doc)
    {
        Directory.CreateDirectory(RootDirectory);
        string tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
