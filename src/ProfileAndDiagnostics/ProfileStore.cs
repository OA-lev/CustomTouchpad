using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomTouchpad;

// One activation point: only the atomic, complete profile document enables the new dispatch path.
// Migration never rewrites its inputs. .windows/.electron remain independent macro stores.
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions Json = new() {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly object _sync = new();
    private ProfileDocument? _document;
    private string? _hash;
    public string Path { get; }
    public string SettingsPath { get; }
    public string? Error { get; private set; }
    public bool IsActive => _document != null && Error == null;
    public ProfileStore(string settingsPath)
    {
        SettingsPath = System.IO.Path.GetFullPath(settingsPath); Path = SettingsPath + ".profile.json";
        try {
            if (Directory.Exists(Path)) throw new IOException("A folder exists at the profile path.");
            if (!File.Exists(Path)) return;
            var bytes = Read(Path); var doc = JsonSerializer.Deserialize<ProfileDocument>(bytes, Json) ?? throw new InvalidDataException("Profile is empty.");
            ProfileDocument.EnsureDefaults(doc);
            Validate(doc, false); _document = doc; _hash = Hash(bytes);
        }
        catch (Exception ex) { Error = "Could not read profile; it will not be overwritten and the legacy engine is disabled: " + ex.Message; }
    }

    public ProfileDocument Snapshot()
    {
        lock (_sync) {
            if (Error != null) throw new InvalidOperationException(Error);
            if (_document == null) throw new InvalidOperationException("Profile migration did not complete; legacy engine is disabled.");
            CheckUnchanged(); ProfileDocument.EnsureDefaults(_document); return Copy(_document);
        }
    }
    public void Reload()
    {
        lock (_sync) {
            var fresh = new ProfileStore(SettingsPath);
            _document = fresh._document; _hash = fresh._hash; Error = fresh.Error;
        }
    }
    public void Initialize(JsonVeriModeli settings, WindowsMacroService service, Action? beforeCommitForTest = null)
    {
        lock (_sync) {
            if (Error != null) throw new InvalidOperationException(Error);
            if (_document != null) { ProfileDocument.EnsureDefaults(_document); service.ConfirmProfileMigration(_document); return; }
            if (service.LoadError != null) throw new InvalidDataException(service.LoadError);
            string[] paths = { SettingsPath, SettingsPath + ".windows.json", SettingsPath + ".electron.json", SettingsPath + ".system.json" };
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var locks = new List<FileStream>();
            try {
                foreach (string path in paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    locks.Add(new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                var inputs = paths.ToDictionary(p => p, p => File.Exists(p) ? Read(p) : null);
                if (paths.Any(Directory.Exists)) throw new IOException("A folder exists at the migration source path.");
                var windows = new WindowsMacroStore(paths[1]); var electron = new AutomationMacroStore(paths[2]);
                var system = new AutomationMacroStore(paths[3], AutomationTechnology.System);
                if (windows.Error != null || electron.Error != null || system.Error != null) throw new InvalidDataException(windows.Error ?? electron.Error ?? system.Error);
                var actualMacros = windows.Definitions.Select(AutomationMapping.FromWindows).Concat(electron.Definitions).Concat(system.Definitions).ToArray();
                if (JsonSerializer.Serialize(actualMacros) != JsonSerializer.Serialize(service.AutomationDefinitions))
                    throw new IOException("Macro sources changed after loading; migration was not activated. Restart the app.");
                var doc = new ProfileDocument { MigrationComplete = true, Version = 1 };
                ProfileDocument.EnsureDefaults(doc);
                string Id(string key) { string id = StableId(key); doc.MigrationIds.Add(key, id); return id; }
                foreach (string name in settings.ozel_sablonlar.Keys.OrderBy(s => s, StringComparer.Ordinal))
                    doc.Gestures.Add(new(Id("gesture:" + name), name));
                TriggerRef LegacyTrigger(string text, out string reason)
                {
                    var gesture = doc.Gestures.SingleOrDefault(g => g.Name == text)
                        ?? doc.Gestures.Where(g => g.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray() switch { [var only] => only, _ => null };
                    var system = TriggerCompatibility.SystemTrigger(text);
                    // A historical string has no type. Never guess when both interpretations exist.
                    if (gesture != null && system != null) { reason = "Legacy name matches both a gesture and a system trigger; choose the type in Touchpad Map."; return TriggerRef.Gesture(gesture.Id); }
                    if (gesture != null) { reason = ""; return TriggerRef.Gesture(gesture.Id); }
                    if (system != null) { reason = ""; return system; }
                    reason = "Gesture not found; unresolved binding preserved.";
                    string key = "missing-gesture:" + text;
                    if (!doc.MigrationIds.TryGetValue(key, out var id)) id = Id(key);
                    return TriggerRef.Gesture(id);
                }
                foreach (var macro in actualMacros.OrderBy(m => m.Target.Technology).ThenBy(m => m.Id, StringComparer.Ordinal))
                {
                    var kind = MacroKindMapping.KindOf(macro.Target.Technology);
                    string id = Id(MacroKey(kind, macro.Id));
                    doc.Macros.Add(new(id, kind, macro.Id, macro.Name));
                    var triggers = kind == ProfileMacroKind.Windows ? windows.LegacyTriggers : kind == ProfileMacroKind.Electron ? electron.LegacyTriggers : (IReadOnlyDictionary<string, string>)new Dictionary<string, string>();
                    if (!triggers.TryGetValue(macro.Id, out string? text)) continue;
                    var trigger = LegacyTrigger(text, out string reason);
                    doc.Bindings.Add(new() { Id = Id("binding:" + kind + ":" + macro.Id), TriggerRef = trigger, MacroId = id,
                        Enabled = reason.Length == 0, ReviewRequired = reason.Length > 0, ReviewReason = reason, MigrationTrigger = text });
                }
                // Read RAW JSON: every legacy entry, including unknown properties, is kept verbatim as JSON data.
                if (inputs[SettingsPath] is { } settingsBytes)
                {
                    using var source = JsonDocument.Parse(settingsBytes);
                    if (source.RootElement.TryGetProperty("ozel_sablonlar", out var templates)
                        && !templates.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(settings.ozel_sablonlar.Keys.Order()))
                        throw new IOException("Gesture source changed after loading; migration stopped.");
                    if (source.RootElement.TryGetProperty("uygulamalar", out var applications))
                    foreach (var app in applications.EnumerateObject().OrderBy(a => a.Name, StringComparer.Ordinal))
                    foreach (var item in app.Value.EnumerateObject().OrderBy(a => a.Name, StringComparer.Ordinal))
                    {
                        string key = "legacy:" + JsonSerializer.Serialize(new[] { app.Name, item.Name });
                        string id = Id(key);
                        doc.Macros.Add(new(id, ProfileMacroKind.LegacyShortcut, id, app.Name + " • " + item.Name) {
                            LegacyTarget = app.Name, LegacyPayload = item.Value.Clone() });
                        doc.Bindings.Add(new() { Id = Id("binding:" + key), MacroId = id, TriggerRef = LegacyTrigger(item.Name, out _),
                            Enabled = false, ReviewRequired = true, ReviewReason = "Legacy engine: review required; app key is a target, not a condition.", MigrationTrigger = item.Name });
                    }
                }
                foreach (var input in inputs)
                {
                    if (input.Value == null) { doc.Sources.Add(new(input.Key, "ABSENT", "")); continue; }
                    string hash = Hash(input.Value), backup = input.Key + ".profile-source-" + hash + ".bak";
                    if (File.Exists(backup)) { if (Hash(Read(backup)) != hash) throw new IOException("Migration backup has changed; refusing to overwrite."); }
                    else { using var file = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None); file.Write(input.Value); file.Flush(true); }
                    doc.Sources.Add(new(input.Key, hash, backup));
                }
                void VerifySources() {
                    foreach (var input in inputs)
                        if (File.Exists(input.Key) != (input.Value != null) || input.Value != null && Hash(Read(input.Key)) != Hash(input.Value))
                            throw new IOException("Migration source changed; partial profile was not activated.");
                }
                beforeCommitForTest?.Invoke(); VerifySources();
                Write(doc, false, VerifySources); // only now publish the complete logical profile
                service.ConfirmProfileMigration(doc);
            }
            finally { foreach (var item in locks.AsEnumerable().Reverse()) item.Dispose(); }
        }
    }

    public void SaveBinding(BindingDefinition binding)
    {
        Update(doc => {
            doc.Bindings.RemoveAll(b => b.Id == binding.Id);
            if (binding.Enabled && doc.Bindings.Any(b => b.Enabled && b.TriggerRef == binding.TriggerRef
                && b.ContextCondition.Key == binding.ContextCondition.Key && b.Priority == binding.Priority))
                throw new InvalidDataException("Conflict: multiple active bindings cannot share the same trigger, condition, and priority.");
            doc.Bindings.Add(Copy(binding));
        }, false);
    }
    public void DeleteBinding(string id) => Update(doc => doc.Bindings.RemoveAll(b => b.Id == id), false);
    public void RemoveMacroAndBindings(ProfileMacroKind kind, string storeId)
    {
        if (kind == ProfileMacroKind.LegacyShortcut || string.IsNullOrEmpty(storeId)) return;
        lock (_sync) {
            var before = Snapshot(); var next = Copy(before);
            var ids = next.Macros.Where(m => m.Kind == kind && m.StoreId == storeId)
                .Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            if (ids.Count == 0) return;
            next.Bindings.RemoveAll(b => ids.Contains(b.MacroId));
            next.Macros.RemoveAll(m => ids.Contains(m.Id));
            Write(next, false);
        }
    }
    public void SaveClass(ApplicationClass c)
    {
        Update(doc => {
            doc.Classes.RemoveAll(item => item.Id == c.Id);
            doc.Classes.Add(Copy(c));
        }, false);
    }
    public void DeleteClass(string id)
    {
        Update(doc => {
            doc.Classes.RemoveAll(c => c.Id == id);
            doc.Templates.RemoveAll(t => t.ClassId == id);
        }, false);
    }
    public void SaveTemplate(MacroTemplate t)
    {
        Update(doc => {
            doc.Templates.RemoveAll(item => item.Id == t.Id);
            doc.Templates.Add(Copy(t));
        }, false);
    }
    public void DeleteTemplate(string id) => Update(doc => doc.Templates.RemoveAll(t => t.Id == id), false);

    public void SaveMacroGroup(MacroGroup group)
    {
        string cleanName = (group.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanName) || cleanName.Length > 80 || cleanName.Contains('\0'))
            throw new InvalidDataException("Group name must be between 1 and 80 characters.");
        Update(doc => {
            ProfileDocument.EnsureMacroGroupDefaults(doc);
            if (string.Equals(group.Id, MacroGroup.BuiltInControlsId, StringComparison.Ordinal))
                throw new InvalidOperationException("Built-in Controls group cannot be modified.");
            var existing = doc.MacroGroups!.FirstOrDefault(g => string.Equals(g.Id, group.Id, StringComparison.Ordinal));
            if (existing?.Locked == true)
                throw new InvalidOperationException("This group is locked and cannot be modified.");
            if (doc.MacroGroups!.Any(g => g.Id != group.Id && string.Equals(g.Name, cleanName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("A macro group with this name already exists.");
            if (existing != null)
                existing.Name = cleanName;
            else
                doc.MacroGroups!.Add(new MacroGroup { Id = string.IsNullOrWhiteSpace(group.Id) ? Guid.NewGuid().ToString("N") : group.Id, Name = cleanName, Locked = false });
        }, false);
    }

    public void DeleteMacroGroup(string id)
    {
        if (string.Equals(id, MacroGroup.BuiltInControlsId, StringComparison.Ordinal))
            throw new InvalidOperationException("Built-in Controls group cannot be deleted.");
        Update(doc => {
            ProfileDocument.EnsureMacroGroupDefaults(doc);
            var target = doc.MacroGroups!.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            if (target == null) return;
            if (target.Locked)
                throw new InvalidOperationException("This group is locked and cannot be deleted.");
            doc.MacroGroups!.RemoveAll(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            var staleKeys = doc.MacroGroupAssignments!
                .Where(kv => string.Equals(kv.Value, id, StringComparison.Ordinal))
                .Select(kv => kv.Key)
                .ToArray();
            foreach (var k in staleKeys)
                doc.MacroGroupAssignments!.Remove(k);
        }, false);
    }

    public void AssignMacroGroup(string macroId, string groupId)
    {
        if (string.IsNullOrWhiteSpace(macroId))
            throw new InvalidDataException("Macro ID is required.");
        string cleanGroup = (groupId ?? "").Trim();
        Update(doc => {
            ProfileDocument.EnsureMacroGroupDefaults(doc);
            var macro = doc.Macros.FirstOrDefault(m => string.Equals(m.Id, macroId, StringComparison.Ordinal) || string.Equals(m.StoreId, macroId, StringComparison.Ordinal));
            if (macro == null)
                throw new InvalidOperationException("Macro not found.");
            if (WindowsMacroService.IsBuiltInProtected(macro.StoreId))
                throw new InvalidOperationException("Built-in Controls macros cannot be moved.");
            if (cleanGroup.Length > 0)
            {
                if (string.Equals(cleanGroup, MacroGroup.BuiltInControlsId, StringComparison.Ordinal))
                    throw new InvalidOperationException("Custom macros cannot be moved into Built-in Controls.");
                if (!doc.MacroGroups!.Any(g => string.Equals(g.Id, cleanGroup, StringComparison.Ordinal)))
                    throw new InvalidDataException("Selected macro group does not exist.");
            }
            doc.MacroGroupAssignments![macro.Id] = cleanGroup;
        }, false);
    }
    public void SetMacroCondition(string storeOrProfileMacroId, ContextCondition condition, bool applyToExistingBindings = true)
    {
        if (string.IsNullOrWhiteSpace(storeOrProfileMacroId)) return;
        condition ??= new ContextCondition(ContextKind.Global);
        Update(doc => {
            int idx = doc.Macros.FindIndex(m => m.StoreId == storeOrProfileMacroId || m.Id == storeOrProfileMacroId);
            if (idx < 0) return;
            var macro = doc.Macros[idx];
            var normalized = condition.Kind == ContextKind.Global ? null : Copy(condition);
            doc.Macros[idx] = macro with { DefaultCondition = normalized };
            if (applyToExistingBindings)
            {
                for (int i = 0; i < doc.Bindings.Count; i++)
                {
                    if (doc.Bindings[i].MacroId == macro.Id)
                        doc.Bindings[i].ContextCondition = Copy(condition);
                }
            }
        }, false);
    }
    public bool MigrateMacroReference(ProfileMacroKind fromKind, string fromStoreId, ProfileMacroKind toKind, string toStoreId, string newName)
    {
        if (string.IsNullOrWhiteSpace(fromStoreId) || string.IsNullOrWhiteSpace(toStoreId)) return false;
        if (fromKind == toKind && string.Equals(fromStoreId, toStoreId, StringComparison.Ordinal)) return false;
        bool migrated = false;
        Update(doc => {
            ProfileDocument.EnsureMacroGroupDefaults(doc);
            string oldStableId = StableId(MacroKey(fromKind, fromStoreId));
            string newStableId = StableId(MacroKey(toKind, toStoreId));
            int oldIdx = doc.Macros.FindIndex(m => string.Equals(m.Id, oldStableId, StringComparison.Ordinal)
                || (m.Kind == fromKind && string.Equals(m.StoreId, fromStoreId, StringComparison.Ordinal)));
            if (oldIdx < 0) return;
            var oldMacro = doc.Macros[oldIdx];
            int newIdx = doc.Macros.FindIndex(m => string.Equals(m.Id, newStableId, StringComparison.Ordinal)
                || (m.Kind == toKind && string.Equals(m.StoreId, toStoreId, StringComparison.Ordinal)));
            string targetId = newIdx >= 0 ? doc.Macros[newIdx].Id : newStableId;
            if (newIdx < 0)
            {
                doc.Macros.Add(new ProfileMacroReference(newStableId, toKind, toStoreId, newName)
                {
                    DefaultCondition = oldMacro.DefaultCondition != null ? Copy(oldMacro.DefaultCondition) : null
                });
            }
            else
            {
                var existing = doc.Macros[newIdx];
                doc.Macros[newIdx] = existing with
                {
                    Name = newName,
                    DefaultCondition = existing.DefaultCondition ?? (oldMacro.DefaultCondition != null ? Copy(oldMacro.DefaultCondition) : null)
                };
            }
            for (int i = 0; i < doc.Bindings.Count; i++)
            {
                if (string.Equals(doc.Bindings[i].MacroId, oldMacro.Id, StringComparison.Ordinal))
                    doc.Bindings[i].MacroId = targetId;
            }
            if (doc.MacroGroupAssignments != null && doc.MacroGroupAssignments.TryGetValue(oldMacro.Id, out var groupId))
            {
                if (!doc.MacroGroupAssignments.ContainsKey(targetId))
                    doc.MacroGroupAssignments[targetId] = groupId;
                doc.MacroGroupAssignments.Remove(oldMacro.Id);
            }
            if (!string.Equals(oldMacro.Id, targetId, StringComparison.Ordinal))
                doc.Macros.RemoveAll(m => string.Equals(m.Id, oldMacro.Id, StringComparison.Ordinal));
            migrated = true;
        }, false);
        return migrated;
    }
    public void RenameGesture(string id, string newName) => Update(doc => {
        int index = doc.Gestures.FindIndex(g => g.Id == id);
        if (index < 0) throw new InvalidOperationException("Gesture ID not found.");
        doc.Gestures[index] = doc.Gestures[index] with { Name = newName };
    }, false);
    public void Synchronize(JsonVeriModeli settings, IReadOnlyList<AutomationMacroDefinition> macros)
    {
        lock (_sync) {
        var before = Snapshot(); var next = Copy(before);
        foreach (string name in settings.ozel_sablonlar.Keys)
        {
            if (!next.Gestures.Any(g => g.Name == name))
            {
                string id = next.MigrationIds.TryGetValue("missing-gesture:" + name, out var migId)
                    ? migId
                    : Guid.NewGuid().ToString("N");
                next.Gestures.Add(new(id, name));
            }
        }
        var boundGestureIds = next.Bindings
            .Where(b => b.TriggerRef?.Kind == TriggerKind.Gesture && !string.IsNullOrEmpty(b.TriggerRef.GestureId))
            .Select(b => b.TriggerRef.GestureId)
            .ToHashSet(StringComparer.Ordinal);
        next.Gestures.RemoveAll(g => !settings.ozel_sablonlar.ContainsKey(g.Name) && !boundGestureIds.Contains(g.Id));
        var liveMacros = new HashSet<(ProfileMacroKind Kind, string StoreId)>();
        foreach (var macro in macros) {
            var kind = MacroKindMapping.KindOf(macro.Target.Technology);
            liveMacros.Add((kind, macro.Id));
            string key = MacroKey(kind, macro.Id);
            int index = next.Macros.FindIndex(m => m.Kind == kind && m.StoreId == macro.Id);
            if (index < 0) next.Macros.Add(new(StableId(key), kind, macro.Id, macro.Name));
            else next.Macros[index] = next.Macros[index] with { Name = macro.Name };
        }
        var boundMacroIds = next.Bindings
            .Where(b => !string.IsNullOrEmpty(b.MacroId))
            .Select(b => b.MacroId)
            .ToHashSet(StringComparer.Ordinal);
        next.Macros.RemoveAll(m => m.Kind != ProfileMacroKind.LegacyShortcut
            && !liveMacros.Contains((m.Kind, m.StoreId))
            && !boundMacroIds.Contains(m.Id));
        if (JsonSerializer.Serialize(before, Json) == JsonSerializer.Serialize(next, Json)) return;
        Write(next, false);
        }
    }
    public IReadOnlySet<string> AvailableGestures(JsonVeriModeli settings) => Snapshot().Gestures
        .Where(g => settings.ozel_sablonlar.ContainsKey(g.Name)).Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
    private void Update(Action<ProfileDocument> edit, bool checkConflicts)
    {
        lock (_sync) { var next = Snapshot(); edit(next); Write(next, checkConflicts); }
    }
    private void CheckUnchanged()
    {
        if (File.Exists(Path) != (_hash != null) || _hash != null && Hash(Read(Path)) != _hash)
            throw new IOException("Profile changed externally; save canceled. Reload in Touchpad Map.");
    }
    private void Write(ProfileDocument next, bool checkConflicts, Action? verifySources = null)
    {
        if (Error != null) throw new InvalidOperationException(Error);
        Validate(next, checkConflicts);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        using var writerLock = new FileStream(Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        CheckUnchanged();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
        if (bytes.Length > 8_000_000) throw new InvalidDataException("Profile exceeds the 8 MB limit.");
        string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(bytes); file.Flush(true); }
            CheckUnchanged(); verifySources?.Invoke();
            if (_hash != null) AtomicFile.Replace(temp, Path); else File.Move(temp, Path);
            _document = Copy(next); _hash = Hash(bytes);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static void Validate(ProfileDocument d, bool checkConflicts = true)
    {
        if (d.Version is not (1 or 2) || !d.MigrationComplete || d.Gestures == null || d.Macros == null || d.Bindings == null || d.Sources == null || d.MigrationIds == null || d.Classes == null || d.Templates == null)
            throw new InvalidDataException("Invalid profile version or incomplete migration.");
        if (d.Gestures.Count > 2000 || d.Macros.Count > 4000 || d.Bindings.Count > 8000 || d.Sources.Count > 4 || d.MigrationIds.Count > 20000
            || d.Classes.Count > 500 || d.Classes.Sum(c => c.Members?.Count ?? 0) > 5000 || d.Templates.Count > 2000)
            throw new InvalidDataException("Profile record limit exceeded.");
        void Unique(IEnumerable<string> ids) { var values = ids.ToArray(); if (values.Any(id => !ProfileDocument.ValidId(id)) || values.Distinct(StringComparer.Ordinal).Count() != values.Length) throw new InvalidDataException("Profil kimlikleri eksik veya yinelenmiş."); }
        Unique(d.Gestures.Select(g => g.Id)); Unique(d.Macros.Select(m => m.Id)); Unique(d.Bindings.Select(b => b.Id));
        Unique(d.Classes.Select(c => c.Id)); Unique(d.Templates.Select(t => t.Id));
        if (d.Gestures.Any(g => string.IsNullOrWhiteSpace(g.Name) || g.Name.Length > 128 || g.Name.Contains('\0'))
            || d.Gestures.Select(g => g.Name).Distinct(StringComparer.Ordinal).Count() != d.Gestures.Count)
            throw new InvalidDataException("Gesture names are invalid or duplicated.");
        if (d.Classes.Any(c => string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 128 || c.Name.Contains('\0'))
            || d.Classes.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != d.Classes.Count)
            throw new InvalidDataException("App group names are invalid or duplicated.");
        if (d.Classes.Any(c => c.Members == null || c.Members.Any(m => m == null || !m.IsValid)))
            throw new InvalidDataException("Invalid app identity in app group.");
        if (d.MacroGroups != null)
        {
            if (d.MacroGroups.Count > 200)
                throw new InvalidDataException("Macro group limit exceeded.");
            Unique(d.MacroGroups.Select(g => g.Id));
            if (d.MacroGroups.Any(g => string.IsNullOrWhiteSpace(g.Name) || g.Name.Length > 80 || g.Name.Contains('\0'))
                || d.MacroGroups.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != d.MacroGroups.Count)
                throw new InvalidDataException("Macro group names are invalid or duplicated.");
        }
        foreach (var t in d.Templates) {
            if (string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 128 || t.Name.Contains('\0')
                || t.Description == null || t.Description.Length > 4096
                || t.SuggestedSteps == null || t.SuggestedSteps.Count > 64
                || t.SuggestedSteps.Any(s => s == null || s.Length > 1024))
                throw new InvalidDataException("Invalid draft entry.");
        }
        foreach (var m in d.Macros) {
            if (!Enum.IsDefined(m.Kind) || !ProfileDocument.ValidId(m.StoreId) || string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 512
                || m.Kind == ProfileMacroKind.LegacyShortcut && (m.LegacyPayload == null || string.IsNullOrWhiteSpace(m.LegacyTarget)))
                throw new InvalidDataException("Macro reference or legacy backup data is missing.");
            if (m.DefaultCondition is { } mc && !IsValidContextCondition(mc))
                throw new InvalidDataException("Invalid macro run condition.");
        }
        if (d.Macros.GroupBy(m => (m.Kind, m.StoreId)).Any(g => g.Count() > 1)) throw new InvalidDataException("Duplicate macro reference.");
        foreach (var b in d.Bindings) {
            if (b.TriggerRef?.IsValid != true || !ProfileDocument.ValidId(b.MacroId) || b.ContextCondition == null
                || !Enum.IsDefined(b.ContextCondition.Kind) || b.Priority is < -1000000 or > 1000000
                || b.ReviewReason == null || b.ReviewReason.Length > 8192 || b.MigrationTrigger == null || b.MigrationTrigger.Length > 128)
                throw new InvalidDataException("Invalid binding entry.");
            if (!IsValidContextCondition(b.ContextCondition))
                throw new InvalidDataException("Binding condition requires a full exe path or AUMID; bare exe names are not supported.");
        }
        foreach (var s in d.Sources)
            if (!System.IO.Path.IsPathFullyQualified(s.Path) || s.Hash != "ABSENT" && (s.Hash.Length != 64 || !System.IO.Path.IsPathFullyQualified(s.BackupPath))) throw new InvalidDataException("Göç kaynak kaydı geçersiz.");
        if (d.MigrationIds.Any(p => p.Key.Length > 8192 || !ProfileDocument.ValidId(p.Value))) throw new InvalidDataException("Invalid migration ID mapping.");
        if (checkConflicts && d.Bindings.Where(b => b.Enabled).GroupBy(b => (b.TriggerRef, b.ContextCondition.Key, b.Priority)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Conflict: multiple active bindings cannot share the same trigger, condition, and priority.");
    }
    internal static bool IsValidContextCondition(ContextCondition c) => c.Kind switch {
        ContextKind.Global => c.Application == null && string.IsNullOrEmpty(c.ClassId),
        ContextKind.ForegroundApplication => c.Application?.IsValid == true && string.IsNullOrEmpty(c.ClassId),
        ContextKind.ForegroundApplicationClass => c.Application == null && ProfileDocument.ValidId(c.ClassId),
        _ => false
    };
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, Json), Json)!;
    internal static string StableId(string key) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
    private static string MacroKey(ProfileMacroKind kind, string id) => "macro:" + kind + ":" + id;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 8_000_000) throw new InvalidDataException("Profile/source file exceeds the 8 MB limit.");
        using var output = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = file.Read(buffer, 0, Math.Min(buffer.Length, 8_000_001 - (int)output.Length))) > 0) {
            output.Write(buffer, 0, read); if (output.Length > 8_000_000) throw new InvalidDataException("File grew while being read.");
        }
        return output.ToArray();
    }
}
