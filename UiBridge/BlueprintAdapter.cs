#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static CustomTouchpad.BridgeJsonHelpers;

namespace CustomTouchpad;

internal sealed class BlueprintAdapter
{
    private readonly Func<ProfileStore> _storeFactory;
    private readonly Func<WindowsMacroService> _serviceFactory;
    private readonly Func<JsonVeriModeli> _settingsFactory;

    public BlueprintAdapter(
        Func<ProfileStore>? storeFactory = null,
        Func<WindowsMacroService>? serviceFactory = null,
        Func<JsonVeriModeli>? settingsFactory = null)
    {
        _storeFactory = storeFactory ?? (() => WindowsMacroRuntime.Profile);
        _serviceFactory = serviceFactory ?? (() => WindowsMacroRuntime.Service);
        _settingsFactory = settingsFactory ?? AyarlarYoneticisi.KopyaAl;
    }

    public Task<object?> HandleAsync(string method, JsonElement? payload) => method switch
    {
        "blueprint.list" => Task.FromResult<object?>(BuildSnapshot(
            payload.HasValue && payload.Value.ValueKind == JsonValueKind.Object
            && payload.Value.TryGetProperty("reload", out var r) && r.ValueKind == JsonValueKind.True)),
        "blueprint.test" => TestAsync(payload),
        "blueprint.install" => Task.FromResult<object?>(Install(payload)),
        "blueprint.installPack" => Task.FromResult<object?>(InstallPack(payload)),
        "blueprint.uninstall" => Task.FromResult<object?>(Uninstall(payload)),
        "blueprint.uninstallPack" => Task.FromResult<object?>(UninstallPack(payload)),
        _ => throw new InvalidOperationException("Unknown blueprint method: " + method)
    };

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

        var macrosByStoreId = doc.Macros
            .Where(m => m.Kind == ProfileMacroKind.System)
            .GroupBy(m => m.StoreId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var globalUsedTriggers = new HashSet<TriggerRef>(
            doc.Bindings
                .Where(b => b.Enabled && b.ContextCondition.Kind == ContextKind.Global)
                .Select(b => b.TriggerRef));

        var systemMacrosById = service.AutomationDefinitions
            .Where(a => a.Target.Technology == AutomationTechnology.System)
            .GroupBy(a => a.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var blueprintDtos = new List<object>(BlueprintCatalog.Blueprints.Count);
        foreach (var bp in BlueprintCatalog.Blueprints)
        {
            string compiledId = BlueprintCatalog.CompiledMacroId(bp.Id);
            macrosByStoreId.TryGetValue(compiledId, out var profileMacro);
            systemMacrosById.TryGetValue(compiledId, out var savedMacro);
            Dictionary<string, string>? currentParams = null;
            bool hasManualEdits = false;
            if (savedMacro != null && BlueprintCatalog.TryExtractParameters(bp, savedMacro, out var extracted, out var manual))
            {
                currentParams = extracted;
                hasManualEdits = manual;
            }
            var existingBinding = profileMacro == null
                ? null
                : doc.Bindings.FirstOrDefault(b => b.MacroId == profileMacro.Id && b.Enabled);

            var recommendedRef = bp.RecommendedTrigger.ToTriggerRef();
            bool recommendedConflict = globalUsedTriggers.Contains(recommendedRef)
                && (existingBinding == null || existingBinding.TriggerRef != recommendedRef);
            var altRef = recommendedConflict
                ? BlueprintCatalog.FindAlternativeFreeTrigger(recommendedRef, doc.Bindings)
                : recommendedRef;

            blueprintDtos.Add(new
            {
                id = bp.Id,
                packId = bp.PackId,
                title = bp.Title,
                summary = bp.Summary,
                icon = bp.Icon,
                scope = bp.Scope.ToString(),
                stealsFocus = bp.StealsFocus,
                optionalInPack = bp.OptionalInPack,
                tags = bp.Tags,
                parameters = bp.Parameters.Select(p => new
                {
                    key = p.Key,
                    label = p.Label,
                    type = p.Type.ToString(),
                    defaultValue = p.DefaultValue,
                    min = p.Min,
                    max = p.Max,
                    step = p.Step,
                    unit = p.Unit,
                    options = p.Options?.Select(o => new { value = o.Value, label = o.Label }).ToArray()
                }).ToArray(),
                compiledMacroId = compiledId,
                installed = existingBinding != null,
                currentParams,
                hasManualEdits,
                boundBindingId = existingBinding?.Id,
                boundTriggerLabel = existingBinding?.TriggerRef.ToString(),
                boundTrigger = existingBinding == null ? null : TriggerDto(existingBinding.TriggerRef),
                recommendedTrigger = TriggerDto(recommendedRef, bp.RecommendedTrigger.DisplayLabel),
                recommendedConflict,
                alternativeTrigger = altRef == null ? null : TriggerDto(altRef)
            });
        }

        var packDtos = BlueprintCatalog.Packs.Select(pack =>
        {
            int totalCore = pack.BlueprintIds.Count(id => BlueprintCatalog.FindBlueprint(id)?.OptionalInPack == false);
            int installedCount = pack.BlueprintIds.Count(id =>
            {
                string cid = BlueprintCatalog.CompiledMacroId(id);
                return macrosByStoreId.TryGetValue(cid, out var pm)
                    && doc.Bindings.Any(b => b.MacroId == pm.Id && b.Enabled);
            });
            return new
            {
                id = pack.Id,
                title = pack.Title,
                subtitle = pack.Subtitle,
                category = pack.Category,
                priority = pack.Priority,
                blueprintIds = pack.BlueprintIds,
                installedCount,
                totalCoreCount = totalCore,
                totalCount = pack.BlueprintIds.Count
            };
        }).ToArray();

        return new
        {
            packs = packDtos,
            blueprints = blueprintDtos
        };
    }

    private async Task<object?> TestAsync(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Test edilecek taslak bilgisi bekleniyor.");
        string blueprintId = GetString(obj, "blueprintId") ?? "";
        var bp = BlueprintCatalog.FindBlueprint(blueprintId)
            ?? throw new InvalidOperationException("Blueprint not found: " + blueprintId);

        var overrides = ParseParams(obj) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        overrides["showHud"] = "false";
        var compiled = BlueprintCatalog.CompileAutomation(bp, overrides, "bp-test-" + Guid.NewGuid().ToString("N")[..8]);
        var service = _serviceFactory();
        using var cts = new CancellationTokenSource(8000);
        var result = await service.RunInteractiveAsync(compiled, cts.Token);
        bool ok = result.Status is AutomationStatus.Verified or AutomationStatus.Dispatched;
        return new
        {
            ok,
            status = result.Status.ToString(),
            message = string.IsNullOrWhiteSpace(result.Message)
                ? (ok ? "Blueprint test ran successfully." : "Blueprint failed to run.")
                : result.Message
        };
    }

    private object Install(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Kurulacak taslak bilgisi bekleniyor.");
        string blueprintId = GetString(obj, "blueprintId") ?? "";
        var bp = BlueprintCatalog.FindBlueprint(blueprintId)
            ?? throw new InvalidOperationException("Blueprint not found: " + blueprintId);

        var overrides = ParseParams(obj);
        string conflictMode = (GetString(obj, "conflictMode") ?? "alternative").Trim().ToLowerInvariant();
        TriggerRef? explicitTrigger = obj.TryGetProperty("trigger", out var trigEl) && trigEl.ValueKind == JsonValueKind.Object
            ? ParseTrigger(trigEl)
            : null;

        var outcome = InstallSingle(bp, overrides, explicitTrigger, conflictMode);
        Program.SettingsHost?.NotifyStateChanged();
        return new
        {
            blueprintId = bp.Id,
            installedMacroId = outcome.MacroId,
            bindingId = outcome.BindingId,
            triggerLabel = outcome.TriggerLabel,
            skipped = outcome.Skipped,
            reason = outcome.Reason,
            snapshot = BuildSnapshot()
        };
    }

    private object InstallPack(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Kurulacak paket bilgisi bekleniyor.");
        string packId = GetString(obj, "packId") ?? "";
        var pack = BlueprintCatalog.FindPack(packId)
            ?? throw new InvalidOperationException("Pack not found: " + packId);

        string conflictMode = (GetString(obj, "conflictMode") ?? "alternative").Trim().ToLowerInvariant();
        var overrides = ParseParams(obj);

        List<string> targetIds;
        if (obj.TryGetProperty("blueprintIds", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
        {
            targetIds = idsEl.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString() ?? "")
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
        }
        else
        {
            targetIds = pack.BlueprintIds
                .Where(id => BlueprintCatalog.FindBlueprint(id)?.OptionalInPack == false)
                .ToList();
        }

        int installedCount = 0;
        int skippedCount = 0;
        var items = new List<object>(targetIds.Count);
        foreach (string id in targetIds)
        {
            var bp = BlueprintCatalog.FindBlueprint(id);
            if (bp == null) continue;
            var outcome = InstallSingle(bp, overrides, null, conflictMode);
            if (outcome.Skipped) skippedCount++;
            else installedCount++;
            items.Add(new
            {
                blueprintId = bp.Id,
                installedMacroId = outcome.MacroId,
                bindingId = outcome.BindingId,
                triggerLabel = outcome.TriggerLabel,
                skipped = outcome.Skipped,
                reason = outcome.Reason
            });
        }

        Program.SettingsHost?.NotifyStateChanged();
        return new
        {
            packId = pack.Id,
            installedCount,
            skippedCount,
            items,
            snapshot = BuildSnapshot()
        };
    }

    private object Uninstall(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Blueprint ID to remove is required.");
        string blueprintId = GetString(obj, "blueprintId") ?? "";
        if (string.IsNullOrWhiteSpace(blueprintId))
            throw new InvalidOperationException("Blueprint ID cannot be empty.");

        bool removed = UninstallSingle(blueprintId);
        Program.SettingsHost?.NotifyStateChanged();
        return new
        {
            uninstalledId = blueprintId,
            removed,
            snapshot = BuildSnapshot()
        };
    }

    private object UninstallPack(JsonElement? payload)
    {
        var obj = RequireObject(payload, "Pack ID to remove is required.");
        string packId = GetString(obj, "packId") ?? "";
        var pack = BlueprintCatalog.FindPack(packId)
            ?? throw new InvalidOperationException("Pack not found: " + packId);

        int removedCount = 0;
        foreach (string bpId in pack.BlueprintIds)
        {
            if (UninstallSingle(bpId))
                removedCount++;
        }

        Program.SettingsHost?.NotifyStateChanged();
        return new
        {
            packId = pack.Id,
            removedCount,
            snapshot = BuildSnapshot()
        };
    }

    private sealed record InstallOutcome(string MacroId, string? BindingId, string? TriggerLabel, bool Skipped, string? Reason);

    private InstallOutcome InstallSingle(
        MacroBlueprint bp,
        IReadOnlyDictionary<string, string>? overrides,
        TriggerRef? explicitTrigger,
        string conflictMode)
    {
        var store = _storeFactory();
        var service = _serviceFactory();
        var settings = _settingsFactory();

        string compiledId = BlueprintCatalog.CompiledMacroId(bp.Id);
        var initialDoc = store.Snapshot();
        var existingProfileMacro = initialDoc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == compiledId);
        var existingForMacro = existingProfileMacro == null
            ? null
            : initialDoc.Bindings.FirstOrDefault(b => b.MacroId == existingProfileMacro.Id);
        var desiredTrigger = explicitTrigger ?? bp.RecommendedTrigger.ToTriggerRef();

        var initialConflicts = initialDoc.Bindings.Where(b =>
            b.Enabled
            && b.Id != existingForMacro?.Id
            && b.ContextCondition.Kind == ContextKind.Global
            && b.TriggerRef == desiredTrigger).ToList();

        TriggerRef finalTrigger = desiredTrigger;
        if (initialConflicts.Count > 0)
        {
            if (conflictMode == "skip")
                return new InstallOutcome(compiledId, existingForMacro?.Id, null, true, "Skipped because this trigger is already in use.");

            if (conflictMode != "overwrite")
            {
                var free = BlueprintCatalog.FindAlternativeFreeTrigger(desiredTrigger, initialDoc.Bindings);
                if (free == null)
                    return new InstallOutcome(compiledId, existingForMacro?.Id, null, true, "No free alternative trigger found.");
                finalTrigger = free;
            }
        }

        var previousMacro = service.AutomationDefinitions
            .FirstOrDefault(a => a.Target.Technology == AutomationTechnology.System && string.Equals(a.Id, compiledId, StringComparison.Ordinal));
        bool shouldSaveMacro = true;
        AutomationMacroDefinition? compiledToSave = null;
        if (previousMacro != null)
        {
            BlueprintCatalog.TryExtractParameters(bp, previousMacro, out var savedParams, out bool hasManualEdits);
            if (hasManualEdits)
            {
                shouldSaveMacro = false;
            }
            else
            {
                var merged = new Dictionary<string, string>(savedParams, StringComparer.OrdinalIgnoreCase);
                if (overrides != null)
                {
                    foreach (var kv in overrides)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                            merged[kv.Key] = kv.Value.Trim();
                    }
                }
                compiledToSave = BlueprintCatalog.CompileAutomation(bp, merged);
            }
        }
        else
        {
            compiledToSave = BlueprintCatalog.CompileAutomation(bp, overrides);
        }

        if (shouldSaveMacro)
            service.Save(compiledToSave!);

        try
        {
            store.Synchronize(settings, service.AutomationDefinitions);
            var doc = store.Snapshot();

            var profileMacro = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == compiledId)
                ?? throw new InvalidOperationException("Compiled blueprint macro was not found in the profile catalog.");

            if (conflictMode == "overwrite")
            {
                var conflictingGlobals = doc.Bindings.Where(b =>
                    b.Enabled
                    && b.Id != existingForMacro?.Id
                    && b.ContextCondition.Kind == ContextKind.Global
                    && b.TriggerRef == desiredTrigger).ToList();

                foreach (var conflict in conflictingGlobals)
                {
                    store.SaveBinding(new BindingDefinition
                    {
                        Id = conflict.Id,
                        TriggerRef = conflict.TriggerRef,
                        MacroId = conflict.MacroId,
                        ContextCondition = conflict.ContextCondition,
                        Priority = conflict.Priority,
                        Enabled = false,
                        ReviewRequired = conflict.ReviewRequired,
                        ReviewReason = conflict.ReviewReason
                    });
                }
            }

            var binding = new BindingDefinition
            {
                Id = existingForMacro?.Id ?? Guid.NewGuid().ToString("N"),
                TriggerRef = finalTrigger,
                MacroId = profileMacro.Id,
                ContextCondition = new ContextCondition(ContextKind.Global),
                Priority = existingForMacro?.Priority ?? 0,
                Enabled = true,
                ReviewRequired = false,
                ReviewReason = ""
            };
            store.SaveBinding(binding);
            return new InstallOutcome(compiledId, binding.Id, finalTrigger.ToString(), false, null);
        }
        catch
        {
            if (shouldSaveMacro)
            {
                try
                {
                    if (previousMacro != null)
                        service.Save(previousMacro);
                    else
                        service.Delete(AutomationTechnology.System, compiledId);
                }
                catch
                {
                }
            }
            throw;
        }
    }

    private bool UninstallSingle(string blueprintId)
    {
        var store = _storeFactory();
        var service = _serviceFactory();
        var settings = _settingsFactory();
        string compiledId = BlueprintCatalog.CompiledMacroId(blueprintId);

        store.Synchronize(settings, service.AutomationDefinitions);
        var doc = store.Snapshot();

        bool removedAny = false;
        var profileMacro = doc.Macros.FirstOrDefault(m => m.Kind == ProfileMacroKind.System && m.StoreId == compiledId);
        if (profileMacro != null)
        {
            foreach (var b in doc.Bindings.Where(b => b.MacroId == profileMacro.Id).ToList())
            {
                store.DeleteBinding(b.Id);
                removedAny = true;
            }
        }

        if (service.AutomationDefinitions.Any(a => a.Target.Technology == AutomationTechnology.System && a.Id == compiledId))
        {
            service.Delete(AutomationTechnology.System, compiledId);
            removedAny = true;
        }

        store.Synchronize(settings, service.AutomationDefinitions);
        return removedAny;
    }

    private static object TriggerDto(TriggerRef t, string? labelOverride = null) => new
    {
        kind = t.Kind.ToString(),
        gestureId = t.GestureId,
        region = t.Region,
        count = t.Count,
        button = t.Button.ToString(),
        edge = t.Edge.ToString(),
        direction = t.Direction.ToString(),
        fingers = t.Fingers,
        displayLabel = string.IsNullOrWhiteSpace(labelOverride) ? t.ToString() : labelOverride
    };

    private static Dictionary<string, string>? ParseParams(JsonElement obj)
    {
        if (!obj.TryGetProperty("params", out var pEl) || pEl.ValueKind != JsonValueKind.Object)
            return null;
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in pEl.EnumerateObject())
        {
            dict[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? "",
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => prop.Value.GetRawText(),
                _ => ""
            };
        }
        return dict;
    }
}
