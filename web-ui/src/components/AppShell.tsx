import type { ComponentChildren } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import type { AppBootstrapState, CalismaModu, NavTabId, ThemePreference } from "../bridge/types";
import { useI18n, type I18nKey } from "../i18n";
import { paintRailEbru } from "../utils/ebruSurface";
import {
  DiagnosticsIcon,
  GesturesIcon,
  MacrosIcon,
  OverviewIcon,
  ScreenTargetIcon,
  SearchIcon,
  SettingsLogsIcon,
  SidebarIcon,
  ToolsIcon,
  TouchpadMapIcon
} from "./Icons";

export interface NavItemSpec {
  id: NavTabId;
  labelKey: I18nKey;
}

const PRIMARY_NAV_ITEMS: NavItemSpec[] = [
  { id: "overview", labelKey: "nav.overview" },
  { id: "map", labelKey: "nav.map" },
  { id: "gestures", labelKey: "nav.gestures" },
  { id: "macros", labelKey: "nav.macros" },
  { id: "targets", labelKey: "nav.targets" },
  { id: "tools", labelKey: "nav.tools" }
];

const SYSTEM_NAV_ITEMS: NavItemSpec[] = [
  { id: "diagnostics", labelKey: "nav.diagnostics" },
  { id: "settings", labelKey: "nav.settings" }
];

const ACTIVE_TITLE_KEYS: Record<NavTabId, I18nKey> = {
  overview: "nav.overview",
  map: "nav.map",
  gestures: "nav.gestures",
  macros: "nav.macros",
  targets: "nav.targets",
  tools: "nav.tools",
  diagnostics: "nav.diagnostics",
  settings: "nav.settings"
};

const MODE_OPTIONS: { id: CalismaModu; labelKey: I18nKey; variant: "pause" | "diag" | "cmd" }[] = [
  { id: "Duraklatildi", labelKey: "mode.paused", variant: "pause" },
  { id: "Tani", labelKey: "mode.diagnostic", variant: "diag" },
  { id: "Etkin", labelKey: "mode.command", variant: "cmd" }
];

const THEME_OPTIONS: { id: ThemePreference; labelKey: I18nKey }[] = [
  { id: "Koyu", labelKey: "theme.dark" },
  { id: "Acik", labelKey: "theme.light" },
  { id: "Sistem", labelKey: "theme.system" }
];

function navIcon(id: NavTabId) {
  switch (id) {
    case "overview":
      return <OverviewIcon />;
    case "map":
      return <TouchpadMapIcon />;
    case "gestures":
      return <GesturesIcon />;
    case "macros":
      return <MacrosIcon />;
    case "targets":
      return <ScreenTargetIcon />;
    case "tools":
      return <ToolsIcon />;
    case "diagnostics":
      return <DiagnosticsIcon />;
    case "settings":
      return <SettingsLogsIcon />;
  }
}

function readCollapsedPref(): boolean {
  try {
    return localStorage.getItem("ct-rail-collapsed") === "1";
  } catch {
    return false;
  }
}

interface AppShellProps {
  state: AppBootstrapState;
  activeTab: NavTabId;
  busyMode: boolean;
  navLocked?: boolean;
  activeGuideTab?: NavTabId | null;
  guideCommandBoost?: boolean;
  guideBanner?: ComponentChildren;
  guardBanner?: ComponentChildren;
  onSelectTab: (tab: NavTabId) => void;
  onSetMode: (mode: CalismaModu) => void;
  onSetTheme: (tema: ThemePreference) => void;
  onOpenMap?: () => void;
  onOpenCommandPalette?: () => void;
  onCancelPicker?: () => void;
  children: ComponentChildren;
}

export function AppShell({
  state,
  activeTab,
  busyMode,
  navLocked = false,
  activeGuideTab = null,
  guideCommandBoost = false,
  guideBanner,
  guardBanner,
  onSelectTab,
  onSetMode,
  onSetTheme,
  onOpenCommandPalette,
  onCancelPicker,
  children
}: AppShellProps) {
  const { t } = useI18n();
  const [collapsed, setCollapsed] = useState<boolean>(readCollapsedPref);
  const railCanvasRef = useRef<HTMLCanvasElement | null>(null);
  const scrollRef = useRef<HTMLElement | null>(null);

  const activeTheme = (state.settings.tema || "Koyu") as ThemePreference;
  const resolvedTheme: "dark" | "light" =
    activeTheme === "Acik"
      ? "light"
      : activeTheme === "Koyu"
        ? "dark"
        : state.resolvedTheme === "light"
          ? "light"
          : "dark";

  const commandBlockedByDevice = state.deviceMissing && state.mode !== "Etkin";

  function toggleCollapsed() {
    setCollapsed((prev) => {
      const next = !prev;
      try {
        localStorage.setItem("ct-rail-collapsed", next ? "1" : "0");
      } catch {
        // Ignore unavailable localStorage.
      }
      return next;
    });
  }

  useEffect(() => {
    scrollRef.current?.scrollTo(0, 0);
  }, [activeTab]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === "b") {
        e.preventDefault();
        toggleCollapsed();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  useEffect(() => {
    const canvas = railCanvasRef.current;
    if (!canvas) return;
    paintRailEbru(canvas, resolvedTheme);

    let timer = 0;
    const onResize = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => {
        if (railCanvasRef.current) paintRailEbru(railCanvasRef.current, resolvedTheme);
      }, 220);
    };
    window.addEventListener("resize", onResize);
    return () => {
      window.clearTimeout(timer);
      window.removeEventListener("resize", onResize);
    };
  }, [resolvedTheme, collapsed]);

  function cycleTheme() {
    const idx = THEME_OPTIONS.findIndex((o) => o.id === activeTheme);
    const next = THEME_OPTIONS[(idx + 1) % THEME_OPTIONS.length] ?? THEME_OPTIONS[0];
    onSetTheme(next.id);
  }

  function renderNavButton(item: NavItemSpec) {
    const label = t(item.labelKey);
    const guideGlow = activeGuideTab === item.id && activeTab !== item.id;
    return (
      <button
        key={item.id}
        type="button"
        class={`nav-item${guideGlow ? " guide-pulse" : ""}`}
        title={navLocked ? t("shell.navLockedTitle") : label}
        disabled={navLocked}
        aria-current={activeTab === item.id ? "page" : undefined}
        onClick={() => onSelectTab(item.id)}
      >
        {navIcon(item.id)}
        <span class="nav-item-label">{label}</span>
      </button>
    );
  }

  const activeThemeLabel = t(THEME_OPTIONS.find((opt) => opt.id === activeTheme)?.labelKey ?? "theme.dark");

  return (
    <div class="app-shell app-shell--inset" data-collapsed={collapsed ? "true" : "false"}>
      {/* Collapsible left nav rail */}
      <aside class="nav-rail" aria-label={t("shell.mainNavAria")}>
        <canvas ref={railCanvasRef} class="rail-ebru-canvas" aria-hidden="true" />

        <div class="nav-rail-top">
          <div class="brand-block" title={`CustomTouchpad — ${state.modeLabel}`}>
            <span class="status-dot" data-mode={state.mode} aria-hidden="true" />
            <div class="brand-meta">
              <span class="brand-title">CustomTouchpad</span>
              <span class="brand-sub">{state.modeLabel}</span>
            </div>
          </div>

          <nav class="nav-list" aria-label={t("shell.primarySectionsAria")}>
            {PRIMARY_NAV_ITEMS.map(renderNavButton)}
          </nav>

          <div class="nav-group-label" aria-hidden={collapsed}>
            {t("nav.group.system")}
          </div>

          <nav class="nav-list nav-list--system" aria-label={t("shell.systemSectionsAria")}>
            {SYSTEM_NAV_ITEMS.map(renderNavButton)}
          </nav>
        </div>

        <div class="nav-rail-bottom">
          <div class="theme-control-group">
            {collapsed ? (
              <button
                type="button"
                class="nav-item nav-theme-cycle"
                title={t("theme.cycleTitle", { label: activeThemeLabel })}
                onClick={cycleTheme}
              >
                <span class="theme-cycle-dot" aria-hidden="true" />
              </button>
            ) : (
              <div class="segment-group segment-group--full" role="group" aria-label={t("theme.ariaGroup")}>
                {THEME_OPTIONS.map((opt) => (
                  <button
                    key={opt.id}
                    type="button"
                    class="segment-btn"
                    aria-pressed={activeTheme === opt.id}
                    onClick={() => onSetTheme(opt.id)}
                  >
                    {t(opt.labelKey)}
                  </button>
                ))}
              </div>
            )}
          </div>

          <div class="rail-shortcut-hint" title={t("shell.panicStopTitle")}>
            <span class="rail-shortcut-label">{t("shell.panicStop")}</span>
            <span class="rail-shortcut-keys">{collapsed ? "C+A+Esc" : "Ctrl+Alt+Esc"}</span>
          </div>
        </div>
      </aside>

      {/* Main content surface */}
      <div class="shell-main">
        <header class="top-bar" aria-label={t("shell.topToolbarAria")}>
          <div class="top-bar-left">
            <button
              type="button"
              class="siraze-icon-btn top-bar-collapse-btn"
              title={t("shell.toggleSidebarTitle")}
              aria-label={t("shell.toggleSidebarAria")}
              aria-expanded={!collapsed}
              onClick={toggleCollapsed}
            >
              <SidebarIcon />
            </button>

            <h1 class="top-bar-title">{t(ACTIVE_TITLE_KEYS[activeTab])}</h1>
          </div>

          <div class="top-bar-right">
            <div class="mode-seal-group" role="group" aria-label={t("shell.globalModeAria")}>
              {MODE_OPTIONS.map((opt) => {
                const pressed = state.mode === opt.id;
                const tooltip =
                  opt.id === "Etkin" && commandBlockedByDevice
                    ? t("mode.commandBlockedHint")
                    : undefined;
                const isCommandBoost = guideCommandBoost && opt.id === "Etkin";
                return (
                  <button
                    key={opt.id}
                    type="button"
                    class={`mode-seal-btn${isCommandBoost ? " guide-pulse guide-test-boost" : ""}`}
                    data-variant={opt.variant}
                    data-guide-active={isCommandBoost ? "true" : undefined}
                    aria-pressed={pressed}
                    disabled={busyMode}
                    title={tooltip}
                    onClick={() => onSetMode(opt.id)}
                  >
                    <span class="mode-btn-dot" aria-hidden="true" />
                    <span>{t(opt.labelKey)}</span>
                  </button>
                );
              })}
            </div>

            <button
              type="button"
              class="siraze-cmd-badge"
              disabled={navLocked}
              title={t("shell.searchCommands")}
              aria-label={t("shell.searchCommands")}
              onClick={() => onOpenCommandPalette?.()}
            >
              <SearchIcon size={15} />
            </button>
          </div>
        </header>

        <main ref={scrollRef} class="shell-scroll">
          <div class="shell-content">
            {navLocked ? (
              <div class="runtime-lock-bar" role="alert">
                <span>{t("shell.pickerLockedMessage")}</span>
                {onCancelPicker ? (
                  <button type="button" class="btn btn--warn btn--compact" onClick={onCancelPicker}>
                    {t("shell.cancelPicker")}
                  </button>
                ) : null}
              </div>
            ) : null}
            {guideBanner}
            {guardBanner}
            {children}
          </div>
        </main>
      </div>
    </div>
  );
}
