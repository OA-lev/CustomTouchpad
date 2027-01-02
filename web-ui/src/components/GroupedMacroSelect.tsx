import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import type { MacroGroupDto, ProfileMacroDto } from "../bridge/types";
import { useI18n, type I18nKey } from "../i18n";

export function localizeMacroGroupName(
  group: { id: string; name: string },
  t: (k: I18nKey) => string
): string {
  switch (group.id) {
    case "builtin-controls":
      return t("gms.group.builtinControls");
    case "sound-clips":
      return t("gms.group.soundClips");
    case "window-app-macros":
      return t("gms.group.windowAppMacros");
    case "system-script-macros":
      return t("gms.group.systemScriptMacros");
    default:
      return group.name;
  }
}

interface GroupedMacroSelectProps {
  macros: ProfileMacroDto[];
  groups: MacroGroupDto[];
  value: string;
  onChange: (macroId: string) => void;
  onQuickMacro?: () => void;
  inline?: boolean;
}

export function GroupedMacroSelect({ macros, groups, value, onChange, onQuickMacro, inline = false }: GroupedMacroSelectProps) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const rootRef = useRef<HTMLDivElement | null>(null);
  const searchRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (inline || !open) return;
    window.setTimeout(() => searchRef.current?.focus(), 20);
    const onDown = (e: MouseEvent) => {
      if (rootRef.current && !rootRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        setOpen(false);
      }
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [inline, open]);

  const selected = macros.find((m) => m.id === value) ?? null;

  const sections = useMemo(() => {
    const q = query.trim().toLowerCase();
    const filtered = macros.filter(
      (m) =>
        !q ||
        m.name.toLowerCase().includes(q) ||
        m.kindLabel.toLowerCase().includes(q)
    );
    const knownIds = new Set(groups.map((g) => g.id));
    const sortedGroups = [...groups].sort((a, b) => Number(b.locked) - Number(a.locked));
    const result: Array<{ id: string; name: string; locked: boolean; items: ProfileMacroDto[] }> = [];

    for (const g of sortedGroups) {
      const items = filtered
        .filter((m) => (m.groupId ?? "") === g.id)
        .sort((a, b) => a.name.localeCompare(b.name));
      if (items.length > 0) {
        result.push({ id: g.id, name: localizeMacroGroupName(g, t), locked: g.locked, items });
      }
    }

    const ungrouped = filtered
      .filter((m) => !m.groupId || !knownIds.has(m.groupId))
      .sort((a, b) => a.name.localeCompare(b.name));
    if (ungrouped.length > 0) {
      result.push({ id: "__ungrouped__", name: t("gms.ungrouped"), locked: false, items: ungrouped });
    }

    return result;
  }, [macros, groups, query, t]);

  const menuBody = (
    <div class={`grouped-select-menu${inline ? " is-inline" : ""}`} role="listbox" aria-label={t("gms.macrosAria")}>
      <div class="grouped-select-search-wrap">
        <input
          ref={searchRef}
          type="search"
          class="form-input grouped-select-search"
          placeholder={t("gms.searchPlaceholder")}
          value={query}
          onInput={(e) => setQuery((e.target as HTMLInputElement).value)}
        />
      </div>

      <div class="grouped-select-scroll">
        {onQuickMacro && (!query.trim() || "quick macro hızlı makro".includes(query.trim().toLowerCase())) ? (
          <button
            type="button"
            class="grouped-select-quick-macro"
            onClick={() => {
              if (!inline) setOpen(false);
              onQuickMacro();
            }}
          >
            <span class="grouped-select-quick-title">+ {t("gms.quickMacro")}</span>
            <span class="grouped-select-quick-hint">{t("gms.quickMacroHint")}</span>
          </button>
        ) : null}
        {sections.length === 0 ? (
          <div class="grouped-select-empty">{t("gms.noMatch")}</div>
        ) : (
          sections.map((sec) => (
            <div key={sec.id} class="grouped-select-section">
              <div class={`grouped-select-group-head${sec.locked ? " is-builtin" : ""}`}>
                <span>{sec.name}</span>
              </div>
              {sec.items.map((m) => {
                const isSelected = m.id === value;
                const isBuiltIn = Boolean(m.isBuiltIn);
                return (
                  <button
                    key={m.id}
                    type="button"
                    role="option"
                    aria-selected={isSelected}
                    class={`grouped-select-item${isSelected ? " is-selected" : ""}${isBuiltIn ? " is-builtin" : ""}`}
                    onClick={() => {
                      onChange(m.id);
                      if (!inline) setOpen(false);
                    }}
                  >
                    <span
                      class="grouped-select-item-name"
                      style={isBuiltIn ? { color: "var(--success)", fontWeight: 600 } : undefined}
                    >
                      {m.name}
                      {m.legacy ? t("gms.reviewRequired") : !m.available ? t("gms.deleted") : ""}
                    </span>
                    <span class="grouped-select-item-kind">{m.kindLabel}</span>
                  </button>
                );
              })}
            </div>
          ))
        )}
      </div>
    </div>
  );

  if (inline) {
    return (
      <div class="grouped-select is-inline" ref={rootRef}>
        {menuBody}
      </div>
    );
  }

  return (
    <div class="grouped-select" ref={rootRef}>
      <button
        type="button"
        class={`field-control grouped-select-trigger${open ? " is-open" : ""}`}
        aria-haspopup="listbox"
        aria-expanded={open}
        onClick={() => {
          setOpen((v) => !v);
          setQuery("");
        }}
      >
        <span
          class="grouped-select-value"
          style={selected?.isBuiltIn ? { color: "var(--success)", fontWeight: 600 } : undefined}
        >
          {selected ? (
            <>
              <span class="grouped-select-name">{selected.name}</span>
              {selected.isBuiltIn ? (
                <span class="macro-builtin-badge">{t("gms.builtIn")}</span>
              ) : null}
            </>
          ) : macros.length === 0 ? (
            t("gms.noMacros")
          ) : (
            t("gms.selectPrompt")
          )}
        </span>
        <span class="grouped-select-caret" aria-hidden="true">▾</span>
      </button>

      {open ? menuBody : null}
    </div>
  );
}
