import { useEffect, useMemo, useState } from "preact/hooks";
import type { BlockSpecDto, MacroCatalogDto, MacroDragItem } from "../bridge/types";
import { useI18n } from "../i18n";

interface BlockPaletteProps {
  catalog: MacroCatalogDto | null;
  busy: boolean;
  activeGuideTarget?: string | null;
  hasReturnPreviousStep?: boolean;
  onInsertBlock: (spec: BlockSpecDto) => void;
  onInsertExample: (exampleId: string) => void;
  onPointerDragStart?: (item: MacroDragItem, e: PointerEvent) => void;
}

const DEFAULT_OPEN_CATEGORIES = new Set(["Flow", "Timing", "Keyboard"]);

export function BlockPalette({
  catalog,
  busy,
  activeGuideTarget = null,
  hasReturnPreviousStep = false,
  onInsertBlock,
  onInsertExample,
  onPointerDragStart
}: BlockPaletteProps) {
  const { t } = useI18n();
  const [query, setQuery] = useState("");
  const [tab, setTab] = useState<"blocks" | "examples">("blocks");
  const [openCategories, setOpenCategories] = useState<Record<string, boolean>>({});

  useEffect(() => {
    if (activeGuideTarget === "macro.wait") {
      setTab("blocks");
      setOpenCategories((prev) => ({ ...prev, Timing: true }));
    } else if (activeGuideTarget === "macro.return" && !hasReturnPreviousStep) {
      setTab("blocks");
      setOpenCategories((prev) => ({ ...prev, Windows: true }));
    }
  }, [activeGuideTarget, hasReturnPreviousStep]);

  const normalizedQuery = query.trim().toLowerCase();

  const groupedBlocks = useMemo(() => {
    if (!catalog) return [];
    const byCat = new Map<string, BlockSpecDto[]>();
    for (const cat of catalog.categories) byCat.set(cat, []);

    for (const spec of catalog.blocks) {
      if (normalizedQuery) {
        const hay = `${spec.title} ${spec.category} ${spec.description ?? ""}`.toLowerCase();
        if (!hay.includes(normalizedQuery)) continue;
      }
      const list = byCat.get(spec.category) ?? [];
      list.push(spec);
      byCat.set(spec.category, list);
    }

    return Array.from(byCat.entries()).filter(([, items]) => items.length > 0);
  }, [catalog, normalizedQuery]);

  const filteredExamples = useMemo(() => {
    if (!catalog) return [];
    if (!normalizedQuery) return catalog.examples;
    return catalog.examples.filter((ex) => ex.title.toLowerCase().includes(normalizedQuery));
  }, [catalog, normalizedQuery]);

  function isExpanded(category: string): boolean {
    if (normalizedQuery.length > 0) return true;
    if (category in openCategories) return openCategories[category];
    return DEFAULT_OPEN_CATEGORIES.has(category);
  }

  function toggleCategory(category: string) {
    const next = !isExpanded(category);
    setOpenCategories((prev) => ({ ...prev, [category]: next }));
  }

  return (
    <aside class="macro-palette surface-panel" aria-label={t("blk.palette.aria")}>
      <div class="macro-palette-head">
        <div class="macro-palette-tabs" role="tablist" aria-label={t("blk.palette.tabsAria")}>
          <button
            type="button"
            role="tab"
            aria-selected={tab === "blocks"}
            class={tab === "blocks" ? "macro-ptab macro-ptab-active" : "macro-ptab"}
            onClick={() => setTab("blocks")}
          >
            {t("blk.palette.blocksTab")}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={tab === "examples"}
            class={tab === "examples" ? "macro-ptab macro-ptab-active" : "macro-ptab"}
            onClick={() => setTab("examples")}
          >
            {t("blk.palette.examplesTab", { count: catalog?.examples.length ?? 0 })}
          </button>
        </div>
        <input
          type="search"
          class="form-input macro-palette-search"
          placeholder={tab === "blocks" ? t("blk.palette.searchBlocks") : t("blk.palette.searchExamples")}
          value={query}
          onInput={(e) => setQuery((e.target as HTMLInputElement).value)}
          aria-label={t("blk.palette.searchAria")}
        />
      </div>

      <div class="macro-palette-scroll">
        {!catalog ? (
          <div class="macro-palette-empty">{t("blk.palette.loading")}</div>
        ) : tab === "examples" ? (
          filteredExamples.length === 0 ? (
            <div class="macro-palette-empty">{t("blk.palette.noExamples")}</div>
          ) : (
            <div class="macro-example-list">
              {filteredExamples.map((ex) => (
                <button
                  key={ex.id}
                  type="button"
                  class="macro-example-btn"
                  disabled={busy}
                  onPointerDown={(e) => {
                    if (busy || e.button !== 0) return;
                    onPointerDragStart?.({ kind: "palette-example", exampleId: ex.id, title: ex.title }, e);
                  }}
                  onClick={() => onInsertExample(ex.id)}
                >
                  <span class="macro-example-title">
                    {ex.title}
                    {ex.description ? (
                      <small style={{ display: "block", fontWeight: 400, opacity: 0.72, fontSize: "11px" }}>
                        {ex.description}
                      </small>
                    ) : null}
                  </span>
                  <span class="macro-example-add">{t("blk.palette.add")}</span>
                </button>
              ))}
            </div>
          )
        ) : groupedBlocks.length === 0 ? (
          <div class="macro-palette-empty">{t("blk.palette.noBlocks")}</div>
        ) : (
          groupedBlocks.map(([category, items]) => {
            const expanded = isExpanded(category);
            return (
              <div key={category} class="macro-cat-group">
                <button
                  type="button"
                  class="macro-cat-toggle"
                  aria-expanded={expanded}
                  onClick={() => toggleCategory(category)}
                >
                  <span class="macro-cat-chev" aria-hidden="true">{expanded ? "▾" : "▸"}</span>
                  <span class="macro-cat-name">{category}</span>
                  <span class="macro-cat-count">{items.length}</span>
                </button>
                {expanded ? (
                  <div class="macro-cat-items">
                    {items.map((spec) => {
                      const isWaitGuide = activeGuideTarget === "macro.wait" && spec.kind === "Delay";
                      const isReturnGuide =
                        activeGuideTarget === "macro.return" &&
                        !hasReturnPreviousStep &&
                        spec.command === "window.returnPrevious";
                      const isGuideGlow = isWaitGuide || isReturnGuide;
                      return (
                        <button
                          key={`${spec.index}-${spec.title}`}
                          type="button"
                          class={`macro-block-btn${isGuideGlow ? " guide-pulse" : ""}`}
                          data-guide-active={isGuideGlow ? "true" : undefined}
                          disabled={busy}
                          title={spec.description || spec.title}
                          onPointerDown={(e) => {
                            if (busy || e.button !== 0) return;
                            onPointerDragStart?.({ kind: "palette-block", specIndex: spec.index, title: spec.title }, e);
                          }}
                          onClick={() => onInsertBlock(spec)}
                        >
                          <span class="macro-block-icon" aria-hidden="true">{spec.icon}</span>
                          <span class="macro-block-title">{spec.title}</span>
                          {isWaitGuide ? <span class="ob-rec-badge">{t("blk.palette.recommended")}</span> : null}
                          {spec.requiresPicker ? <span class="macro-block-altgr">Ctrl+Click</span> : null}
                        </button>
                      );
                    })}
                  </div>
                ) : null}
              </div>
            );
          })
        )}
      </div>
    </aside>
  );
}
