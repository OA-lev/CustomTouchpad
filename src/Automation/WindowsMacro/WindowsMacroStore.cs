using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

public sealed class WindowsMacroStore
{
    private sealed class StoreDocument
    {
        public int Version { get; set; } = 3;
        public List<WindowsMacroDefinition> Macros { get; set; } = new();
    }
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly object _sync = new();
    private List<WindowsMacroDefinition> _definitions = new();
    private string? _hash;
    private string? _error;
    public string Path { get; }
    public IReadOnlyDictionary<string, string> LegacyTriggers { get; private set; } = new Dictionary<string, string>();
    internal bool LegacyMigrationConfirmed { get; set; }
    public string? Error { get { lock (_sync) return _error; } }
    public IReadOnlyList<WindowsMacroDefinition> Definitions
    { get { lock (_sync) return _definitions.Select(Clone).ToArray(); } }

    public WindowsMacroStore(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        try
        {
            if (!File.Exists(Path)) return;
            var bytes = ReadProfileBytes(Path);
            if (bytes.Length > 2_000_000) throw new InvalidDataException("Windows makro dosyası çok büyük.");
            var data = JsonSerializer.Deserialize<StoreDocument>(MacroFormat.Read(bytes, 3, out var triggers), Json) ?? throw new InvalidDataException("Boş makro dosyası.");
            // v1 = no hosted content (read as HostedContent=null, ContentScope=Host). v2 only when a macro uses it.
            if (data.Version is not (1 or 2 or 3 or 4 or 5) || data.Macros == null) throw new InvalidDataException("Windows makro dosyasının sürümü desteklenmiyor.");
            if (data.Version < 5 && data.Macros.Any(m => m.Steps?.Any(s => s.WindowSection) == true))
                throw new InvalidDataException("Uygulama bölümleri sürüm 5 gerektirir.");
            if (data.Version < 4 && data.Macros.Any(m => m.Steps?.Any(s => s.NewWindow != null || s.WindowBinding != null || s.Kind == WindowsStepKind.WaitForNewWindow) == true))
                throw new InvalidDataException("Pencere geçişleri sürüm 4 gerektirir.");
            if (data.Version == 1 && data.Macros.Any(UsesHostedContent)) throw new InvalidDataException("Sürüm 1 dosyasında gömülü içerik kaydı olamaz.");
            ValidateAll(data.Macros);
            _definitions = data.Macros; LegacyTriggers = triggers; _hash = Hash(bytes);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { _error = "Windows makroları okunamadı; dosyanın üzerine yazılmayacak: " + ex.Message; }
    }

    public void Save(WindowsMacroDefinition definition)
    {
        Validate(definition); var copy = Clone(definition);
        lock (_sync)
        {
            var next = _definitions.Where(item => item.Id != copy.Id).Select(Clone).ToList();
            next.Add(copy); Write(next);
        }
    }

    public WindowsMacroDefinition? Find(string id)
    {
        lock (_sync) return _definitions.SingleOrDefault(m => m.Id == id) is { } value ? Clone(value) : null;
    }

    internal WindowsMacroDefinition SaveEdited(WindowsMacroDefinition draft, WindowsMacroDefinition? baseline)
    {
        lock (_sync) {
            var merged = WindowsMacroMerge.Merge(baseline, _definitions.SingleOrDefault(m => m.Id == draft.Id), draft);
            Save(merged); return Clone(merged);
        }
    }

    internal void UpdateRescue(WindowsMacroDefinition expected, WindowsExtraWindow? extra, bool suppress = false, WindowsWindowTarget? selected = null)
    {
        lock (_sync) {
            var current = _definitions.SingleOrDefault(m => m.Id == expected.Id);
            if (current == null || !JsonSerializer.SerializeToUtf8Bytes(current).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected)))
                throw new IOException("Makro soru açıkken değişti veya silindi; eski kopya kaydedilmedi.");
            var copy = Clone(current);
            if (extra != null) {
                copy.ExtraWindows.Add(AutomationMapping.Copy(extra));
                if (selected != null) copy.Target = WindowsPackageIdentity.Migrate(copy.Target, selected);
            }
            if (suppress) copy.SuppressWindowRescue = true;
            Save(copy);
        }
    }

    public void Delete(string id)
    { lock (_sync) Write(_definitions.Where(item => item.Id != id).Select(Clone).ToList()); }

    private void Write(List<WindowsMacroDefinition> next)
    {
        if (_error != null) throw new InvalidOperationException(_error);
        if (LegacyTriggers.Count > 0 && !LegacyMigrationConfirmed)
            throw new InvalidOperationException("Eski tetikleyiciler henüz profil bağına göçmedi; makro kaydı/silme engellendi, kaynak korundu.");
        ValidateAll(next);
        if (Directory.Exists(Path)) throw new IOException("Makro dosyası yolunda bir klasör var.");
        string directory = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(directory);
        // Every editor instance holds this cooperative lock through checking and replacement.
        using var writerLock = new FileStream(Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        bool exists = File.Exists(Path);
        if (exists != (_hash != null) || exists && Hash(ReadProfileBytes(Path)) != _hash)
            throw new IOException("Windows makro dosyası başka bir işlemde değişti. Üzerine yazılmadı; ekranı yeniden açın.");
        // v3 removes Trigger and persists the explicit execution policy; v1/v2 remain read-only migration inputs.
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new StoreDocument { Version = 5, Macros = next }, Json);
        if (bytes.Length > 2_000_000) throw new InvalidDataException("Toplam makro dosyası boyut sınırını aşıyor; kayıt değiştirilmedi.");
        string temp = System.IO.Path.Combine(directory, ".windows-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            // Detect edits that arrived while serializing/writing the private candidate.
            if (File.Exists(Path) != exists || exists && Hash(ReadProfileBytes(Path)) != _hash)
                throw new IOException("Windows makro dosyası değişti; kayıt iptal edildi.");
            if (exists) AtomicFile.Replace(temp, Path);
            else File.Move(temp, Path);
            _definitions = next; _hash = Hash(bytes);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void ValidateAll(List<WindowsMacroDefinition> definitions)
    {
        if (definitions.Count > 200) throw new InvalidDataException("En çok 200 Windows makrosu saklanabilir.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            Validate(definition);
            if (!ids.Add(definition.Id)) throw new InvalidDataException("Aynı kimlikte iki makro var.");
        }
    }

    public static void Validate(WindowsMacroDefinition definition)
    {
        if (definition == null || string.IsNullOrWhiteSpace(definition.Id) || definition.Id.Length > 80
            || string.IsNullOrWhiteSpace(definition.Name) || definition.Name.Length > 120
            || !Enum.IsDefined(definition.ExecutionPolicy))
            throw new InvalidDataException("Makro adı veya tetikleyici geçersiz.");
        WindowsScopeRules.Validate(definition.WindowScope, definition.ExtraWindows);
        WindowsLaunchOptions.Validate(definition.LaunchArguments, definition.LaunchTimeoutMs);
        ExecutionPolicies.Validate(definition.ExecutionPolicy, definition.Steps?.Select(s => s == null ? WindowsStepKind.Unsupported : s.Kind));
        if (definition.Steps != null && WindowsWindowFlow.Error(definition.Steps, definition.Target) is { } flowError)
            throw new InvalidDataException(flowError);
        if (definition.BringToFrontBeforeRun && definition.ExecutionPolicy != ExecutionPolicy.ForegroundAllowedExplicitly)
            throw new InvalidDataException("Öne getirme kutusu açıkken ön plan politikası izinli olmalı.");
        var target = definition.Target;
        ValidateWindowTarget(target);
        if (definition.Steps == null || definition.Steps.Count is < 1 or > 64)
            throw new InvalidDataException("Makro 1 ile 64 adım içermeli.");
        var activeTarget = target;
        foreach (var step in definition.Steps)
        {
            if (step?.Kind == WindowsStepKind.WaitForNewWindow) { activeTarget = step.NewWindow!; ValidateWindowTarget(activeTarget); }
            if (step?.Element == null || !Enum.IsDefined(step.Element.ContentScope)) throw new InvalidDataException("Öğe kapsamı geçersiz.");
            if (step.Element.ContentScope == WindowsContentScope.HostedContent && (activeTarget.HostedContent == null || !step.Element.ScopeIsMain))
                throw new InvalidDataException("Gömülü içerik adımı doğrulanmış içerik hedefi olmadan veya açılır pencerede kullanılamaz.");
        }

        if (MacroFlow.Error(definition.Steps.Select(AutomationMapping.Step)) is { } valueError) throw new InvalidDataException(valueError);
        int total = 0;
        foreach (var step in definition.Steps)
        {
            if (step == null || !Enum.IsDefined(step.Kind) || step.Element == null
                || step.Element.RuntimeId == null || step.Element.RuntimeId.Length > 1024
                || step.TimeoutMs is < 100 or > 30000
                || step.AvailableActions == null || step.AvailableActions.Count > 32 || step.AvailableActions.Any(kind => !Enum.IsDefined(kind))
                || !Enum.IsDefined(step.Repeatable) || !Enum.IsDefined(step.Calibration)
                || step.SupportReason == null || step.SupportReason.Length > 8192
                || step.Text == null || step.Text.Length > 16_384 || step.Text.Contains('\0'))
                throw new InvalidDataException("Makro adımı veya seçilen öğe geçersiz.");
            // Unknown/incompatible Method is retained for repair as a draft; StepReady and both runners reject it.
            // Never replace it with Auto while reading or saving.
            if (step.Kind != WindowsStepKind.SystemCommand) StepRepetition.Validate(step.Kind, step.Repeatable, step.Repeat, step.Text);
            ValidateSelector(step.Element);
            if (step.Visual != null || WindowsVisual.Kind(step.Kind)) WindowsVisual.Validate(step.Visual, step.Kind);
            total += step.Text.Length;
        }
        if (total > 100_000) throw new InvalidDataException("Makrodaki toplam metin çok uzun.");
    }

    private static void ValidateWindowTarget(WindowsWindowTarget? target)
    {
        bool Text(string? value, int max) => value != null && value.Length <= max && !value.Contains('\0');
        if (target == null || target.Handle == 0 || target.ProcessId <= 0 || target.ProcessStartTicks <= 0
            || !Text(target.ExecutablePath, 4096) || !System.IO.Path.IsPathFullyQualified(target.ExecutablePath)
            || !Text(target.ClassName, 256) || string.IsNullOrWhiteSpace(target.ClassName)
            || !Text(target.Title, 2048) || !Text(target.FrameworkId, 256))
            throw new InvalidDataException("Önce geçerli bir Windows penceresi seçin.");
        if (target.Aumid != null && !WindowsPackageIdentity.Valid(target.Aumid)) throw new InvalidDataException("Paket AUMID kimliği geçersiz.");
        if (target.HostedContent is { } hosted && (string.IsNullOrWhiteSpace(hosted.ApplicationIdentity)
            || !Text(hosted.ApplicationIdentity, 256) || string.IsNullOrWhiteSpace(hosted.RootClassName) || !Text(hosted.RootClassName, 256)
            || hosted.Handle == 0 || hosted.ProcessId <= 0 || hosted.ProcessStartTicks <= 0
            || !Text(hosted.ExecutablePath, 4096) || !System.IO.Path.IsPathFullyQualified(hosted.ExecutablePath)))
            throw new InvalidDataException("Gömülü uygulama içeriği kaydı geçersiz.");
    }

    internal static void ValidateSelector(WindowsElementSelector selector)
    {
        if (!WindowsSelectorMatching.ValidWebDocument(selector.WebDocument)) throw new InvalidDataException("Web belge parmak izi geçersiz.");
        // Unknown enum values remain repairable drafts, just like unknown Method values.
        if (Enum.IsDefined(selector.NameMatch) && WindowsNameRule.Error(selector) is { } nameError) throw new InvalidDataException(nameError);
        if (selector.NamePattern is { } pattern && (pattern.Length > 2048 || pattern.Any(char.IsControl))) throw new InvalidDataException("Ad deseni geçersiz; denetim karakteri içeremez.");
        bool ValidText(string? text, int maximum) => text != null && text.Length <= maximum && !text.Contains('\0');
        bool Part(WindowsSelectorPart item) => item != null && ValidText(item.AutomationId, 1024)
            && ValidText(item.ControlType, 80) && ValidText(item.ClassName, 256) && ValidText(item.Name, 2048);
        if (!ValidText(selector.RuntimeId, 1024) || !ValidText(selector.AutomationId, 1024)
            || !ValidText(selector.ControlType, 80)
            || !ValidText(selector.ClassName, 256) || !ValidText(selector.Name, 2048)
            || !ValidText(selector.FrameworkId, 256) || !ValidText(selector.ScopeClassName, 256) || !ValidText(selector.ScopeName, 2048)
            || selector.Ancestors == null || selector.Ancestors.Count > 64 || selector.Ancestors.Any(item => !Part(item))
            || selector.SelectedTabs == null || selector.SelectedTabs.Count > 32 || selector.SelectedTabs.Any(item => !Part(item))
            || selector.SelectedTabRuntimeIds == null || selector.SelectedTabRuntimeIds.Count > 32 || selector.SelectedTabRuntimeIds.Any(item => !ValidText(item, 1024)))
            throw new InvalidDataException("Öğe seçicisi veya pencere bağlamı geçersiz.");
        if (selector.Web && (selector.FrameworkId != "Chrome" || selector.Ancestors.Count != 0
            || selector.WebHost != null && (!ValidText(selector.WebHost, 2048)
                || selector.WebHost.Length > 0 && selector.WebHost != WindowsSelectorMatching.WebOrigin(selector.WebHost))
            || selector.WebAnchors != null && (selector.WebAnchors.Count > 4 || selector.WebAnchors.Any(item => !Part(item)
                || item.ControlType == "Document"))
            || selector.ControlType == "Document" && selector.Name.Length != 0))
            throw new InvalidDataException("Web seçicisinin belge kökeni veya anlamlı ataları geçersiz.");
    }

    private static bool UsesHostedContent(WindowsMacroDefinition definition)
        => definition.Target?.HostedContent != null || definition.Steps?.Any(step => step?.Element?.ContentScope == WindowsContentScope.HostedContent) == true;

    internal static WindowsMacroDefinition Clone(WindowsMacroDefinition definition)
    {
        if (definition == null) throw new ArgumentException("Makro eksik.");
        return JsonSerializer.Deserialize<WindowsMacroDefinition>(JsonSerializer.SerializeToUtf8Bytes(definition, Json), Json)!;
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] ReadProfileBytes(string path)
    {
        const int maximum = 2_000_000;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > maximum) throw new InvalidDataException("Windows makro dosyası çok büyük; okunmadı.");
        using var bytes = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            int read = file.Read(buffer, 0, Math.Min(buffer.Length, maximum + 1 - (int)bytes.Length));
            if (read == 0) return bytes.ToArray();
            bytes.Write(buffer, 0, read);
            if (bytes.Length > maximum) throw new InvalidDataException("Windows makro dosyası okuma sırasında büyüdü; işlem durduruldu.");
        }
    }
}
