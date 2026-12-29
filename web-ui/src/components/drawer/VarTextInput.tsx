import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { useI18n } from "../../i18n";
import { BUILTIN_VALUES, builtinValueLabel, orderedChipValues, splitVarTokens } from "./drawerHelpers";

export interface VarTextInputProps {
  id?: string;
  value: string;
  onChange: (next: string) => void;
  availableValues: string[];
  placeholder?: string;
  autoFocus?: boolean;
  multiline?: boolean;
  rows?: number;
  className?: string;
  insertMode?: "token" | "script" | "imageWaitTimeout";
  varSources?: Record<string, string>;
}

const OPEN_BRACKET_RE = /\[([^\[\]\s{}]*)$/;

export function VarTextInput({
  id,
  value,
  onChange,
  availableValues,
  placeholder,
  autoFocus,
  multiline,
  rows = 5,
  className,
  insertMode = "token",
  varSources
}: VarTextInputProps) {
  const { lang, t } = useI18n();
  const wrapRef = useRef<HTMLDivElement | null>(null);
  const inputRef = useRef<HTMLInputElement | HTMLTextAreaElement | null>(null);

  const [open, setOpen] = useState(false);
  const [openedByBracket, setOpenedByBracket] = useState(false);
  const [bracketStart, setBracketStart] = useState<number | null>(null);
  const [caretPos, setCaretPos] = useState<number>(value.length);
  const [query, setQuery] = useState("");
  const [activeIndex, setActiveIndex] = useState(0);

  const hasVars = availableValues.length > 0;

  const { userVars, sysVars, flatVars } = useMemo(() => {
    const ordered = orderedChipValues(availableValues);
    const q = query.trim().toLowerCase();
    const matches = (name: string) => {
      if (!q) return true;
      if (name.toLowerCase().includes(q)) return true;
      const label = builtinValueLabel(name, lang);
      return Boolean(label && label.toLowerCase().includes(q));
    };
    const user: string[] = [];
    const sys: string[] = [];
    for (const v of ordered) {
      if (!matches(v)) continue;
      if (BUILTIN_VALUES.has(v)) sys.push(v);
      else user.push(v);
    }
    return { userVars: user, sysVars: sys, flatVars: [...user, ...sys] };
  }, [availableValues, query, lang]);

  useEffect(() => {
    if (activeIndex >= flatVars.length) {
      setActiveIndex(0);
    }
  }, [flatVars.length, activeIndex]);

  useEffect(() => {
    if (!open) return;
    const onPointerDown = (e: PointerEvent) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target as Node)) {
        setOpen(false);
        setOpenedByBracket(false);
        setBracketStart(null);
        setQuery("");
      }
    };
    window.addEventListener("pointerdown", onPointerDown);
    return () => window.removeEventListener("pointerdown", onPointerDown);
  }, [open]);

  function checkBracketTrigger(nextValue: string, nextCaret: number) {
    if (!hasVars) return;
    const before = nextValue.slice(0, nextCaret);
    const m = OPEN_BRACKET_RE.exec(before);
    if (m) {
      setOpen(true);
      setOpenedByBracket(true);
      setBracketStart(m.index);
      setQuery(m[1] ?? "");
      setActiveIndex(0);
    } else if (openedByBracket) {
      setOpen(false);
      setOpenedByBracket(false);
      setBracketStart(null);
      setQuery("");
    }
  }

  function formatToken(varName: string, beforeText: string, afterText: string): string {
    if (insertMode === "script") return `$${varName}`;
    if (insertMode === "imageWaitTimeout" && beforeText.trim().length === 0 && afterText.trim().length === 0) {
      return `s:{{${varName}}}`;
    }
    return `{{${varName}}}`;
  }

  function insertVariable(varName: string) {
    const el = inputRef.current;
    const pos = el?.selectionStart ?? caretPos ?? value.length;
    const replaceFrom = openedByBracket && bracketStart !== null ? bracketStart : pos;
    const before = value.slice(0, replaceFrom);
    const after = value.slice(pos);
    const token = formatToken(varName, before, after);
    const next = `${before}${token}${after}`;
    const nextCaret = before.length + token.length;

    onChange(next);
    setOpen(false);
    setOpenedByBracket(false);
    setBracketStart(null);
    setQuery("");
    setCaretPos(nextCaret);

    requestAnimationFrame(() => {
      if (inputRef.current) {
        inputRef.current.focus();
        inputRef.current.setSelectionRange(nextCaret, nextCaret);
      }
    });
  }

  function handleInput(e: Event) {
    const target = e.target as HTMLInputElement | HTMLTextAreaElement;
    const next = target.value;
    const pos = target.selectionStart ?? next.length;
    setCaretPos(pos);
    onChange(next);
    checkBracketTrigger(next, pos);
  }

  function handleKeyDown(e: KeyboardEvent) {
    if (!open) return;

    if (e.key === "Escape") {
      e.preventDefault();
      e.stopPropagation();
      setOpen(false);
      setOpenedByBracket(false);
      setBracketStart(null);
      setQuery("");
      return;
    }

    if (flatVars.length === 0) return;

    if (e.key === "ArrowDown") {
      e.preventDefault();
      setActiveIndex((prev) => (prev + 1) % flatVars.length);
      return;
    }

    if (e.key === "ArrowUp") {
      e.preventDefault();
      setActiveIndex((prev) => (prev - 1 + flatVars.length) % flatVars.length);
      return;
    }

    if (e.key === "Enter" || e.key === "Tab") {
      const chosen = flatVars[activeIndex];
      if (chosen) {
        e.preventDefault();
        insertVariable(chosen);
      }
    }
  }

  function handleTriggerClick() {
    const el = inputRef.current;
    const pos = el?.selectionStart ?? value.length;
    setCaretPos(pos);
    if (open && !openedByBracket) {
      setOpen(false);
      setQuery("");
      return;
    }
    setOpenedByBracket(false);
    setBracketStart(null);
    setQuery("");
    setActiveIndex(0);
    setOpen(true);
    requestAnimationFrame(() => inputRef.current?.focus());
  }

  const inputClasses = [
    "form-input",
    hasVars ? "var-input-has-trigger" : "",
    className ?? ""
  ].filter(Boolean).join(" ");

  const tokenParts = useMemo(
    () => (insertMode !== "script" && value.includes("{{") ? splitVarTokens(value) : []),
    [value, insertMode]
  );
  const showPreview = tokenParts.some((p) => p.kind === "var");

  let flatCursor = 0;

  return (
    <div class="var-input-wrap" ref={wrapRef}>
      <div class="var-input-control">
        {multiline ? (
          <textarea
            ref={(el) => { inputRef.current = el; }}
            id={id}
            rows={rows}
            class={inputClasses}
            placeholder={placeholder}
            autoFocus={autoFocus}
            value={value}
            onInput={handleInput}
            onClick={(e) => setCaretPos((e.target as HTMLTextAreaElement).selectionStart ?? value.length)}
            onKeyDown={handleKeyDown}
          />
        ) : (
          <input
            ref={(el) => { inputRef.current = el; }}
            id={id}
            type="text"
            class={inputClasses}
            placeholder={placeholder}
            autoFocus={autoFocus}
            value={value}
            onInput={handleInput}
            onClick={(e) => setCaretPos((e.target as HTMLInputElement).selectionStart ?? value.length)}
            onKeyDown={handleKeyDown}
          />
        )}
        {hasVars ? (
          <button
            type="button"
            class={`var-picker-trigger ${multiline ? "var-picker-trigger--area" : ""} ${open ? "var-picker-trigger--open" : ""}`}
            title={t("drw.var.insertTitle")}
            aria-label={t("drw.var.insertAria")}
            aria-expanded={open}
            onMouseDown={(e) => e.preventDefault()}
            onClick={handleTriggerClick}
          >
            [ ]
          </button>
        ) : null}
      </div>

      {open && hasVars ? (
        <div class="var-popover" role="listbox" aria-label={t("drw.var.availableAria")}>
          {flatVars.length === 0 ? (
            <div class="var-popover-empty">{t("drw.var.noMatch")}</div>
          ) : (
            <>
              {userVars.length > 0 ? (
                <div class="var-popover-section">
                  <div class="var-popover-group">{t("drw.var.stepOutputs")}</div>
                  {userVars.map((v) => {
                    const idx = flatCursor++;
                    const active = idx === activeIndex;
                    return (
                      <button
                        key={`u-${v}`}
                        type="button"
                        role="option"
                        aria-selected={active}
                        class={`var-popover-item ${active ? "var-popover-item--active" : ""}`}
                        onMouseEnter={() => setActiveIndex(idx)}
                        onMouseDown={(e) => e.preventDefault()}
                        onClick={() => insertVariable(v)}
                      >
                        <span class="var-inline-pill">{v}</span>
                        <span class="var-popover-meta">{varSources?.[v] || t("drw.var.outputFallback")}</span>
                      </button>
                    );
                  })}
                </div>
              ) : null}
              {sysVars.length > 0 ? (
                <div class="var-popover-section">
                  <div class="var-popover-group">{t("drw.var.systemValues")}</div>
                  {sysVars.map((v) => {
                    const idx = flatCursor++;
                    const active = idx === activeIndex;
                    return (
                      <button
                        key={`s-${v}`}
                        type="button"
                        role="option"
                        aria-selected={active}
                        class={`var-popover-item ${active ? "var-popover-item--active" : ""}`}
                        onMouseEnter={() => setActiveIndex(idx)}
                        onMouseDown={(e) => e.preventDefault()}
                        onClick={() => insertVariable(v)}
                      >
                        <span class="var-inline-pill var-inline-pill--sys">{v}</span>
                        <span class="var-popover-meta">{builtinValueLabel(v, lang)}</span>
                      </button>
                    );
                  })}
                </div>
              ) : null}
            </>
          )}
        </div>
      ) : null}

      {showPreview ? (
        <div class="var-preview-line" aria-label={t("drw.var.previewAria")}>
          {tokenParts.map((part, idx) =>
            part.kind === "var" ? (
              <span
                key={`pv-${idx}`}
                class={`var-inline-pill ${BUILTIN_VALUES.has(part.value) ? "var-inline-pill--sys" : ""}`}
              >
                {part.value}
              </span>
            ) : (
              <span key={`pt-${idx}`} class="var-preview-text">{part.value}</span>
            )
          )}
        </div>
      ) : null}
    </div>
  );
}
