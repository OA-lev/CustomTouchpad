import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall } from "../bridge/client";
import type {
  BlueprintSnapshotDto,
  CalismaModu,
  MacroListSnapshot,
  MacroSummaryDto,
  MapZoneSelection,
  NavTabId,
  SurfaceMode,
  ThemePreference
} from "../bridge/types";
import { useI18n } from "../i18n";

export interface CommandPaletteTarget {
  tab: NavTabId;
  mapSub?: "map" | "classes";
  mapSelection?: MapZoneSelection;
  macroSub?: "macros" | "examples" | "blueprints" | "classes";
  toolsSub?: "clipboard" | "sound";
  openMacroId?: string;
}

interface CommandPaletteProps {
  open: boolean;
  currentMode: CalismaModu;
  currentSurfaceMode?: SurfaceMode;
  onClose: () => void;
  onNavigate: (target: CommandPaletteTarget) => void;
  onSetMode: (mode: CalismaModu) => void;
  onSetSurfaceMode?: (mode: SurfaceMode) => void;
  onSetTheme: (tema: ThemePreference) => void;
  onReloadSettings: () => void;
  onOpenClassicUi: () => void;
  onOpenLogsFolder: () => void;
}

interface PaletteCommand {
  id: string;
  category: string;
  title: string;
  subtitle?: string;
  keywords?: string;
  run: () => void;
}

export function CommandPalette({
  open,
  currentMode,
  currentSurfaceMode = "TamYuzey",
  onClose,
  onNavigate,
  onSetMode,
  onSetSurfaceMode,
  onSetTheme,
  onReloadSettings,
  onOpenClassicUi,
  onOpenLogsFolder
}: CommandPaletteProps) {
  const { t } = useI18n();
  const [query, setQuery] = useState("");
  const [selectedIdx, setSelectedIdx] = useState(0);
  const [macros, setMacros] = useState<MacroSummaryDto[]>([]);
  const [blueprints, setBlueprints] = useState<{ id: string; title: string; subtitle: string }[]>([]);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const backdropDownRef = useRef(false);

  useEffect(() => {
    if (!open) return;
    setQuery("");
    setSelectedIdx(0);
    window.setTimeout(() => inputRef.current?.focus(), 0);

    let alive = true;
    Promise.all([
      bridgeCall<MacroListSnapshot>("macro.list").catch(() => null),
      bridgeCall<BlueprintSnapshotDto>("blueprint.list").catch(() => null)
    ]).then(([macroRes, bpRes]) => {
      if (!alive) return;
      setMacros(macroRes?.macros ?? []);
      const entries: { id: string; title: string; subtitle: string }[] = [];
      for (const pack of bpRes?.packs ?? []) {
        entries.push({ id: `pack:${pack.id}`, title: pack.title, subtitle: `${pack.category} pack` });
      }
      for (const bp of bpRes?.blueprints ?? []) {
        entries.push({ id: `bp:${bp.id}`, title: bp.title, subtitle: bp.summary });
      }
      setBlueprints(entries);
    });

    return () => {
      alive = false;
    };
  }, [open]);

  const commands = useMemo<PaletteCommand[]>(() => {
    const nav = (target: CommandPaletteTarget) => () => {
      onClose();
      onNavigate(target);
    };

    const items: PaletteCommand[] = [
      { id: "nav-overview", category: t("cmdp.cat.screen"), title: t("nav.overview"), subtitle: t("cmdp.sub.overview"), keywords: "home overview status genel bakis ana", run: nav({ tab: "overview" }) },
      { id: "nav-map", category: t("cmdp.cat.screen"), title: t("nav.map"), subtitle: t("cmdp.sub.map"), keywords: "touchpad map zone bindings harita bolge", run: nav({ tab: "map", mapSub: "map" }) },
      { id: "nav-map-classes", category: t("cmdp.cat.screen"), title: t("cmdp.title.groups"), subtitle: t("cmdp.sub.groups"), keywords: "group folder category macro grup klasor", run: nav({ tab: "macros", macroSub: "classes" }) },
      { id: "nav-gestures", category: t("cmdp.cat.screen"), title: t("nav.gestures"), subtitle: t("cmdp.sub.gestures"), keywords: "gesture draw train studio hareket cizim jest", run: nav({ tab: "gestures" }) },
      { id: "nav-macros", category: t("cmdp.cat.screen"), title: t("cmdp.title.macros"), subtitle: t("cmdp.sub.macros"), keywords: "macro block automation editor makro blok", run: nav({ tab: "macros", macroSub: "macros" }) },
      { id: "nav-blueprints", category: t("cmdp.cat.screen"), title: t("cmdp.title.blueprints"), subtitle: t("cmdp.sub.blueprints"), keywords: "pack blueprint template starter hazir paket", run: nav({ tab: "macros", macroSub: "blueprints" }) },
      { id: "nav-templates", category: t("cmdp.cat.screen"), title: t("nav.targets"), subtitle: t("cmdp.sub.targets"), keywords: "image target template png button capture gorsel hedef", run: nav({ tab: "targets" }) },
      { id: "nav-clipboard", category: t("cmdp.cat.tools"), title: t("cmdp.title.clipboard"), subtitle: t("cmdp.sub.clipboard"), keywords: "clipboard slot copy paste pano yuva", run: nav({ tab: "tools", toolsSub: "clipboard" }) },
      { id: "nav-sound", category: t("cmdp.cat.tools"), title: t("cmdp.title.sound"), subtitle: t("cmdp.sub.sound"), keywords: "soundboard audio vb-cable clips ses paneli", run: nav({ tab: "tools", toolsSub: "sound" }) },
      { id: "nav-settings", category: t("cmdp.cat.screen"), title: t("nav.settings"), subtitle: t("cmdp.sub.settings"), keywords: "settings theme tray startup ayarlar tema dil", run: nav({ tab: "settings" }) },
      { id: "nav-diagnostics", category: t("cmdp.cat.screen"), title: t("nav.diagnostics"), subtitle: t("cmdp.sub.diag"), keywords: "log trace diagnostic events gunluk tani", run: nav({ tab: "diagnostics" }) },

      { id: "mode-pause", category: t("cmdp.cat.mode"), title: t("cmdp.title.modePause"), subtitle: currentMode === "Duraklatildi" ? t("cmdp.currentMode") : t("cmdp.sub.modePause"), keywords: "pause stop idle duraklat", run: () => { onClose(); onSetMode("Duraklatildi"); } },
      { id: "mode-diag", category: t("cmdp.cat.mode"), title: t("cmdp.title.modeDiag"), subtitle: currentMode === "Tani" ? t("cmdp.currentMode") : t("cmdp.sub.modeDiag"), keywords: "diagnostic test safe tani", run: () => { onClose(); onSetMode("Tani"); } },
      { id: "mode-cmd", category: t("cmdp.cat.mode"), title: t("cmdp.title.modeCmd"), subtitle: currentMode === "Etkin" ? t("cmdp.currentMode") : t("cmdp.sub.modeCmd"), keywords: "command active run komut etkin", run: () => { onClose(); onSetMode("Etkin"); } },
      { id: "surface-full", category: t("cmdp.cat.surface"), title: t("cmdp.title.surfaceFull"), subtitle: currentSurfaceMode === "TamYuzey" ? t("cmdp.activeLayout") : t("cmdp.sub.surfaceFull"), keywords: "full surface 3x2 grid tam yuzey", run: () => { onClose(); onSetSurfaceMode?.("TamYuzey"); } },
      { id: "surface-hybrid", category: t("cmdp.cat.surface"), title: t("cmdp.title.surfaceHybrid"), subtitle: currentSurfaceMode === "HibritCerceve" ? t("cmdp.activeLayout") : t("cmdp.sub.surfaceHybrid"), keywords: "hybrid frame edge mouse hibrit cerceve", run: () => { onClose(); onSetSurfaceMode?.("HibritCerceve"); } },

      { id: "act-reload", category: t("cmdp.cat.maint"), title: t("settings.startup.reload"), subtitle: t("cmdp.sub.reload"), keywords: "reload refresh settings yenile", run: () => { onClose(); onReloadSettings(); } },
      { id: "act-classic", category: t("cmdp.cat.maint"), title: t("cmdp.title.classic"), subtitle: t("cmdp.sub.classic"), keywords: "classic winforms legacy klasik", run: () => { onClose(); onOpenClassicUi(); } },
      { id: "act-logs-dir", category: t("cmdp.cat.maint"), title: t("cmdp.title.logsDir"), subtitle: t("cmdp.sub.logsDir"), keywords: "logs folder explorer gunluk klasor", run: () => { onClose(); onOpenLogsFolder(); } },

      { id: "theme-kitre", category: t("cmdp.cat.theme"), title: t("cmdp.title.themeDark"), keywords: "theme dark koyu tema", run: () => { onClose(); onSetTheme("Koyu"); } },
      { id: "theme-ahar", category: t("cmdp.cat.theme"), title: t("cmdp.title.themeLight"), keywords: "theme light acik tema", run: () => { onClose(); onSetTheme("Acik"); } },
      { id: "theme-sys", category: t("cmdp.cat.theme"), title: t("cmdp.title.themeSystem"), keywords: "theme system windows sistem tema", run: () => { onClose(); onSetTheme("Sistem"); } }
    ];

    for (const m of macros) {
      items.push({
        id: `macro:${m.id}`,
        category: t("cmdp.cat.macro"),
        title: m.name,
        subtitle: `${m.targetApp || m.technologyLabel} · ${t("cmdp.steps", { count: m.stepCount })}`,
        keywords: `${m.targetApp} ${m.technologyLabel}`,
        run: nav({
          tab: "macros",
          macroSub: "macros",
          openMacroId: m.editableInBlockEditor ? m.id : undefined
        })
      });
    }

    for (const bp of blueprints) {
      items.push({
        id: bp.id,
        category: t("cmdp.cat.pack"),
        title: bp.title,
        subtitle: bp.subtitle,
        run: nav({ tab: "macros", macroSub: "blueprints" })
      });
    }

    return items;
  }, [macros, blueprints, currentMode, currentSurfaceMode, t, onClose, onNavigate, onSetMode, onSetSurfaceMode, onSetTheme, onReloadSettings, onOpenClassicUi, onOpenLogsFolder]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return commands.slice(0, 14);
    return commands
      .filter((c) => `${c.category} ${c.title} ${c.subtitle ?? ""} ${c.keywords ?? ""}`.toLowerCase().includes(q))
      .slice(0, 18);
  }, [commands, query]);

  useEffect(() => {
    setSelectedIdx((idx) => (filtered.length === 0 ? 0 : Math.min(idx, filtered.length - 1)));
  }, [filtered.length]);

  if (!open) return null;

  function onInputKeyDown(e: KeyboardEvent) {
    if (e.key === "Escape") {
      e.preventDefault();
      onClose();
    } else if (e.key === "ArrowDown") {
      e.preventDefault();
      if (filtered.length > 0) setSelectedIdx((i) => (i + 1) % filtered.length);
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      if (filtered.length > 0) setSelectedIdx((i) => (i - 1 + filtered.length) % filtered.length);
    } else if (e.key === "Enter" && filtered[selectedIdx]) {
      e.preventDefault();
      filtered[selectedIdx].run();
    }
  }

  return (
    <div
      class="cmdp-backdrop"
      onMouseDown={(e) => {
        backdropDownRef.current = e.target === e.currentTarget;
      }}
      onClick={(e) => {
        if (backdropDownRef.current && e.target === e.currentTarget) onClose();
        backdropDownRef.current = false;
      }}
    >
      <div
        class="surface-panel cmdp-dialog"
        role="dialog"
        aria-modal="true"
        aria-label={t("cmdp.aria")}
        onClick={(e) => e.stopPropagation()}
      >
        <div class="cmdp-search-row">
          <input
            ref={inputRef}
            type="search"
            class="form-input cmdp-input"
            placeholder={t("cmdp.searchPlaceholder")}
            value={query}
            onInput={(e) => {
              setQuery((e.target as HTMLInputElement).value);
              setSelectedIdx(0);
            }}
            onKeyDown={onInputKeyDown}
            aria-label={t("cmdp.searchAria")}
          />
          <kbd class="kbd-inline">Esc</kbd>
        </div>

        <div class="cmdp-list" role="listbox" aria-label={t("cmdp.resultsAria")}>
          {filtered.length === 0 ? (
            <div class="cmdp-empty">{t("cmdp.empty")}</div>
          ) : (
            filtered.map((cmd, idx) => (
              <button
                key={cmd.id}
                type="button"
                role="option"
                aria-selected={idx === selectedIdx}
                class="cmdp-item"
                onMouseEnter={() => setSelectedIdx(idx)}
                onClick={cmd.run}
              >
                <span class="cmdp-item-cat">{cmd.category}</span>
                <div class="cmdp-item-copy">
                  <span class="cmdp-item-title">{cmd.title}</span>
                  {cmd.subtitle ? <span class="cmdp-item-sub">{cmd.subtitle}</span> : null}
                </div>
              </button>
            ))
          )}
        </div>

        <div class="cmdp-foot">
          <span>{t("cmdp.footSelect")}</span>
          <span>{t("cmdp.footRun")}</span>
          <span>{t("cmdp.footClose")}</span>
        </div>
      </div>
    </div>
  );
}
