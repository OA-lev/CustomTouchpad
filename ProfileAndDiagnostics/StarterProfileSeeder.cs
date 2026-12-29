#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomTouchpad;

/// <summary>
/// Yeni ve boş profiller için düşük riskli, odak çalmayan varsayılan başlangıç makroları ve bağlarını kurar.
/// Mevcut kullanıcı profillerine kesinlikle dokunmaz.
/// </summary>
internal static class StarterProfileSeeder
{
    private static readonly (int Region, string BlueprintId, string BindingId)[] StarterBlueprintHolds =
    {
        (3, "music.play_pause", "starter-hold-3-play-pause"),
        (2, "meeting.mic_mute", "starter-hold-2-mic-mute"),
        (1, "music.now_playing", "starter-hold-1-now-playing"),
        (6, "music.duck_toggle", "starter-hold-6-duck-toggle")
    };

    private const string StarterHold4BindingId = "starter-hold-4-test";
    private const string StarterHold5BindingId = "starter-hold-5-pause";

    internal static bool IsStarterMacroId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (WindowsMacroService.IsBuiltInProtected(id)) return true;
        foreach (var entry in StarterBlueprintHolds)
        {
            if (string.Equals(BlueprintCatalog.CompiledMacroId(entry.BlueprintId), id, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool IsStarterBindingId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (string.Equals(id, StarterHold4BindingId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, StarterHold5BindingId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        foreach (var entry in StarterBlueprintHolds)
        {
            if (string.Equals(entry.BindingId, id, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool TrySeedFreshProfile(WindowsMacroService service, ProfileStore profile)
    {
        if (AyarlarYoneticisi.YazmaEngelli) return false;
        if (service.LoadError != null || profile.Error != null) return false;

        var settings = AyarlarYoneticisi.KopyaAl();
        if (settings.baslangic_varsayilanlari_uygulandi) return false;

        service.EnsureBuiltInTouchpadTestMacro();
        profile.Initialize(settings, service);
        profile.Synchronize(settings, service.AutomationDefinitions);
        var doc = profile.Snapshot();

        int userMacros = service.AutomationDefinitions.Count(m => !WindowsMacroService.IsBuiltInProtected(m.Id));
        bool isExistingUser =
            userMacros > 0
            || doc.Bindings.Count > 0
            || doc.Gestures.Count > 0
            || settings.ozel_sablonlar.Count > 0
            || settings.uygulamalar.Count > 0
            || settings.yuzey_kurulum_tamam
            || HybridSurfacePolicy.HasExistingUserProfile(settings, userMacros, doc.Bindings.Count, settings.ozel_sablonlar.Count);

        if (isExistingUser)
        {
            AyarlarYoneticisi.GuncelleVeKaydet(model =>
            {
                model.baslangic_varsayilanlari_uygulandi = true;
                model.giris_rehberi_kapatildi = true;
            });
            return false;
        }

        // Yeni / boş profil: odak çalmayan başlangıç makrolarını oluştur
        foreach (var entry in StarterBlueprintHolds)
        {
            var blueprint = BlueprintCatalog.FindBlueprint(entry.BlueprintId);
            if (blueprint == null) continue;
            string compiledId = BlueprintCatalog.CompiledMacroId(blueprint.Id);
            if (!service.AutomationDefinitions.Any(d => string.Equals(d.Id, compiledId, StringComparison.OrdinalIgnoreCase)))
            {
                var compiled = BlueprintCatalog.CompileAutomation(blueprint);
                service.Save(compiled);
            }
        }

        var edgeResult = AyarlarYoneticisi.GuncelleVeKaydet(model =>
        {
            model.sag_kenar_modu = "Volume";
            EdgeModePolicy.ApplyLeftEdgeMode(model, "Brightness");
            EdgeModePolicy.ApplyBottomEdgeMode(model, "CustomMacro");
            model.ust_kenar_modu = null;
            model.bloke_jestleri = false;
            model.tik_engelleme = true;
            model.fiziksel_tik_engelleme = false;
            model.baslangic_varsayilanlari_uygulandi = true;
        });

        if (!edgeResult.Basarili)
            return false;

        var updatedSettings = AyarlarYoneticisi.KopyaAl();
        profile.Synchronize(updatedSettings, service.AutomationDefinitions);
        doc = profile.Snapshot();

        string? ResolveProfileMacroId(string storeId)
            => doc.Macros.FirstOrDefault(m =>
                m.Kind == ProfileMacroKind.System
                && string.Equals(m.StoreId, storeId, StringComparison.OrdinalIgnoreCase))?.Id;

        void TryAddHoldBinding(string bindingId, int region, string storeId)
        {
            var trigger = TriggerRef.Hold(region);
            if (doc.Bindings.Any(b => b.Enabled && b.TriggerRef == trigger && b.ContextCondition.Kind == ContextKind.Global))
                return;
            string? profileMacroId = ResolveProfileMacroId(storeId);
            if (string.IsNullOrEmpty(profileMacroId)) return;

            profile.SaveBinding(new BindingDefinition
            {
                Id = bindingId,
                TriggerRef = trigger,
                MacroId = profileMacroId,
                ContextCondition = new ContextCondition(ContextKind.Global),
                Enabled = true,
                Priority = 0,
                MigrationTrigger = ""
            });
            doc = profile.Snapshot();
        }

        // Kullanıcı tercihi: Sol-alt basılı tutma = Test/Tanı, Orta-alt basılı tutma = Duraklat/Uyandır
        TryAddHoldBinding(StarterHold4BindingId, 4, WindowsMacroService.BuiltInTouchpadTestId);
        TryAddHoldBinding(StarterHold5BindingId, 5, WindowsMacroService.BuiltInAppTogglePauseId);

        foreach (var entry in StarterBlueprintHolds)
        {
            string compiledId = BlueprintCatalog.CompiledMacroId(entry.BlueprintId);
            TryAddHoldBinding(entry.BindingId, entry.Region, compiledId);
        }

        return true;
    }
}
