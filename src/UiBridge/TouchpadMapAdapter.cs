#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static CustomTouchpad.BridgeJsonHelpers;

namespace CustomTouchpad;

internal sealed class TouchpadMapAdapter
{
    private readonly Func<ProfileStore> _storeFactory;
    private readonly Func<WindowsMacroService> _serviceFactory;
    private readonly Func<JsonVeriModeli> _settingsFactory;
    private readonly object _pickerGate = new();
    private AltGrWindowPicker? _picker;
    private string? _pickerPurpose;
    private string? _pickerClassId;
    private bool _pickerActive;

    public TouchpadMapAdapter(
        Func<ProfileStore>? storeFactory = null,
        Func<WindowsMacroService>? serviceFactory = null,
        Func<JsonVeriModeli>? settingsFactory = null)
    {
        _storeFactory = storeFactory ?? (() => WindowsMacroRuntime.Profile);
        _serviceFactory = serviceFactory ?? (() => WindowsMacroRuntime.Service);
        _settingsFactory = settingsFactory ?? AyarlarYoneticisi.KopyaAl;
    }

    public object BuildSnapshot(bool reload = false)
    {
        var store = _storeFactory();
        var service = _serviceFactory();
        if (service.LoadError != null)
            throw new InvalidOperationException(service.LoadError);
        if (reload)
            store.Reload();

        var settings = _settingsFactory();
        store.Synchronize(settings, service.AutomationDefinitions);
        var doc = store.Snapshot();
        var availableMacros = service.AutomationDefinitions;
        var availableGestures = store.AvailableGestures(settings);

        var classesById = doc.Classes.ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        var macrosById = doc.Macros.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var gesturesById = doc.Gestures.ToDictionary(g => g.Id, StringComparer.Ordinal);
        var boundMacroIds = doc.Bindings.Select(b => b.MacroId).ToHashSet(StringComparer.Ordinal);

        var defsById = availableMacros.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var macroDtos = new List<object>();
        var groupCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var m in doc.Macros)
        {
            defsById.TryGetValue(m.StoreId, out var def);
            bool exists = def != null && MacroKindMapping.KindOf(def.Target.Technology) == m.Kind;
            bool legacy = m.Kind == ProfileMacroKind.LegacyShortcut;
            if ((legacy || !exists) && !boundMacroIds.Contains(m.Id))
                continue;

            bool isBuiltIn = WindowsMacroService.IsBuiltInProtected(m.StoreId);
            string groupId = ProfileDocument.ResolveMacroGroupId(doc, m, def);
            if (!string.IsNullOrEmpty(groupId))
                groupCounts[groupId] = groupCounts.GetValueOrDefault(groupId) + 1;

            macroDtos.Add(new
            {
                id = m.Id,
                storeId = m.StoreId,
                name = m.Name,
                kind = m.Kind.ToString(),
                kindLabel = KindLabel(m.Kind),
                available = exists && !legacy,
                legacy,
                isBuiltIn,
                groupId
            });
        }

        ProfileDocument.EnsureMacroGroupDefaults(doc);
        var macroGroupDtos = doc.MacroGroups!
            .OrderByDescending(g => g.Locked)
            .Select(g => new
            {
                id = g.Id,
                name = g.Name,
                locked = g.Locked,
                count = groupCounts.GetValueOrDefault(g.Id)
            })
            .ToArray();

        var gestureDtos = doc.Gestures.Select(g => new
        {
            id = g.Id,
            name = g.Name,
            available = availableGestures.Contains(g.Id)
        }).ToArray();

        string GestureLabel(string gestureId)
        {
            if (gesturesById.TryGetValue(gestureId, out var g))
                return g.Name + (availableGestures.Contains(g.Id) ? "" : " • unresolved");
            return gestureId + " • unresolved";
        }

        string ConditionLabel(ContextCondition condition) => condition.Kind switch
        {
            ContextKind.Global => "Always",
            ContextKind.ForegroundApplication => "App: " + (condition.Application?.Value ?? ""),
            ContextKind.ForegroundApplicationClass => "Group: " + (classesById.TryGetValue(condition.ClassId, out var cname) ? cname : "deleted group"),
            _ => condition.ToString()
        };

        var bindingDtos = doc.Bindings.Select(b =>
        {
            bool conflict = b.Enabled && doc.Bindings.Any(other =>
                other.Id != b.Id
                && other.Enabled
                && other.TriggerRef == b.TriggerRef
                && other.ContextCondition.Key == b.ContextCondition.Key
                && other.Priority == b.Priority);
            macrosById.TryGetValue(b.MacroId, out var macro);

            return new
            {
                id = b.Id,
                trigger = new
                {
                    kind = b.TriggerRef.Kind.ToString(),
                    gestureId = b.TriggerRef.GestureId,
                    region = b.TriggerRef.Region,
                    count = b.TriggerRef.Count,
                    button = b.TriggerRef.Button.ToString(),
                    edge = b.TriggerRef.Edge.ToString(),
                    direction = b.TriggerRef.Direction.ToString(),
                    fingers = b.TriggerRef.Fingers
                },
                triggerLabel = b.TriggerRef.Kind == TriggerKind.Gesture
                    ? "Gesture • " + GestureLabel(b.TriggerRef.GestureId)
                    : b.TriggerRef.ToString(),
                macroId = b.MacroId,
                macroName = macro?.Name ?? (b.MacroId + " • unresolved"),
                macroKind = macro?.Kind.ToString() ?? "",
                condition = new
                {
                    kind = b.ContextCondition.Kind.ToString(),
                    application = b.ContextCondition.Application == null
                        ? null
                        : new
                        {
                            kind = b.ContextCondition.Application.Kind.ToString(),
                            value = b.ContextCondition.Application.Value
                        },
                    classId = b.ContextCondition.ClassId
                },
                conditionLabel = ConditionLabel(b.ContextCondition),
                priority = b.Priority,
                enabled = b.Enabled,
                reviewRequired = b.ReviewRequired,
                reviewReason = b.ReviewReason,
                conflict,
                conflictText = conflict ? "CONFLICT: will not run" : (b.ReviewRequired ? b.ReviewReason : "")
            };
        }).ToArray();

        var regionTapAdvisory = Enumerable.Range(1, 6).Where(region =>
        {
            var taps = doc.Bindings.Where(b => b.Enabled && b.TriggerRef.Kind == TriggerKind.RegionTap && b.TriggerRef.Region == region).ToArray();
            return taps.Any(b => b.TriggerRef.Count == 1) && taps.Any(b => b.TriggerRef.Count >= 2);
        }).ToArray();

        var classDtos = doc.Classes.Select(c => new
        {
            id = c.Id,
            name = c.Name,
            members = c.Members.Select(m => new { kind = m.Kind.ToString(), value = m.Value }).ToArray()
        }).ToArray();

        var templateDtos = doc.Templates.Select(t => new
        {
            id = t.Id,
            name = t.Name,
            classId = t.ClassId,
            description = t.Description,
            suggestedSteps = t.SuggestedSteps.ToArray()
        }).ToArray();

        var resolvedHybridZones = HybridSurfacePolicy.ResolveAllZoneModes(settings);
        var sleepingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var zk in HybridSurfacePolicy.ConfigurableZones)
        {
            if (resolvedHybridZones[zk] == "Aktif") { sleepingCounts[zk] = 0; continue; }
            int count = zk switch
            {
                "K1" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.CornerTap or TriggerKind.CornerPull && b.TriggerRef.Region == 1),
                "K2" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.CornerTap or TriggerKind.CornerPull && b.TriggerRef.Region == 2),
                "K3" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.CornerTap or TriggerKind.CornerPull && b.TriggerRef.Region == 3),
                "K4" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.CornerTap or TriggerKind.CornerPull && b.TriggerRef.Region == 4),
                "SolKenar" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.EdgeSwipe or TriggerKind.EdgeTap or TriggerKind.EdgeHold && b.TriggerRef.Edge == TouchpadEdge.Left),
                "SagKenar" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.EdgeSwipe or TriggerKind.EdgeTap or TriggerKind.EdgeHold && b.TriggerRef.Edge == TouchpadEdge.Right),
                "UstOrta" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.EdgeSwipe or TriggerKind.EdgeTap or TriggerKind.EdgeHold && b.TriggerRef.Edge == TouchpadEdge.Top),
                "AltOrta" => doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.EdgeSwipe or TriggerKind.EdgeTap or TriggerKind.EdgeHold && b.TriggerRef.Edge == TouchpadEdge.Bottom),
                _ => 0
            };
            sleepingCounts[zk] = count;
        }
        int sleepingGridBindings = doc.Bindings.Count(b => b.Enabled && b.TriggerRef.Kind is TriggerKind.RegionTap or TriggerKind.RegionHold or TriggerKind.RegionFlick);

        return new
        {
            bindings = bindingDtos,
            macros = macroDtos,
            macroGroups = macroGroupDtos,
            gestures = gestureDtos,
            classes = classDtos,
            templates = templateDtos,
            edgeModes = new
            {
                left = EdgeModePolicy.ResolveLeftEdgeMode(settings),
                bottom = EdgeModePolicy.ResolveBottomEdgeMode(settings),
                right = EdgeModePolicy.ResolveRightEdgeMode(settings.sag_kenar_modu),
                top = EdgeModePolicy.ResolveTopEdgeMode(settings.ust_kenar_modu)
            },
            edgeSliders = settings.kenar_cubuklari != null
                ? new Dictionary<string, string>(settings.kenar_cubuklari, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
            edgeAudioTargets = settings.kenar_ses_hedefleri != null
                ? new Dictionary<string, string>(settings.kenar_ses_hedefleri, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
            edgeMicTargets = settings.kenar_mikrofon_hedefleri != null
                ? new Dictionary<string, string>(settings.kenar_mikrofon_hedefleri, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
            activeAudioApps = MediaSystemProvider.ListActiveAudioProcesses(0),
            activeMicApps = MediaSystemProvider.ListActiveAudioProcesses(1),
            sliders = SliderTargetStore.DefaultStore().List().Select(SliderAdapter.ToDto).ToArray(),
            flags = new
            {
                tik_engelleme = settings.tik_engelleme,
                fiziksel_tik_engelleme = ClickBlockPolicy.ResolvePhysicalClickBlock(settings),
                bloke_jestleri = settings.bloke_jestleri,
                uc_parmak_modu = ThreeFingerModePolicy.Resolve(settings.uc_parmak_modu)
            },
            regionTapAdvisory,
            disabledRegions = DisabledRegionPolicy.Normalize(settings.kapali_bolgeler),
            surfaceMode = HybridSurfacePolicy.ResolveSurfaceMode(settings.yuzey_modu),
            hybrid = new
            {
                handedness = HybridSurfacePolicy.ResolveHandedness(settings.hibrit_el),
                bottomPhysicalClick = HybridSurfacePolicy.ResolveBottomPhysicalClick(settings),
                primaryRailVolume = HybridSurfacePolicy.ResolvePrimaryRailVolume(settings),
                secondaryRailOptIn = HybridSurfacePolicy.ResolveSecondaryRailOptIn(settings),
                drawTrigger = HybridSurfacePolicy.ResolveDrawTrigger(settings.hibrit_cizim_tetigi),
                zoneModes = resolvedHybridZones,
                sleepingCounts,
                sleepingGridBindings,
                layout = HybridFrameLayoutPolicy.Normalize(settings.hibrit_cerceve_duzeni)
            }
        };
    }

    public Task<object?> HandleAsync(string method, JsonElement? payload)
    {
        return method switch
        {
            "map.getSnapshot" => GetSnapshotAsync(payload),
            "map.saveBinding" => SaveBindingAsync(payload),
            "map.deleteBinding" => DeleteBindingAsync(payload),
            "map.explainTrigger" => ExplainTriggerAsync(payload),
            "map.saveClass" => SaveClassAsync(payload),
            "map.deleteClass" => DeleteClassAsync(payload),
            "map.removeClassMember" => RemoveClassMemberAsync(payload),
            "map.saveTemplate" => SaveTemplateAsync(payload),
            "map.deleteTemplate" => DeleteTemplateAsync(payload),
            "map.saveMacroGroup" => SaveMacroGroupAsync(payload),
            "map.deleteMacroGroup" => DeleteMacroGroupAsync(payload),
            "map.assignMacroGroup" => AssignMacroGroupAsync(payload),
            "map.setEdgeAudioTarget" => SetEdgeAudioTargetAsync(payload),
            "picker.start" => StartPickerAsync(payload),
            "picker.cancel" => CancelPickerAsync(),
            _ => throw new InvalidOperationException("Unknown map/picker method: " + method)
        };
    }

    private Task<object?> SetEdgeAudioTargetAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Kenar ses hedefi bekleniyor.");
        string edge = (GetString(obj, "edge") ?? "").Trim();
        if (edge is not ("Left" or "Right" or "Top" or "Bottom"))
            throw new InvalidOperationException("Invalid edge.");
        string kind = (GetString(obj, "kind") ?? "").Trim();
        if (kind is not ("AppAudio" or "MicVolume"))
            throw new InvalidOperationException("Invalid audio target type.");

        string rawTarget = (GetString(obj, "target") ?? "").Trim();
        if (rawTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            rawTarget = rawTarget[..^4].Trim();
        if (string.IsNullOrWhiteSpace(rawTarget))
            rawTarget = kind == "MicVolume" ? "system" : "foreground";

        AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            if (kind == "MicVolume")
            {
                model.kenar_mikrofon_hedefleri ??= new Dictionary<string, string>(StringComparer.Ordinal);
                model.kenar_mikrofon_hedefleri[edge] = rawTarget;
            }
            else
            {
                model.kenar_ses_hedefleri ??= new Dictionary<string, string>(StringComparer.Ordinal);
                model.kenar_ses_hedefleri[edge] = rawTarget;
            }
        });

        return Task.FromResult<object?>(BuildSnapshot(reload: false));
    }

    private Task<object?> GetSnapshotAsync(JsonElement? payload)
    {
        bool reload = payload.HasValue
            && payload.Value.ValueKind == JsonValueKind.Object
            && payload.Value.TryGetProperty("reload", out var r)
            && r.ValueKind == JsonValueKind.True;
        return Task.FromResult<object?>(BuildSnapshot(reload));
    }

    private Task<object?> SaveBindingAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Binding data is required.");
        if (!obj.TryGetProperty("trigger", out var trigEl))
            throw new InvalidOperationException("Select a trigger.");
        var trigger = ParseTrigger(trigEl);

        string macroId = GetString(obj, "macroId") ?? "";
        if (string.IsNullOrWhiteSpace(macroId))
            throw new InvalidOperationException("Select a macro.");

        var store = _storeFactory();
        var service = _serviceFactory();
        var settings = _settingsFactory();
        var availableMacros = service.AutomationDefinitions;
        store.Synchronize(settings, availableMacros);
        var doc = store.Snapshot();
        var macro = doc.Macros.SingleOrDefault(m => m.Id == macroId)
            ?? doc.Macros.SingleOrDefault(m => m.StoreId == macroId && m.Kind != ProfileMacroKind.LegacyShortcut)
            ?? throw new InvalidOperationException("Selected macro was not found in the profile.");

        bool enabled = !obj.TryGetProperty("enabled", out var enEl) || enEl.ValueKind != JsonValueKind.False;
        int priority = obj.TryGetProperty("priority", out var prEl) && prEl.TryGetInt32(out int pVal) ? pVal : 0;

        var availableGestures = store.AvailableGestures(settings);
        if (trigger.Kind == TriggerKind.Gesture && !availableGestures.Contains(trigger.GestureId))
        {
            var byName = doc.Gestures.FirstOrDefault(g =>
                string.Equals(g.Name, trigger.GestureId, StringComparison.OrdinalIgnoreCase)
                && availableGestures.Contains(g.Id));
            if (byName != null)
                trigger = TriggerRef.Gesture(byName.Id);
        }
        ProfileBindingsPage.ValidateBindingForSave(macro, trigger, enabled, availableMacros, availableGestures);

        string? editingId = GetString(obj, "id");
        if (!obj.TryGetProperty("condition", out var condEl))
            throw new InvalidOperationException("Binding condition is missing.");
        var condition = ParseCondition(condEl, doc);
        if (string.IsNullOrWhiteSpace(editingId) && condition.Kind == ContextKind.Global && macro.DefaultCondition != null)
            condition = macro.DefaultCondition;

        bool legacy = macro.Kind == ProfileMacroKind.LegacyShortcut;
        bool missingGesture = trigger.Kind == TriggerKind.Gesture && !availableGestures.Contains(trigger.GestureId);
        bool exists = availableMacros.Any(a => a.Id == macro.StoreId && MacroKindMapping.KindOf(a.Target.Technology) == macro.Kind);

        var binding = new BindingDefinition
        {
            Id = string.IsNullOrWhiteSpace(editingId) ? Guid.NewGuid().ToString("N") : editingId,
            TriggerRef = trigger,
            MacroId = macro.Id,
            ContextCondition = condition,
            Priority = priority,
            Enabled = enabled,
            ReviewRequired = legacy || missingGesture || !exists,
            ReviewReason = legacy ? "Legacy engine: review required" : missingGesture ? "Gesture unresolved" : !exists ? "Selected macro was deleted" : ""
        };

        store.SaveBinding(binding);
        Program.SettingsHost?.NotifyStateChanged();
        return Task.FromResult<object?>(new { savedId = binding.Id, snapshot = BuildSnapshot() });
    }

    private Task<object?> DeleteBindingAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Binding ID is required.");
        string id = GetString(obj, "id") ?? "";
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("Binding ID to delete is missing.");
        _storeFactory().DeleteBinding(id);
        Program.SettingsHost?.NotifyStateChanged();
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    private Task<object?> ExplainTriggerAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Trigger is required to explain.");
        if (!obj.TryGetProperty("trigger", out var trigEl))
            throw new InvalidOperationException("Select a trigger.");
        var trigger = ParseTrigger(trigEl);

        var store = _storeFactory();
        var settings = _settingsFactory();
        var doc = store.Snapshot();
        var context = ForegroundContextReader.Capture();
        var result = ProfileResolver.Resolve(doc, trigger, context, store.AvailableGestures(settings));
        return Task.FromResult<object?>(new
        {
            kind = result.Kind.ToString(),
            message = result.Message,
            foreground = ForegroundContextReader.Application(context)?.Value ?? context.Reason,
            selectedBindingId = result.Binding?.Id,
            selectedMacroName = result.Macro?.Name
        });
    }

    // Legacy App Groups — kept for backward compatibility.
    private Task<object?> SaveClassAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "App group data is required.");
        string name = (GetString(obj, "name") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Enter an app group name.");

        var store = _storeFactory();
        var doc = store.Snapshot();
        string? id = GetString(obj, "id");
        ApplicationClass cls;
        if (!string.IsNullOrWhiteSpace(id))
        {
            cls = doc.Classes.SingleOrDefault(c => c.Id == id)
                ?? throw new InvalidOperationException("App group not found.");
            cls.Name = name;
        }
        else
        {
            cls = new ApplicationClass { Name = name, Members = new() };
        }

        if (obj.TryGetProperty("members", out var membersEl) && membersEl.ValueKind == JsonValueKind.Array)
        {
            var members = new List<ApplicationIdentity>();
            foreach (var item in membersEl.EnumerateArray())
            {
                var identity = ParseIdentity(item);
                if (members.All(m => m.Key != identity.Key))
                    members.Add(identity);
            }
            cls.Members = members;
        }

        store.SaveClass(cls);
        return Task.FromResult<object?>(new { savedId = cls.Id, snapshot = BuildSnapshot() });
    }

    // Legacy App Groups — kept for backward compatibility.
    private Task<object?> DeleteClassAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "App group ID is required.");
        string id = GetString(obj, "id") ?? "";
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("Select an app group to delete.");
        _storeFactory().DeleteClass(id);
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    // Legacy App Groups — kept for backward compatibility.
    private Task<object?> RemoveClassMemberAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "App group member data is required.");
        string classId = GetString(obj, "classId") ?? "";
        if (string.IsNullOrWhiteSpace(classId))
            throw new InvalidOperationException("Select an app group.");

        var identity = ParseIdentity(obj);
        var store = _storeFactory();
        var doc = store.Snapshot();
        var cls = doc.Classes.SingleOrDefault(c => c.Id == classId)
            ?? throw new InvalidOperationException("App group not found.");
        cls.Members.RemoveAll(m => m.Key == identity.Key);
        store.SaveClass(cls);
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    // Legacy App Groups — kept for backward compatibility.
    private Task<object?> SaveTemplateAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Taslak verisi bekleniyor.");
        string classId = GetString(obj, "classId") ?? "";
        string name = (GetString(obj, "name") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(classId))
            throw new InvalidOperationException("Select an app group first.");
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Enter a draft name.");

        var store = _storeFactory();
        var doc = store.Snapshot();
        if (doc.Classes.All(c => c.Id != classId))
            throw new InvalidOperationException("Selected app group not found.");

        string? id = GetString(obj, "id");
        string description = GetString(obj, "description") ?? "";
        var steps = new List<string>();
        if (obj.TryGetProperty("suggestedSteps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in stepsEl.EnumerateArray())
            {
                if (s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()))
                    steps.Add(s.GetString()!.Trim());
            }
        }

        var template = new MacroTemplate
        {
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
            ClassId = classId,
            Name = name,
            Description = description,
            SuggestedSteps = steps
        };
        store.SaveTemplate(template);
        return Task.FromResult<object?>(new { savedId = template.Id, snapshot = BuildSnapshot() });
    }

    // Legacy App Groups — kept for backward compatibility.
    private Task<object?> DeleteTemplateAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Draft ID is required.");
        string id = GetString(obj, "id") ?? "";
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("Select a draft to delete.");
        _storeFactory().DeleteTemplate(id);
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    private Task<object?> StartPickerAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Picker request is required.");
        string purpose = GetString(obj, "purpose") ?? "bindingCondition";
        string? classId = GetString(obj, "classId");
        if (string.Equals(purpose, "classMember", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(classId))
            throw new InvalidOperationException("Select an app group first.");

        RunOnUiThread(() =>
        {
            var picker = EnsurePicker();
            lock (_pickerGate)
            {
                _pickerPurpose = purpose;
                _pickerClassId = classId;
                _pickerActive = true;
            }
            Program.SettingsHost?.SuspendForElementPicker(true);
            PickerMiniHudForm.UpdateSimple(
                "Ctrl + Click: Select application window",
                "Hold Ctrl and left-click the target app window · Esc: Cancel",
                onFinish: () => _ = CancelPickerAsync());
            picker.Arm();
        });

        return Task.FromResult<object?>(new { started = true, purpose });
    }

    private Task<object?> CancelPickerAsync()
    {
        RunOnUiThread(() =>
        {
            lock (_pickerGate)
            {
                _pickerActive = false;
            }
            _picker?.Cancel();
            Program.SettingsHost?.SuspendForElementPicker(false);
        });
        return Task.FromResult<object?>(new { cancelled = true });
    }

    private AltGrWindowPicker EnsurePicker()
    {
        if (_picker != null)
            return _picker;

        var picker = new AltGrWindowPicker();
        picker.PointSelected += (window, _) => HandlePickerSelected(window);
        picker.Notice += message => HandlePickerNotice(message);
        _picker = picker;
        return picker;
    }

    private void HandlePickerSelected(IntPtr window)
    {
        string purpose;
        string? classId;
        lock (_pickerGate)
        {
            if (!_pickerActive) return;
            _pickerActive = false;
            purpose = _pickerPurpose ?? "bindingCondition";
            classId = _pickerClassId;
        }

        Program.SettingsHost?.SuspendForElementPicker(false);

        try
        {
            var context = ForegroundContextReader.ForWindow(window);
            var identity = ForegroundContextReader.Application(context);
            if (identity == null)
            {
                Program.SettingsHost?.PostEvent("picker.finished", new
                {
                    purpose,
                    classId,
                    cancelled = false,
                    identity = (object?)null,
                    error = "Could not verify application identity; no exe-name condition was created. " + context.Reason
                });
                return;
            }

            if (string.Equals(purpose, "classMember", StringComparison.Ordinal))
            {
                var store = _storeFactory();
                var doc = store.Snapshot();
                var cls = doc.Classes.SingleOrDefault(c => c.Id == classId);
                if (cls == null)
                {
                    Program.SettingsHost?.PostEvent("picker.finished", new
                    {
                        purpose,
                        classId,
                        cancelled = false,
                        identity = new { kind = identity.Kind.ToString(), value = identity.Value },
                        error = "App group not found."
                    });
                    return;
                }

                if (cls.Members.All(m => m.Key != identity.Key))
                {
                    cls.Members.Add(identity);
                    store.SaveClass(cls);
                }

                Program.SettingsHost?.PostEvent("picker.finished", new
                {
                    purpose,
                    classId,
                    cancelled = false,
                    identity = new { kind = identity.Kind.ToString(), value = identity.Value },
                    error = (string?)null,
                    snapshot = BuildSnapshot()
                });
                return;
            }

            Program.SettingsHost?.PostEvent("picker.finished", new
            {
                purpose,
                classId,
                cancelled = false,
                identity = new { kind = identity.Kind.ToString(), value = identity.Value },
                error = (string?)null
            });
        }
        catch (Exception ex)
        {
            Program.SettingsHost?.PostEvent("picker.finished", new
            {
                purpose,
                classId,
                cancelled = false,
                identity = (object?)null,
                error = ex.Message
            });
        }
    }

    private void HandlePickerNotice(string message)
    {
        if (_picker?.IsArmed == true)
            return;

        string purpose;
        string? classId;
        lock (_pickerGate)
        {
            if (!_pickerActive) return;
            _pickerActive = false;
            purpose = _pickerPurpose ?? "bindingCondition";
            classId = _pickerClassId;
        }

        Program.SettingsHost?.SuspendForElementPicker(false);
        Program.SettingsHost?.PostEvent("picker.finished", new
        {
            purpose,
            classId,
            cancelled = true,
            identity = (object?)null,
            error = string.IsNullOrWhiteSpace(message) ? null : message
        });
    }

    private static void RunOnUiThread(Action action)
    {
        var canvas = Program.Tuval;
        if (canvas != null && !canvas.IsDisposed && canvas.IsHandleCreated && canvas.InvokeRequired)
            canvas.Invoke(action);
        else
            action();
    }

    private static ContextCondition ParseCondition(JsonElement el, ProfileDocument doc)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Invalid condition object.");

        string? kindRaw = GetString(el, "kind");
        if (!Enum.TryParse<ContextKind>(kindRaw, ignoreCase: true, out var kind))
            throw new InvalidOperationException("Invalid condition type: " + (kindRaw ?? ""));

        if (kind == ContextKind.Global)
            return new ContextCondition(ContextKind.Global);

        if (kind == ContextKind.ForegroundApplication)
        {
            if (!el.TryGetProperty("application", out var appEl) || appEl.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Pick the target app with Ctrl+Click for this condition.");
            var identity = ParseIdentity(appEl);
            return new ContextCondition(ContextKind.ForegroundApplication, identity);
        }

        if (kind == ContextKind.ForegroundApplicationClass)
        {
            string classId = GetString(el, "classId") ?? "";
            if (string.IsNullOrWhiteSpace(classId) || doc.Classes.All(c => c.Id != classId))
                throw new InvalidOperationException("Select a valid app group for this condition.");
            return new ContextCondition(ContextKind.ForegroundApplicationClass, null, classId);
        }

        throw new InvalidOperationException("Unsupported condition type.");
    }

    private static ApplicationIdentity ParseIdentity(JsonElement el)
    {
        var kind = ParseEnum<ApplicationIdentityKind>(GetString(el, "kind"), "application identity type");
        string value = (GetString(el, "value") ?? "").Trim();
        var identity = new ApplicationIdentity(kind, value);
        if (!identity.IsValid)
            throw new InvalidOperationException("Invalid application identity.");
        return identity;
    }

    private Task<object?> SaveMacroGroupAsync(JsonElement? payload)
    {
        var el = RequireObject(payload, "Macro group data is required.");
        var store = _storeFactory();
        string? id = GetString(el, "id");
        string name = (GetString(el, "name") ?? "").Trim();
        var group = new MacroGroup
        {
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
            Name = name,
            Locked = false
        };
        store.SaveMacroGroup(group);
        return Task.FromResult<object?>(new { savedId = group.Id, snapshot = BuildSnapshot() });
    }

    private Task<object?> DeleteMacroGroupAsync(JsonElement? payload)
    {
        var el = RequireObject(payload, "Macro group ID is required.");
        string id = (GetString(el, "id") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("Macro group ID is required.");
        _storeFactory().DeleteMacroGroup(id);
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    private Task<object?> AssignMacroGroupAsync(JsonElement? payload)
    {
        var el = RequireObject(payload, "Macro assignment data is required.");
        string macroId = (GetString(el, "macroId") ?? "").Trim();
        if (string.IsNullOrWhiteSpace(macroId))
            throw new InvalidOperationException("Macro ID is required.");
        string groupId = GetString(el, "groupId") ?? "";
        _storeFactory().AssignMacroGroup(macroId, groupId);
        return Task.FromResult<object?>(new { snapshot = BuildSnapshot() });
    }

    private static string KindLabel(ProfileMacroKind k) => k switch
    {
        ProfileMacroKind.System => "System",
        ProfileMacroKind.Windows => "Windows",
        ProfileMacroKind.Electron => "Electron",
        ProfileMacroKind.LegacyShortcut => "Legacy shortcut",
        _ => k.ToString()
    };
}
