using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace CustomTouchpad;

internal static class ProfileVerification
{
    private static readonly TriggerRef Trigger = TriggerRef.Gesture("gesture-id");
    private static readonly ApplicationIdentity AppA = new(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\A.exe");
    private static readonly ApplicationIdentity AppB = new(ApplicationIdentityKind.ExecutablePath, @"C:\Apps\B.exe");
    private static readonly TriggerContext Context = new(1, 2, 3, AppA.Value, "", IdentityReadState.Known, IdentityReadState.Absent);
    private static readonly IReadOnlySet<string> Gestures = new HashSet<string> { Trigger.GestureId };
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static bool Reject(Action action) { try { action(); return false; } catch (Exception) { return true; } }
    private static BindingDefinition Binding(string macro, ApplicationIdentity? app = null, int priority = 0) => new() {
        TriggerRef = Trigger, MacroId = macro, Priority = priority, ContextCondition = app == null ? new() : new(ContextKind.ForegroundApplication, app)
    };
    private static BindingDefinition ClassBinding(string macro, string classId, int priority = 0) => new() {
        TriggerRef = Trigger, MacroId = macro, Priority = priority, ContextCondition = new(ContextKind.ForegroundApplicationClass, ClassId: classId)
    };
    private static ProfileDocument Doc(params BindingDefinition[] bindings) => new() {
        MigrationComplete = true, Gestures = new() { new(Trigger.GestureId, "V") }, Bindings = bindings.ToList(),
        Macros = new() { new("a", ProfileMacroKind.Windows, "a-store", "A"), new("b", ProfileMacroKind.Windows, "b-store", "B") }
    };
    private sealed class Driver : IWindowsDriver
    {
        public int Calls;
        public WindowsInspection Inspect(IntPtr window, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection InspectPoint(IntPtr window, Point point, CancellationToken token) => throw new NotSupportedException();
        public WindowsInspection Refresh(WindowsWindowTarget target, CancellationToken token) => throw new NotSupportedException();
        public WindowsActionResult Execute(WindowsWindowTarget target, WindowsMacroStep step, CancellationToken token) { Calls++; return new(true, "ok"); }
        public void Dispose() { }
    }
    public static void RunCases(Action<string, Action> test, string folder)
    {
        string Root() { string root = Path.Combine(folder, "profiles", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); return root; }
        test("binding_application_before_global_even_with_lower_priority", () => {
            var doc = Doc(Binding("b", null, 999), Binding("a", AppA, -999));
            var r = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r.Kind == BindingResolutionKind.Selected && r.Macro!.Id == "a" && r.Message.Contains("priority -999"), "specificity lost");
            Check(ProfileResolver.Resolve(doc, Trigger, Context with { ExecutablePath = AppB.Value }, Gestures).Macro!.Id == "b", "global not selected");
        });
        test("binding_same_gesture_two_foreground_applications", () => {
            var doc = Doc(Binding("a", AppA), Binding("b", AppB));
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Macro!.Id == "a"
                && ProfileResolver.Resolve(doc, Trigger, Context with { ExecutablePath = AppB.Value }, Gestures).Macro!.Id == "b", "wrong app");
        });
        test("binding_equal_priority_is_ambiguous", () => {
            var doc = Doc(Binding("a", AppA), Binding("b", AppA));
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Kind == BindingResolutionKind.Ambiguous, "tie ran");
            Check(Reject(() => ProfileStore.Validate(doc)), "same tuple accepted for save");
        });

        test("fix5_contextual_only_unknown_still_refuses", () => {
            var doc = Doc(Binding("a", AppA));
            Check(ProfileResolver.Resolve(doc, Trigger, TriggerContext.Unknown("fixture"), Gestures).Kind == BindingResolutionKind.ContextUnknown, "Contextual bind ignored unreadable identity");
        });
        test("fix5_partial_unknown_contextual_only_still_refuses", () => {
            var doc = Doc(Binding("a", new(ApplicationIdentityKind.Aumid, "fixture_pkg!App")));
            Check(ProfileResolver.Resolve(doc, Trigger, Context with { AumidState = IdentityReadState.Unknown }, Gestures).Kind == BindingResolutionKind.ContextUnknown, "Unknown package bound");
        });
        test("binding_foreground_unknown_allows_global", () =>
            Check(ProfileResolver.Resolve(Doc(Binding("a")), Trigger, TriggerContext.Unknown("denied"), Gestures).Kind == BindingResolutionKind.Selected, "global depends on context"));
        test("binding_unreadable_contender_does_not_block_global", () => {
            var doc = Doc(Binding("a"), Binding("b", new(ApplicationIdentityKind.Aumid, "Contoso_x!App")));
            var context = Context with { AumidState = IdentityReadState.Unknown };
            Check(ProfileResolver.Resolve(doc, Trigger, context, Gestures).Macro?.Id == "a", "global blocked by unknown contender");
        });
        test("binding_known_package_ignores_classic_candidate_with_unreadable_executable", () => {
            var doc = Doc(Binding("a", new(ApplicationIdentityKind.Aumid, "Contoso_x!App"), 10), Binding("b", AppA, 5));
            var context = Context with { AumidState = IdentityReadState.Known, Aumid = "Contoso_x!App", ExecutableState = IdentityReadState.Unknown };
            Check(ProfileResolver.Resolve(doc, Trigger, context, Gestures).Macro!.Id == "a", "lower unknown blocked known winner");
        });
        test("binding_packaged_application_uses_aumid_instead_of_executable", () => {
            var doc = Doc(Binding("b", AppA, 999), Binding("a", new(ApplicationIdentityKind.Aumid, "Contoso_x!App")));
            Check(ProfileResolver.Resolve(doc, Trigger, Context with { AumidState = IdentityReadState.Known, Aumid = "Contoso_x!App" }, Gestures).Macro!.Id == "a", "package matched classic exe condition");
        });
        test("binding_known_exe_mismatch_discards_irrelevant_unknown_package_state", () => {
            var doc = Doc(Binding("a"), Binding("b", AppB));
            Check(ProfileResolver.Resolve(doc, Trigger, Context with { AumidState = IdentityReadState.Unknown }, Gestures).Macro!.Id == "a", "irrelevant candidate blocked global");
        });
        test("binding_absent_identity_is_not_unknown", () => {
            var doc = Doc(Binding("a"), Binding("b", new(ApplicationIdentityKind.Aumid, "Contoso_x!App")));
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Macro!.Id == "a", "absent treated unknown");
        });
        test("binding_executable_basename_is_never_an_application_condition", () => {
            var doc = Doc(Binding("a", new(ApplicationIdentityKind.ExecutablePath, "A.exe")));
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Kind == BindingResolutionKind.InvalidProfile, "basename became a condition");
        });
        test("binding_failure_busy_uncertain_never_falls_back", () => {
            var plan = AutomationMapping.FromWindows(WindowsVerification.Plan()); plan.Id = "a-store";
            var other = AutomationMapping.Copy(plan); other.Id = "b-store";
            foreach (var status in new[] { AutomationStatus.Failed, AutomationStatus.Busy, AutomationStatus.Uncertain, AutomationStatus.Cancelled, AutomationStatus.Unsupported }) {
                int calls = 0; var r = ProfileDispatcher.DispatchAsync(Doc(Binding("a", AppA), Binding("b")), Trigger, Context, Gestures, new[] { plan, other }, m => {
                    calls++; Check(m.Id == "a-store", "fallback invoked"); return Task.FromResult(new AutomationRunResult(status, "stop", Array.Empty<AutomationStepResult>()));
                }).GetAwaiter().GetResult();
                Check(calls == 1 && r.Run!.Status == status, "fallback after terminal outcome");
            }
        });
        test("binding_selection_callback_precedes_run_and_allow_denial", () => {
            var plan = AutomationMapping.FromWindows(WindowsVerification.Plan()); plan.Id = "a-store";
            var calls = new List<string>();
            var r = ProfileDispatcher.DispatchAsync(Doc(Binding("a", AppA)), Trigger, Context, Gestures, new[] { plan }, m => {
                calls.Add("run"); return Task.FromResult(new AutomationRunResult(AutomationStatus.Verified, "ok", Array.Empty<AutomationStepResult>()));
            }, m => { calls.Add("allow"); return true; }, selection => { Check(selection.Kind == BindingResolutionKind.Selected, "selection missing"); calls.Add("selection"); }).GetAwaiter().GetResult();
            Check(r.Run?.Status == AutomationStatus.Verified && calls.SequenceEqual(new[] { "selection", "allow", "run" }), "selection order changed");
            calls.Clear(); r = ProfileDispatcher.DispatchAsync(Doc(Binding("a", AppA)), Trigger, Context, Gestures, new[] { plan }, m => { calls.Add("run"); throw new Exception(); },
                m => { calls.Add("allow"); return false; }, selection => calls.Add("selection")).GetAwaiter().GetResult();
            Check(r.Denied && calls.SequenceEqual(new[] { "selection", "allow" }), "denial changed");
        });
        test("binding_deleted_macro_and_gesture_keep_binding_without_fallback", () => {
            var doc = Doc(Binding("a", AppA), Binding("b")); int calls = 0;
            var r = ProfileDispatcher.DispatchAsync(doc, Trigger, Context, Gestures, Array.Empty<AutomationMacroDefinition>(), _ => { calls++; throw new Exception(); }).GetAwaiter().GetResult();
            Check(r.Resolution.Kind == BindingResolutionKind.InvalidProfile && calls == 0 && doc.Bindings.Count == 2, "deleted macro fell back");
            Check(ProfileResolver.Resolve(doc, Trigger, Context, new HashSet<string>()).Kind == BindingResolutionKind.InvalidProfile && doc.Bindings.Count == 2, "deleted gesture silently removed");
        });
        test("binding_no_match_and_invalid_profile_are_typed", () => {
            Check(ProfileResolver.Resolve(Doc(), Trigger, Context, Gestures).Kind == BindingResolutionKind.NoMatch, "no match");
            var doc = Doc(Binding("a")); doc.MigrationComplete = false;
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Kind == BindingResolutionKind.InvalidProfile, "partial active");
        });
        test("binding_typed_user_gesture_never_collides_with_system_tap", () => {
            var doc = Doc(Binding("a")); doc.Gestures[0] = doc.Gestures[0] with { Name = "BOLGE_1_TAP_1" };
            doc.Bindings.Add(new() { MacroId = "b", TriggerRef = TriggerRef.Tap(1, 1) });
            Check(ProfileResolver.Resolve(doc, Trigger, Context, Gestures).Macro!.Id == "a"
                && ProfileResolver.Resolve(doc, TriggerRef.Tap(1, 1), Context, Gestures).Macro!.Id == "b", "string collision");
        });
        test("binding_persistent_gesture_rename_keeps_id_and_binding", () => {
            var doc = Doc(Binding("a")); string root = Root(); string path = Path.Combine(root, "settings.json");
            File.WriteAllText(path + ".profile.json", JsonSerializer.Serialize(doc, ProfileJson()));
            var store = new ProfileStore(path); store.RenameGesture(Trigger.GestureId, "NEW_NAME");
            var reread = new ProfileStore(path).Snapshot();
            Check(reread.Gestures.Single().Id == Trigger.GestureId && reread.Gestures.Single().Name == "NEW_NAME"
                && ProfileResolver.Resolve(reread, Trigger, Context, Gestures).Macro!.Id == "a", "rename broke ID");
        });
        test("binding_independent_macro_gesture_and_no_binding_are_valid", () => {
            var doc = Doc(); ProfileStore.Validate(doc); doc.Gestures.Clear(); ProfileStore.Validate(doc); doc.Macros.Clear(); ProfileStore.Validate(doc);
            string root = Root(); var store = new WindowsMacroStore(Path.Combine(root, "macros.json")); store.Save(WindowsVerification.Plan());
            Check(store.Definitions.Count == 1 && !File.ReadAllText(store.Path).Contains("Trigger"), "gesture required for macro");
        });
        test("policy_default_forbids_focus_and_never_constructs_driver", () => {
            int created = 0; string root = Root(); using var service = new WindowsMacroService(Path.Combine(root, "m.windows.json"), () => { created++; return new Driver(); }, () => true);
            var plan = WindowsVerification.Plan(WindowsStepKind.FocusWindow); plan.ExecutionPolicy = new WindowsMacroDefinition().ExecutionPolicy;
            Check(plan.ExecutionPolicy == ExecutionPolicy.ForegroundForbidden && new AutomationMacroDefinition().ExecutionPolicy == ExecutionPolicy.ForegroundForbidden, "wrong default");
            Check(Reject(() => service.Save(plan)), "forbidden focus saved");
            Check(service.RunAsync(plan).GetAwaiter().GetResult().Status == WindowsRunStatus.Failed && created == 0, "forbidden focus reached driver");
        });
        test("binding_store_conflicts_external_edits_and_corrupt_protection", () => {
            string path = Path.Combine(Root(), "s.json"); var doc = Doc(); File.WriteAllText(path + ".profile.json", JsonSerializer.Serialize(doc, ProfileJson()));
            var store = new ProfileStore(path); store.SaveBinding(Binding("a", AppA)); string before = File.ReadAllText(store.Path);
            Check(Reject(() => store.SaveBinding(Binding("b", AppA))) && File.ReadAllText(store.Path) == before, "conflict overwrote profile");
            File.AppendAllText(store.Path, " "); string changed = File.ReadAllText(store.Path);
            Check(Reject(() => store.DeleteBinding("anything")) && File.ReadAllText(store.Path) == changed, "external edit lost");
            File.WriteAllText(store.Path, "{broken"); var broken = new ProfileStore(path);
            Check(broken.Error != null && Reject(() => broken.SaveBinding(Binding("a"))) && File.ReadAllText(store.Path) == "{broken", "corrupt overwritten");
        });
        test("binding_store_lock_limits_and_atomic_backup", () => {
            string path = Path.Combine(Root(), "s.json"); File.WriteAllText(path + ".profile.json", JsonSerializer.Serialize(Doc(), ProfileJson()));
            var store = new ProfileStore(path); string before = File.ReadAllText(store.Path);
            using (var held = new FileStream(store.Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                Check(Reject(() => store.SaveBinding(Binding("a"))) && File.ReadAllText(store.Path) == before, "writer lock ignored");
            store.SaveBinding(Binding("a")); Check(File.ReadAllText(store.Path + ".bak") == before, "atomic previous revision not backed up");
            var invalid = Binding("b"); invalid.Priority = int.MaxValue;
            Check(Reject(() => store.SaveBinding(invalid)) && store.Snapshot().Bindings.Count == 1, "bound ignored");
        });
        test("migration_macro_store_cannot_drop_trigger_before_commit", () => {
            string path = SeedMigration(Root()); var before = File.ReadAllBytes(path + ".windows.json");
            var store = new WindowsMacroStore(path + ".windows.json");
            Check(Reject(() => store.Save(store.Definitions.First())) && before.SequenceEqual(File.ReadAllBytes(store.Path)), "pre-migration edit dropped Trigger");
            var electron = new AutomationMacroStore(path + ".electron.json"); before = File.ReadAllBytes(electron.Path);
            Check(Reject(() => electron.Delete(electron.Definitions.Single().Id)) && before.SequenceEqual(File.ReadAllBytes(electron.Path)), "pre-migration delete lost binding evidence");
        });
        test("migration_old_explicit_focus_permission_is_preserved", () => {
            string path = Path.Combine(Root(), "old.windows.json");
            var node = JsonSerializer.SerializeToNode(WindowsVerification.Plan(WindowsStepKind.FocusWindow))!;
            node.AsObject().Remove("ExecutionPolicy"); node["Trigger"] = "";
            File.WriteAllText(path, new JsonObject { ["Version"] = 1, ["Macros"] = new JsonArray(node) }.ToJsonString());
            var old = new WindowsMacroStore(path); Check(old.Error == null && old.Definitions.Single().ExecutionPolicy == ExecutionPolicy.ForegroundAllowedExplicitly, "old explicit focus permission lost");
        });
        test("binding_same_store_id_across_technologies_stays_distinct", () => {
            string path = Path.Combine(Root(), "s.json"); var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new();
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var windows = WindowsVerification.Plan(); var electron = AutomationVerification.Plan(AutomationVerification.Target()); electron.Id = windows.Id;
            service.Save(windows); service.Save(electron);
            var store = new ProfileStore(path); store.Initialize(settings, service); var refs = store.Snapshot().Macros;
            Check(refs.Count == 2 && refs[0].Id != refs[1].Id && refs.All(m => m.StoreId == windows.Id), "technology namespaces collided");
        });
        test("migration_trigger_global_missing_disabled_legacy_lossless_and_idempotent", () => {
            var root = Root(); string path = SeedMigration(root);
            var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new();
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var sourceBytes = new[] { path, path + ".windows.json", path + ".electron.json" }.ToDictionary(p => p, File.ReadAllBytes);
            var store = new ProfileStore(path); store.Initialize(settings, service); var doc = store.Snapshot();
            Check(doc.Bindings.Count == 4 && doc.Macros.Count == 4 && doc.Gestures.Count == 1, "migration lost records");
            var active = doc.Bindings.Where(b => b.Enabled).ToArray();
            Check(active.Length == 2 && active.All(b => b.ContextCondition.Kind == ContextKind.Global), "Trigger not global");
            Check(doc.Bindings.Single(b => b.MigrationTrigger == "MISSING").Enabled == false, "missing gesture activated");
            var legacy = doc.Macros.Single(m => m.Kind == ProfileMacroKind.LegacyShortcut);
            var b = doc.Bindings.Single(b => b.MacroId == legacy.Id);
            Check(legacy.LegacyTarget == "old-app" && legacy.LegacyPayload!.Value.GetProperty("unknown").GetProperty("keep").GetInt32() == 7
                && legacy.LegacyPayload.Value.GetProperty("infaz_plani")[0].GetProperty("extra").GetString() == "preserved"
                && !b.Enabled && b.ReviewRequired && b.ContextCondition.Kind == ContextKind.Global, "legacy changed, lost fields or became app condition");
            foreach (var source in doc.Sources) Check(source.Hash == "ABSENT" ? !File.Exists(source.Path) : File.ReadAllBytes(source.Path).SequenceEqual(sourceBytes[source.Path])
                && File.ReadAllBytes(source.BackupPath).SequenceEqual(sourceBytes[source.Path]), "old source not preserved");
            byte[] first = File.ReadAllBytes(store.Path); new ProfileStore(path).Initialize(settings, service);
            Check(File.ReadAllBytes(store.Path).SequenceEqual(first), "second migration changed active profile");
            File.Delete(store.Path); var retry = new ProfileStore(path); retry.Initialize(settings, service);
            Check(File.ReadAllBytes(store.Path).SequenceEqual(first), "retry changed deterministic migration result");
            service.Save(service.Definitions.First());
            Check(!File.ReadAllText(path + ".windows.json").Contains("Trigger") && File.ReadAllBytes(doc.Sources.Single(s => s.Path == path + ".windows.json").BackupPath).SequenceEqual(sourceBytes[path + ".windows.json"]), "new write retained trigger or damaged old backup");
        });
        test("migration_half_failure_never_activates_and_retry_is_complete", () => {
            string path = SeedMigration(Root()); var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new();
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true); var store = new ProfileStore(path);
            Check(Reject(() => store.Initialize(settings, service, () => throw new IOException("simulated interruption"))) && !store.IsActive && !File.Exists(store.Path), "half migration active");
            store.Initialize(settings, service); Check(store.IsActive && store.Snapshot().MigrationComplete, "retry not complete");
        });
        test("migration_source_edit_aborts_before_activation", () => {
            string path = SeedMigration(Root()); var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new();
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true); var store = new ProfileStore(path);
            Check(Reject(() => store.Initialize(settings, service, () => File.AppendAllText(path, " "))) && !store.IsActive && !File.Exists(store.Path), "changed source activated");
        });
        test("migration_partial_document_and_ambiguous_old_string_are_not_enabled", () => {
            string path = SeedMigration(Root()); var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new(); settings.ozel_sablonlar["BOLGE_1_TAP_1"] = new();
            var node = JsonNode.Parse(File.ReadAllText(path + ".windows.json"))!; node["Macros"]![0]!["Trigger"] = "BOLGE_1_TAP_1"; File.WriteAllText(path + ".windows.json", node.ToJsonString());
            // align raw template names with the in-memory migration input
            var raw = JsonNode.Parse(File.ReadAllText(path))!; raw["ozel_sablonlar"]!["BOLGE_1_TAP_1"] = new JsonArray(); File.WriteAllText(path, raw.ToJsonString());
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true); var store = new ProfileStore(path); store.Initialize(settings, service);
            var doc = store.Snapshot(); Check(doc.Bindings.Single(b => b.MigrationTrigger == "BOLGE_1_TAP_1").Enabled == false, "ambiguous name guessed");
            var json = JsonNode.Parse(File.ReadAllText(store.Path))!; json["MigrationComplete"] = false; File.WriteAllText(store.Path, json.ToJsonString());
            Check(new ProfileStore(path).Error != null, "incomplete document accepted");
        });
        test("binding_ui_independent_fields_and_disabled_legacy_visible", () => {
            string path = SeedMigration(Root()); var settings = new JsonVeriModeli(); settings.ozel_sablonlar["V"] = new();
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true); var store = new ProfileStore(path); store.Initialize(settings, service);
            using var host = new Form { Width = 1000, Height = 700, ShowInTaskbar = false, Location = new(-30000, -30000), StartPosition = FormStartPosition.Manual };
            using var page = new ProfileBindingsPage(store, service, () => settings); host.Controls.Add(page); host.Show(); Application.DoEvents();
            Check(page.Controls.Find("bindingTrigger", true).Length == 1 && page.Controls.Find("bindingCondition", true).Length == 1
                && page.Controls.Find("bindingMacro", true).Length == 1 && page.Controls.Find("bindingExplain", true).Length == 1, "binding editor missing");
            var grid = (DataGridView)page.Controls.Find("profileBindings", true).Single(); Check(grid.Rows.Count == 4 && grid.Rows.Cast<DataGridViewRow>().Any(r => r.Cells[2].Value!.ToString()!.Contains("inceleme gerekli")), "legacy not visible");
            using var image = new Bitmap(host.Width, host.Height); host.DrawToBitmap(image, new Rectangle(Point.Empty, host.Size)); image.Save(Path.Combine(folder, "profile-bindings.png")); host.Close();
        });
        test("class_specificity", () => {
            var cls = new ApplicationClass { Id = "cls1", Name = "Tarayıcılar", Members = new() { AppA } };
            var doc = Doc(Binding("c"), ClassBinding("b", "cls1"), Binding("a", AppA));
            doc.Classes.Add(cls);
            doc.Macros.Add(new("c", ProfileMacroKind.Windows, "c-store", "C"));
            var r1 = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r1.Kind == BindingResolutionKind.Selected && r1.Macro!.Id == "a", "app condition not prioritized over class");
            doc.Bindings.RemoveAll(b => b.MacroId == "a");
            var r2 = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r2.Kind == BindingResolutionKind.Selected && r2.Macro!.Id == "b", "class condition not prioritized over global");
            doc.Bindings.RemoveAll(b => b.MacroId == "b");
            var r3 = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r3.Kind == BindingResolutionKind.Selected && r3.Macro!.Id == "c", "global condition not selected when others absent");
        });
        test("class_tie_is_ambiguous", () => {
            var cls1 = new ApplicationClass { Id = "cls1", Name = "Sınıf 1", Members = new() { AppA } };
            var cls2 = new ApplicationClass { Id = "cls2", Name = "Sınıf 2", Members = new() { AppA } };
            var doc = Doc(ClassBinding("a", "cls1", 0), ClassBinding("b", "cls2", 0));
            doc.Classes.Add(cls1);
            doc.Classes.Add(cls2);
            var r = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r.Kind == BindingResolutionKind.Ambiguous, "tie between class bindings not ambiguous");
        });
        test("class_unknown_member_does_not_block_global", () => {
            var packaged = new ApplicationIdentity(ApplicationIdentityKind.Aumid, "Contoso_x!App");
            var cls = new ApplicationClass { Id = "cls1", Name = "Sınıf 1", Members = new() { packaged } };
            var doc = Doc(Binding("a"), ClassBinding("b", "cls1"));
            doc.Classes.Add(cls);
            var context = Context with { AumidState = IdentityReadState.Unknown };
            var r = ProfileResolver.Resolve(doc, Trigger, context, Gestures);
            Check(r.Macro?.Id == "a", "unknown class member blocked global");
        });
        test("deleted_class_never_matches", () => {
            var doc = Doc(ClassBinding("a", "deleted_class_id"));
            var r = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r.Kind == BindingResolutionKind.NoMatch && doc.Bindings.Count == 1, "deleted class matched or was removed from profile");
        });
        test("profile_v1_upgrades_with_defaults", () => {
            string v1Json = """
            {
                "Version": 1,
                "MigrationComplete": true,
                "Gestures": [{"Id": "g1", "Name": "V"}],
                "Macros": [{"Id": "m1", "Kind": "Windows", "StoreId": "s1", "Name": "M"}],
                "Bindings": [],
                "Sources": [],
                "MigrationIds": {}
            }
            """;
            var doc = JsonSerializer.Deserialize<ProfileDocument>(v1Json, ProfileJson())!;
            ProfileStore.Validate(doc, false);
            Check(doc.Version == 1 && doc.Classes.Count == 0 && doc.Templates.Count == 0, "v1 document had unexpected defaults");
            ProfileDocument.EnsureDefaults(doc);
            Check(doc.Version == 2 && doc.Classes.Count == 6 && doc.Templates.Count == 6, "EnsureDefaults did not populate defaults");
            ProfileStore.Validate(doc, false);
            ProfileDocument.EnsureDefaults(doc);
            Check(doc.Version == 2 && doc.Classes.Count == 6 && doc.Templates.Count == 6, "EnsureDefaults not idempotent");
        });
        test("class_condition_keeps_target", () => {
            var cls = new ApplicationClass { Id = "cls1", Name = "Tarayıcılar", Members = new() { AppA } };
            var doc = Doc(ClassBinding("target_macro", "cls1"));
            doc.Classes.Add(cls);
            doc.Macros.Add(new("target_macro", ProfileMacroKind.Windows, "fixed-store-id", "Hedef Makro"));
            var r = ProfileResolver.Resolve(doc, Trigger, Context, Gestures);
            Check(r.Kind == BindingResolutionKind.Selected, "resolution failed");
            Check(r.Macro!.Id == "target_macro" && r.Macro.StoreId == "fixed-store-id", "target store id changed");
        });
        test("multi_trigger_validity_and_roundtrip", () => {
            Check(TriggerRef.MultiTap(3, 1).IsValid, "MultiTap(3,1) valid");
            Check(TriggerRef.MultiTap(4, 2).IsValid, "MultiTap(4,2) valid");
            Check(TriggerRef.MultiSwipe(3, SwipeDirection.Left).IsValid, "MultiSwipe(3, Left) valid");

            Check(!TriggerRef.MultiTap(2, 1).IsValid, "MultiTap(2,1) invalid");
            Check(!TriggerRef.MultiTap(5, 1).IsValid, "MultiTap(5,1) invalid");
            Check(!TriggerRef.MultiTap(3, 3).IsValid, "MultiTap(3,3) invalid");
            Check(!(TriggerRef.MultiSwipe(3, SwipeDirection.Up) with { Count = 1 }).IsValid, "MultiSwipe(3,Up) with Count=1 invalid");
            Check(!(TriggerRef.Tap(1, 1) with { Fingers = 3 }).IsValid, "Tap(1,1) with { Fingers = 3 } invalid");

            var options = new JsonSerializerOptions {
                WriteIndented = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            string legacyJson = """{"Kind":"RegionTap","GestureId":"","Region":1,"Count":1,"Button":"Left","Edge":"Left","Direction":"Up"}""";
            var legacy = JsonSerializer.Deserialize<TriggerRef>(legacyJson, options)!;
            Check(legacy.Fingers == 0, "legacy fingers == 0");
            Check(legacy.IsValid, "legacy tap is valid");

            var tap = TriggerRef.Tap(1, 1);
            string tapJson = JsonSerializer.Serialize(tap, options);
            Check(!tapJson.Contains("\"Fingers\""), "tapJson should not contain Fingers");

            var swipe = TriggerRef.MultiSwipe(3, SwipeDirection.Left);
            string swipeJson = JsonSerializer.Serialize(swipe, options);
            var roundtripSwipe = JsonSerializer.Deserialize<TriggerRef>(swipeJson, options)!;
            Check(roundtripSwipe == swipe, "MultiSwipe roundtrip equality");
            Check(roundtripSwipe.IsValid, "MultiSwipe roundtrip valid");
        });
        test("single_finger_trigger_validity", () => {
            Check(TriggerRef.Hold(1).IsValid, "Hold(1) valid");
            Check(TriggerRef.Hold(6).IsValid, "Hold(6) valid");
            Check(TriggerRef.Corner(1).IsValid, "Corner(1) valid");
            Check(TriggerRef.Corner(4).IsValid, "Corner(4) valid");
            Check(TriggerRef.Flick(3, SwipeDirection.Left).IsValid, "Flick(3, Left) valid");

            Check(!TriggerRef.Hold(0).IsValid, "Hold(0) invalid");
            Check(!TriggerRef.Hold(7).IsValid, "Hold(7) invalid");
            Check(!TriggerRef.Corner(5).IsValid, "Corner(5) invalid");
            Check(!TriggerRef.Flick(7, SwipeDirection.Up).IsValid, "Flick(7, Up) invalid");
            Check(!(TriggerRef.Hold(1) with { Count = 1 }).IsValid, "Hold(1) with Count=1 invalid");
            Check(!(TriggerRef.Corner(1) with { Fingers = 3 }).IsValid, "Corner(1) with Fingers=3 invalid");

            Check(TriggerRef.Hold(2).ToString() == "Region 2 • hold", "ToString Hold(2)");
            Check(TriggerRef.Corner(4).ToString() == "Bottom-right corner • tap", "ToString Corner(4)");
            Check(TriggerRef.Flick(3, SwipeDirection.Left).ToString() == "Region 3 • flick left", "ToString Flick(3, Left)");

            var options = new JsonSerializerOptions {
                WriteIndented = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };

            var hold = TriggerRef.Hold(2);
            string holdJson = JsonSerializer.Serialize(hold, options);
            var roundtripHold = JsonSerializer.Deserialize<TriggerRef>(holdJson, options)!;
            Check(roundtripHold == hold, "Hold roundtrip equality");
            Check(roundtripHold.IsValid, "Hold roundtrip valid");

            var corner = TriggerRef.Corner(4);
            string cornerJson = JsonSerializer.Serialize(corner, options);
            var roundtripCorner = JsonSerializer.Deserialize<TriggerRef>(cornerJson, options)!;
            Check(roundtripCorner == corner, "Corner roundtrip equality");
            Check(roundtripCorner.IsValid, "Corner roundtrip valid");

            var flick = TriggerRef.Flick(3, SwipeDirection.Left);
            string flickJson = JsonSerializer.Serialize(flick, options);
            var roundtripFlick = JsonSerializer.Deserialize<TriggerRef>(flickJson, options)!;
            Check(roundtripFlick == flick, "Flick roundtrip equality");
            Check(roundtripFlick.IsValid, "Flick roundtrip valid");
        });
        test("profile_synchronize_prunes_unbound_and_keeps_bound_gestures", () => {
            string root = Root();
            string path = SeedMigration(root);
            var store = new ProfileStore(path);
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var settings = JsonSerializer.Deserialize<JsonVeriModeli>(File.ReadAllText(path))!;
            store.Initialize(settings, service);

            // 1. Yetim jest ekleyip settings'ten çıkarınca budanmalı
            settings.ozel_sablonlar["ORPHAN"] = new();
            store.Synchronize(settings, service.AutomationDefinitions);
            Check(store.Snapshot().Gestures.Any(g => g.Name == "ORPHAN"), "ORPHAN eklenmeli");

            settings.ozel_sablonlar.Remove("ORPHAN");
            store.Synchronize(settings, service.AutomationDefinitions);
            Check(!store.Snapshot().Gestures.Any(g => g.Name == "ORPHAN"), "Bağda kullanılmayan yetim jest budanmalı");

            // 2. Bağda kullanılan jest settings'ten çıksa bile Gestures içinde kalmalı
            settings.ozel_sablonlar["BOUND"] = new();
            store.Synchronize(settings, service.AutomationDefinitions);
            var boundGesture = store.Snapshot().Gestures.Single(g => g.Name == "BOUND");
            store.SaveBinding(new BindingDefinition {
                TriggerRef = TriggerRef.Gesture(boundGesture.Id),
                MacroId = store.Snapshot().Macros[0].Id,
                ContextCondition = new ContextCondition(),
                Enabled = true
            });

            settings.ozel_sablonlar.Remove("BOUND");
            store.Synchronize(settings, service.AutomationDefinitions);
            Check(store.Snapshot().Gestures.Any(g => g.Id == boundGesture.Id && g.Name == "BOUND"), "Bağda kullanılan jest şablonu silinse de listede kalmalı");
        });
        test("profile_synchronize_reuses_missing_gesture_migration_id", () => {
            string root = Root();
            string path = SeedMigration(root);
            var store = new ProfileStore(path);
            using var service = new WindowsMacroService(path + ".windows.json", () => new Driver(), () => true);
            var settings = JsonSerializer.Deserialize<JsonVeriModeli>(File.ReadAllText(path))!;
            store.Initialize(settings, service);

            var docBefore = store.Snapshot();
            string missingKey = "missing-gesture:MISSING";
            Check(docBefore.MigrationIds.ContainsKey(missingKey), "MigrationIds missing-gesture anahtarını içermeli");
            string expectedId = docBefore.MigrationIds[missingKey];

            // Kullanıcı sonradan MISSING jestini öğretti
            settings.ozel_sablonlar["MISSING"] = new();
            store.Synchronize(settings, service.AutomationDefinitions);

            var docAfter = store.Snapshot();
            var gesture = docAfter.Gestures.SingleOrDefault(g => g.Name == "MISSING");
            Check(gesture != null, "MISSING jesti profilde olmalı");
            Check(gesture!.Id == expectedId, "MISSING jesti göçteki sentetik migration ID'sini yeniden kullanmalı");

            var matchingBinding = docAfter.Bindings.FirstOrDefault(b => b.MigrationTrigger == "MISSING");
            Check(matchingBinding != null && matchingBinding.TriggerRef.GestureId == expectedId, "Eski bağ bu jest ID'si ile eşleşmeli");
        });
        test("profile_bindings_validate_binding_for_save_rules", () => {
            var legacyMacro = new ProfileMacroReference("leg-1", ProfileMacroKind.LegacyShortcut, "leg-store", "Eski Makro");
            var windowsMacro = new ProfileMacroReference("win-1", ProfileMacroKind.Windows, "win-store", "Win Makro");
            var missingMacro = new ProfileMacroReference("win-missing", ProfileMacroKind.Windows, "deleted-store", "Silinmiş Makro");

            var available = new List<AutomationMacroDefinition> {
                new() { Id = "win-store", Target = new(AutomationTechnology.Windows), Steps = new() { new(WindowsStepKind.AppendText, null, "metin", 1000) } }
            };
            var gestures = new HashSet<string> { "valid-gesture-id" };

            var validTrigger = TriggerRef.Gesture("valid-gesture-id");
            var missingTrigger = TriggerRef.Gesture("unresolved-gesture-id");

            // 1. Etkin ve legacy makro -> reddedilmeli
            Check(Reject(() => ProfileBindingsPage.ValidateBindingForSave(legacyMacro, validTrigger, true, available, gestures)), "Etkin legacy makro reddedilmeli");

            // 2. Etkin ve çözümlenmemiş jest -> reddedilmeli
            Check(Reject(() => ProfileBindingsPage.ValidateBindingForSave(windowsMacro, missingTrigger, true, available, gestures)), "Etkin çözümlenmemiş jest reddedilmeli");

            // 3. Etkin ve depoda olmayan makro -> reddedilmeli
            Check(Reject(() => ProfileBindingsPage.ValidateBindingForSave(missingMacro, validTrigger, true, available, gestures)), "Etkin depoda olmayan makro reddedilmeli");

            // 4. Devre dışı iken (enabled = false) tümü kabul edilmeli (hata vermemeli)
            ProfileBindingsPage.ValidateBindingForSave(legacyMacro, validTrigger, false, available, gestures);
            ProfileBindingsPage.ValidateBindingForSave(windowsMacro, missingTrigger, false, available, gestures);
            ProfileBindingsPage.ValidateBindingForSave(missingMacro, validTrigger, false, available, gestures);

            // 5. Etkin ve geçerli bağ -> kabul edilmeli
            ProfileBindingsPage.ValidateBindingForSave(windowsMacro, validTrigger, true, available, gestures);
        });
    }
    private static JsonSerializerOptions ProfileJson() => new() { Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    private static string SeedMigration(string root)
    {
        string path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, """{"ozel_sablonlar":{"V":[]},"uygulamalar":{"old-app":{"V":{"genel_ayarlar":{"one_getir":false,"new_option":9},"infaz_plani":[{"tip":"kisayol","tus":"^t","tus_dizisi":["a","b"],"adim_gecikmesi_ms":321,"extra":"preserved"}],"unknown":{"keep":7}}}}}""");
        var a = JsonSerializer.SerializeToNode(WindowsVerification.Plan())!; a["Trigger"] = "V"; a.AsObject().Remove("ExecutionPolicy");
        var b = JsonSerializer.SerializeToNode(WindowsVerification.Plan())!; b["Trigger"] = "MISSING"; b.AsObject().Remove("ExecutionPolicy");
        File.WriteAllText(path + ".windows.json", new JsonObject { ["Version"] = 1, ["Macros"] = new JsonArray(a, b) }.ToJsonString());
        var electron = JsonSerializer.SerializeToNode(AutomationVerification.Plan(AutomationVerification.Target()), ProfileJson())!;
        electron["Trigger"] = "SOL_KENAR_YUKARI"; electron.AsObject().Remove("ExecutionPolicy");
        File.WriteAllText(path + ".electron.json", new JsonObject { ["Version"] = 1, ["Technology"] = "Electron", ["Macros"] = new JsonArray(electron) }.ToJsonString());
        return path;
    }
}
