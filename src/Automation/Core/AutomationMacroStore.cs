using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using E = CustomTouchpad.Electron;

namespace CustomTouchpad;

// Electron has its own strict document. v2 removes Trigger; v1 is accepted only at the migration boundary.
public sealed class AutomationMacroStore
{
    private sealed class Document
    {
        [JsonRequired] public int Version { get; set; } = 2;
        [JsonRequired] public AutomationTechnology Technology { get; set; } = AutomationTechnology.Electron;
        [JsonRequired] public List<AutomationMacroDefinition> Macros { get; set; } = new();
    }
    private static readonly JsonSerializerOptions Json = new() {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly object _sync = new();
    private readonly AutomationTechnology _technology;
    private List<AutomationMacroDefinition> _definitions = new();
    private string? _hash;
    public string Path { get; }
    public IReadOnlyDictionary<string, string> LegacyTriggers { get; private set; } = new Dictionary<string, string>();
    internal bool LegacyMigrationConfirmed { get; set; }
    public string? Error { get; private set; }
    public IReadOnlyList<AutomationMacroDefinition> Definitions { get { lock (_sync) return _definitions.Select(CopyWithInherited).ToArray(); } }
    private static AutomationMacroDefinition CopyWithInherited(AutomationMacroDefinition d)
    {
        var copy = AutomationMapping.Copy(d);
        if (d.InheritedVariables != null) copy.InheritedVariables = new HashSet<string>(d.InheritedVariables, StringComparer.Ordinal);
        return copy;
    }
    public AutomationTechnology Technology => _technology;
    public AutomationMacroStore(string path, AutomationTechnology technology = AutomationTechnology.Electron)
    {
        _technology = technology;
        Path = System.IO.Path.GetFullPath(path);
        try {
            if (!File.Exists(Path)) return;
            var bytes = Read(Path);
            var document = JsonSerializer.Deserialize<Document>(MacroFormat.Read(bytes, 2, out var triggers, true), Json) ?? throw new InvalidDataException($"Boş {_technology} profili.");
            if (document.Version is not (1 or 2) || document.Technology != _technology || document.Macros == null)
                throw new InvalidDataException($"{_technology} şema sürümü veya teknoloji etiketi desteklenmiyor.");
            ValidateAll(document.Macros); _definitions = document.Macros; LegacyTriggers = triggers; _hash = Hash(bytes);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or E.MotorException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) {
            Error = $"{_technology} makroları okunamadı; dosyanın üzerine yazılmayacak: " + ex.Message;
        }
    }
    public void Save(AutomationMacroDefinition definition)
    {
        var copy = AutomationMapping.Copy(definition);
        lock (_sync) Write(_definitions.Where(d => d.Id != copy.Id).Select(AutomationMapping.Copy).Append(copy).ToList());
    }
    public void Delete(string id)
    {
        lock (_sync) Write(_definitions.Where(d => d.Id != id).Select(AutomationMapping.Copy).ToList());
    }
    private void Write(List<AutomationMacroDefinition> next)
    {
        if (Error != null) throw new InvalidOperationException(Error);
        if (LegacyTriggers.Count > 0 && !LegacyMigrationConfirmed)
            throw new InvalidOperationException("Eski tetikleyiciler henüz profil bağına göçmedi; makro kaydı/silme engellendi, kaynak korundu.");
        ValidateAll(next);
        string directory = System.IO.Path.GetDirectoryName(Path)!; Directory.CreateDirectory(directory);
        using var writerLock = new FileStream(Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        bool exists = File.Exists(Path);
        void CheckUnchanged() {
            if (File.Exists(Path) != exists || exists && Hash(Read(Path)) != _hash)
                throw new IOException($"{_technology} profili başka bir işlemde değişti; üzerine yazılmadı.");
        }
        if (exists != (_hash != null)) throw new IOException($"{_technology} profili dışarıdan değişti.");
        CheckUnchanged();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document { Technology = _technology, Macros = next }, Json);
        if (bytes.Length > 2_000_000) throw new InvalidDataException($"{_technology} profili 2 MB sınırını aşıyor.");
        string temp = System.IO.Path.Combine(directory, $".{_technology.ToString().ToLowerInvariant()}-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            CheckUnchanged();
            if (exists) AtomicFile.Replace(temp, Path); else File.Move(temp, Path);
            _definitions = next; _hash = Hash(bytes);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private void ValidateAll(List<AutomationMacroDefinition> definitions)
    {
        if (definitions.Count > 200) throw new InvalidDataException($"En çok 200 {_technology} makrosu saklanabilir.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions) {
            if (definition?.Target == null) throw new InvalidDataException("Teknoloji etiketli hedef eksik.");
            if (definition.Target.Technology != _technology) throw new InvalidDataException($"Bu dosya yalnız {_technology} makroları içindir.");
            if (!ids.Add(definition.Id)) throw new InvalidDataException("Yinelenen makro kimliği veya jest.");
        }
        var byId = definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var hasExternalCaller = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions) {
            if (definition.Steps == null) continue;
            foreach (var step in definition.Steps) {
                if (step == null || step.Skip || step.Kind != WindowsStepKind.SystemCommand) continue;
                if (!SystemCommandCall.TryParse(step.Text, out var call, out _) || call.Id != "macro.run") continue;
                string calleeId = call.Args.GetValueOrDefault("macroId", "");
                if (!string.IsNullOrEmpty(calleeId) && calleeId != definition.Id && byId.ContainsKey(calleeId))
                    hasExternalCaller.Add(calleeId);
            }
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var inheritedIntersection = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void ValidatePath(AutomationMacroDefinition current, HashSet<string> inherited, List<string> callChain) {
            visited.Add(current.Id);
            try {
                Validate(current, inherited);
            }
            catch (InvalidDataException ex) {
                string prefix = callChain.Count > 1
                    ? $"'{string.Join(" → ", callChain)}' çağrı yolunda '{current.Name}' ({current.Id}) doğrulanamadı: "
                    : $"'{current.Name}' ({current.Id}) doğrulanamadı: ";
                throw new InvalidDataException(prefix + ex.Message, ex);
            }
            if (callChain.Count > 1) {
                if (!inheritedIntersection.TryGetValue(current.Id, out var set))
                    inheritedIntersection[current.Id] = new HashSet<string>(inherited, StringComparer.Ordinal);
                else
                    set.IntersectWith(inherited);
            }
            if (callChain.Count >= 4) return;
            foreach (var (calleeId, availAtCall) in CollectMacroRunCallSites(current, inherited)) {
                if (!byId.TryGetValue(calleeId, out var callee) || callChain.Contains(calleeId)) continue;
                callChain.Add(calleeId);
                ValidatePath(callee, availAtCall, callChain);
                callChain.RemoveAt(callChain.Count - 1);
            }
        }
        foreach (var definition in definitions) {
            if (hasExternalCaller.Contains(definition.Id)) continue;
            ValidatePath(definition, new HashSet<string>(StringComparer.Ordinal), new List<string> { definition.Id });
        }
        foreach (var definition in definitions) {
            if (visited.Contains(definition.Id)) continue;
            ValidatePath(definition, new HashSet<string>(StringComparer.Ordinal), new List<string> { definition.Id });
        }
        foreach (var definition in definitions) {
            definition.InheritedVariables = inheritedIntersection.TryGetValue(definition.Id, out var inherited) && inherited.Count > 0
                ? new HashSet<string>(inherited, StringComparer.Ordinal)
                : null;
        }
    }
    private static List<(string CalleeId, HashSet<string> Available)> CollectMacroRunCallSites(AutomationMacroDefinition caller, IReadOnlySet<string> initialInherited)
    {
        var callSites = new List<(string CalleeId, HashSet<string> Available)>();
        if (caller.Steps == null) return callSites;
        var available = new HashSet<string>(initialInherited, StringComparer.Ordinal);
        var scopeStack = new Stack<(WindowsStepKind Kind, HashSet<string> Parent, bool IsWhile)>();
        foreach (var step in caller.Steps) {
            if (step == null) continue;
            bool isWhileBegin = MacroBlock6C.IsWhileBegin(step);
            bool isWhileEnd = MacroBlock6C.IsWhileEnd(step);
            if (step.Kind == WindowsStepKind.Else && scopeStack.Count > 0 && scopeStack.Peek().Kind == WindowsStepKind.IfBegin) {
                available = new HashSet<string>(scopeStack.Peek().Parent, StringComparer.Ordinal);
                continue;
            }
            if ((step.Kind is WindowsStepKind.EndIf or WindowsStepKind.LoopEnd or WindowsStepKind.TimeLimitEnd || isWhileEnd) && scopeStack.Count > 0) {
                available = scopeStack.Pop().Parent;
                continue;
            }
            if (!step.Skip && step.Kind == WindowsStepKind.SystemCommand && SystemCommandCall.TryParse(step.Text, out var call, out _) && call.Id == "macro.run") {
                string calleeId = call.Args.GetValueOrDefault("macroId", "");
                if (!string.IsNullOrEmpty(calleeId))
                    callSites.Add((calleeId, new HashSet<string>(available, StringComparer.Ordinal)));
            }
            if (step.Kind is WindowsStepKind.IfBegin or WindowsStepKind.LoopBegin or WindowsStepKind.TimeLimitBegin || isWhileBegin) {
                var pushKind = isWhileBegin ? WindowsStepKind.LoopBegin : step.Kind;
                scopeStack.Push((pushKind, step.Kind == WindowsStepKind.TimeLimitBegin && !step.Skip ? available : new HashSet<string>(available, StringComparer.Ordinal), isWhileBegin));
            }
            if (step.Kind == WindowsStepKind.LoopBegin) { available.Add("sıra"); available.Add(MacroFlow.ItemName(step.Output)); }
            if (isWhileBegin) available.Add("sıra");
            if (!step.Skip && !string.IsNullOrEmpty(step.Output)) {
                available.Add(step.Output);
                if (MacroBlock5.ExtraOutput(step) is { } sec) available.Add(sec);
                if (MacroBlock4B.IsPageInfo(step)) available.Add(MacroBlock4B.AddressName(step.Output));
            }
            if (!step.Skip && MacroBlock5.DefinedName(step) is { } definedName) available.Add(definedName);
        }
        return callSites;
    }
    public static void Validate(AutomationMacroDefinition d, IEnumerable<string>? inheritedValues = null)
    {
        if (d?.Target == null || !Enum.IsDefined(d.Target.Technology)) throw new InvalidDataException("Teknoloji etiketli hedef eksik.");
        if (d.Target.Technology != AutomationTechnology.Windows && d.Steps?.Any(s => s?.NewWindow != null || s?.WindowSection == true || s?.WindowBinding != null || s?.Kind == WindowsStepKind.WaitForNewWindow) == true)
            throw new InvalidDataException("Yeni pencere geçişi yalnız Windows makrolarında kullanılabilir.");
        foreach (var step in d.Steps ?? new())
            if (step != null && step.Kind != WindowsStepKind.SystemCommand) StepRepetition.Validate(step.Kind, step.Repeatable, step.Repeat, step.Text);
        if (d.Steps != null && MacroFlow.Error(d.Steps, inheritedValues ?? d.InheritedVariables) is { } valueError) throw new InvalidDataException(valueError);
        WindowsScopeRules.Validate(d.WindowScope, d.ExtraWindows);
        if (d.Target.Technology != AutomationTechnology.Windows && (d.WindowScope != WindowsWindowScope.OnlyListed || d.ExtraWindows.Count != 0))
            throw new InvalidDataException("Pencere kapsamı yalnız Windows makrolarında kullanılabilir.");
        WindowsLaunchOptions.Validate(d.LaunchArguments, d.LaunchTimeoutMs);
        if (d.Target.Technology != AutomationTechnology.Windows && (d.LaunchIfNotRunning || d.LaunchArguments.Length != 0 || d.LaunchTimeoutMs != 15000))
            throw new InvalidDataException("Uygulama başlatma yalnız Windows makrolarında kullanılabilir.");
        ExecutionPolicies.Validate(d.ExecutionPolicy, d.Steps?.Select(s => s == null ? WindowsStepKind.Unsupported : s.Kind));
        if (d.BringToFrontBeforeRun && d.ExecutionPolicy != ExecutionPolicy.ForegroundAllowedExplicitly)
            throw new InvalidDataException("Öne getirme kutusu açıkken ön plan politikası izinli olmalı.");
        if (d.Target.Technology == AutomationTechnology.Electron && d.BringToFrontBeforeRun)
            throw new InvalidDataException("Electron makrolarında öne getirme henüz desteklenmiyor.");
        if (d.Target.Technology == AutomationTechnology.Windows) {
            if (d.Steps == null || d.Steps.Any(s => s == null || s.After != null || s.Kind is WindowsStepKind.AcceptDialog or WindowsStepKind.DismissDialog)) throw new InvalidDataException("Windows adımları geçersiz.");
            WindowsMacroStore.Validate(AutomationMapping.ToWindows(d)); return;
        }
        if (d.Target.Technology == AutomationTechnology.System) {
            if (d.Target.Windows != null || d.Target.Electron != null) throw new InvalidDataException("Sistem hedef gövdesi geçersiz.");
            if (d.BringToFrontBeforeRun) throw new InvalidDataException("Sistem makrolarında öne getirme yoktur.");
            if (d.ExecutionPolicy != ExecutionPolicy.ForegroundForbidden) throw new InvalidDataException("Sistem makrolarında ön plan politikası yasaklı olmalıdır.");
            if (!Text(d.Id, 80) || string.IsNullOrWhiteSpace(d.Id) || !Text(d.Name, 120) || string.IsNullOrWhiteSpace(d.Name)
                || d.Steps == null || d.Steps.Count is < 1 or > 64) throw new InvalidDataException("Sistem makrosu geçersiz.");
            foreach (var s in d.Steps) {
                if (s == null || s.Element != null || s.After != null) throw new InvalidDataException("Sistem adımı veya seçicisi geçersiz.");
                if (s.Kind != WindowsStepKind.SystemCommand && s.Kind != WindowsStepKind.Delay && !MacroFlow.Marker(s.Kind)) throw new InvalidDataException("Sistem makrolarında yalnız Sistem Komutu, Bekleme veya akış adımları kullanılabilir.");
                if (s.TimeoutMs is < 100 or > 30000 || !Text(s.Text, 65536)) throw new InvalidDataException("Sistem adımı parametreleri geçersiz.");
                if (s.Kind == WindowsStepKind.Delay) {
                    if (!MacroDelay.IsValidDefinition(s.Text))
                        throw new InvalidDataException("Bekleme süresi geçersiz.");
                }
                else if (s.Kind == WindowsStepKind.SystemCommand) {
                    if (!SystemCommandCall.TryParse(s.Text, out _, out string err))
                        throw new InvalidDataException("Sistem komutu JSON biçimi geçersiz: " + err);
                }
                else if (s.Kind == WindowsStepKind.IfBegin) {
                    var cond = MacroCondition.Parse(s.Text);
                    if (cond.kind is "elementVisible" or "elementEnabled")
                        throw new InvalidDataException("Sistem makrolarında öğe görünürlük koşulu kullanılamaz.");
                }
            }
            return;
        }
        bool Text(string? s, int max) => s != null && s.Length <= max && !s.Contains('\0');
        if (!Text(d.Id, 80) || string.IsNullOrWhiteSpace(d.Id) || !Text(d.Name, 120) || string.IsNullOrWhiteSpace(d.Name)
            || d.Steps == null || d.Steps.Count is < 1 or > 64) throw new InvalidDataException("Electron makrosu geçersiz.");
        var t = d.Target.Electron;
        if (d.Target.Windows != null || t?.Process == null || t.Process.ProcessId <= 0 || t.Process.StartTimeUtcTicks <= 0
            || !Text(t.Process.ExecutablePath, 4096) || !System.IO.Path.IsPathFullyQualified(t.Process.ExecutablePath)
            || t.Page == null || !Text(t.Page.TargetId, 1024) || string.IsNullOrWhiteSpace(t.Page.TargetId)
            || !Text(t.Page.Origin, 4096) || string.IsNullOrWhiteSpace(t.Page.Origin) || !Text(t.Page.FrameId, 1024) || string.IsNullOrWhiteSpace(t.Page.FrameId)
            || !Text(t.Page.LoaderId, 1024) || string.IsNullOrWhiteSpace(t.Page.LoaderId) || !Text(t.Page.Url, 8192)
            || !Guid.TryParseExact(t.BindingId, "N", out _) || t.Endpoint == null) throw new InvalidDataException("Electron hedef kimliği geçersiz.");
        E.CdpConnection.ValidateLoopback(t.Endpoint, "http");
        if (t.Endpoint.AbsolutePath != "/" || t.Endpoint.Query.Length != 0 || E.BrowserSession.OriginOf(t.Page.Url) != t.Page.Origin)
            throw new InvalidDataException("Electron uç noktası veya sayfa origin bilgisi geçersiz.");
        void Selector(AutomationSelector? selector) {
            var s = selector?.Electron;
            if (selector is not { Technology: AutomationTechnology.Electron, Windows: null } || s == null
                || !Text(s.Css, 1024) || string.IsNullOrWhiteSpace(s.Css) || !Text(s.Role, 64) || !Text(s.Name, 2048)
                || !Text(s.Origin, 4096) || s.Origin != t.Page.Origin || s.Frames == null || s.Frames.Count > 8
                || s.Frames.Any(f => f == null || !Text(f.Css, 1024) || string.IsNullOrWhiteSpace(f.Css) || !Text(f.Origin, 4096) || f.Origin != t.Page.Origin))
                throw new InvalidDataException("Electron seçici gövdesi, origin veya frame yolu geçersiz.");
        }
        int total = 0;
        foreach (var s in d.Steps) {
            if (s == null || !Enum.IsDefined(s.Kind) || s.TimeoutMs is < 100 or > 30000 || !Text(s.Text, 65536)
                || s.AvailableActions == null || s.AvailableActions.Count > 32 || s.AvailableActions.Any(k => !Enum.IsDefined(k))
                || !Text(s.SupportReason, 8192)) throw new InvalidDataException("Electron adımı geçersiz.");
            if (!AutomationMapping.IsPageStep(s.Kind) || s.Element != null) Selector(s.Element);
            if (s.After != null) {
                if (s.Kind != WindowsStepKind.InvokeElement || !Text(s.After.Text, 65536) || s.After.Text.Length == 0) throw new InvalidDataException("Sonuç koşulu geçersiz.");
                Selector(s.After.Element);
            }
            total += s.Text.Length + (s.After?.Text.Length ?? 0);
        }
        if (total > 100_000) throw new InvalidDataException("Electron toplam metin sınırı aşıldı.");
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Read(string path)
    {
        const int maximum = 2_000_000;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > maximum) throw new InvalidDataException("Electron profili çok büyük.");
        using var output = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = file.Read(buffer, 0, Math.Min(buffer.Length, maximum + 1 - (int)output.Length))) > 0) {
            output.Write(buffer, 0, read); if (output.Length > maximum) throw new InvalidDataException("Electron profili okuma sırasında büyüdü.");
        }
        return output.ToArray();
    }
}
