import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";

export interface HelpTipProps {
  title: string;
  body?: string;
  onText?: string;
  offText?: string;
  onLabel?: string;
  offLabel?: string;
  align?: "left" | "right";
}

interface PopoverCoords {
  left: number;
  top?: number;
  bottom?: number;
  width: number;
}

export function HelpTip({
  title,
  body,
  onText,
  offText,
  onLabel = "On",
  offLabel = "Off",
  align = "left"
}: HelpTipProps) {
  const [open, setOpen] = useState(false);
  const [coords, setCoords] = useState<PopoverCoords | null>(null);
  const rootRef = useRef<HTMLSpanElement>(null);
  const btnRef = useRef<HTMLButtonElement>(null);

  useLayoutEffect(() => {
    if (!open || !btnRef.current) {
      setCoords(null);
      return;
    }

    const rect = btnRef.current.getBoundingClientRect();
    const width = Math.min(292, Math.max(220, window.innerWidth - 24));
    const desiredLeft = align === "right" ? rect.right - width : rect.left;
    const clampedLeft = Math.max(12, Math.min(desiredLeft, window.innerWidth - width - 12));

    const spaceBelow = window.innerHeight - rect.bottom - 12;
    const openAbove = spaceBelow < 165 && rect.top > 180;

    setCoords({
      left: clampedLeft,
      width,
      ...(openAbove
        ? { bottom: Math.round(window.innerHeight - rect.top + 8) }
        : { top: Math.round(rect.bottom + 8) })
    });
  }, [open, align]);

  useEffect(() => {
    if (!open) return;

    const close = () => setOpen(false);
    const onPointerDown = (e: PointerEvent) => {
      if (rootRef.current && !rootRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") setOpen(false);
    };

    window.addEventListener("pointerdown", onPointerDown);
    window.addEventListener("keydown", onKeyDown);
    window.addEventListener("resize", close);
    window.addEventListener("scroll", close, true);
    return () => {
      window.removeEventListener("pointerdown", onPointerDown);
      window.removeEventListener("keydown", onKeyDown);
      window.removeEventListener("resize", close);
      window.removeEventListener("scroll", close, true);
    };
  }, [open]);

  return (
    <span class="helptip" ref={rootRef}>
      <button
        ref={btnRef}
        type="button"
        class={open ? "helptip-btn helptip-btn-open" : "helptip-btn"}
        aria-label={`About ${title}`}
        aria-expanded={open}
        title="Show explanation"
        onClick={(e) => {
          e.preventDefault();
          e.stopPropagation();
          setOpen((prev) => !prev);
        }}
      >
        ?
      </button>
      {open && coords ? (
        <div
          class="helptip-popover"
          role="dialog"
          aria-label={title}
          style={{
            position: "fixed",
            left: `${coords.left}px`,
            width: `${coords.width}px`,
            ...(coords.top !== undefined ? { top: `${coords.top}px` } : {}),
            ...(coords.bottom !== undefined ? { bottom: `${coords.bottom}px` } : {})
          }}
          onClick={(e) => e.stopPropagation()}
        >
          <div class="helptip-title">{title}</div>
          {body ? <p class="helptip-body">{body}</p> : null}
          {onText || offText ? (
            <div class="helptip-states">
              {onText ? (
                <div class="helptip-state-row">
                  <span class="helptip-state-tag helptip-state-on">{onLabel}</span>
                  <span>{onText}</span>
                </div>
              ) : null}
              {offText ? (
                <div class="helptip-state-row">
                  <span class="helptip-state-tag helptip-state-off">{offLabel}</span>
                  <span>{offText}</span>
                </div>
              ) : null}
            </div>
          ) : null}
        </div>
      ) : null}
    </span>
  );
}
