import { useRef, useState } from "preact/hooks";
import type { MacroDragItem } from "../../bridge/types";

export interface DragGhostState {
  item: MacroDragItem;
  title: string;
  x: number;
  y: number;
}

export function useMacroCanvasDrag(
  stepCount: number,
  onDrop: (item: MacroDragItem, insertion: number) => void
) {
  const [dragState, setDragState] = useState<DragGhostState | null>(null);
  const [dropIndex, setDropIndex] = useState<number | null>(null);
  const dragCleanupRef = useRef<(() => void) | null>(null);
  const draftStepCountRef = useRef(0);
  draftStepCountRef.current = stepCount;
  const dropHandlerRef = useRef<(item: MacroDragItem, insertion: number) => void>(() => {});
  dropHandlerRef.current = onDrop;

  function computeCanvasDropIndex(clientX: number, clientY: number): number | null {
    const canvas = document.querySelector(".macro-canvas") as HTMLElement | null;
    if (!canvas) return null;
    const cRect = canvas.getBoundingClientRect();
    if (clientX < cRect.left || clientX > cRect.right || clientY < cRect.top || clientY > cRect.bottom) {
      return null;
    }
    const rows = canvas.querySelectorAll<HTMLElement>("[data-step-index]");
    if (rows.length === 0) return 0;
    for (let i = 0; i < rows.length; i++) {
      const row = rows[i];
      const idx = Number(row.dataset.stepIndex);
      const rect = row.getBoundingClientRect();
      if (clientY < rect.top + rect.height / 2) return idx;
    }
    return draftStepCountRef.current;
  }

  function findScrollableContainer(start: HTMLElement | null): HTMLElement {
    let cur = start?.parentElement ?? null;
    while (cur && cur !== document.documentElement) {
      const oy = window.getComputedStyle(cur).overflowY;
      if ((oy === "auto" || oy === "scroll") && cur.scrollHeight > cur.clientHeight + 1) {
        return cur;
      }
      cur = cur.parentElement;
    }
    return (document.scrollingElement as HTMLElement | null) ?? document.documentElement;
  }

  function beginPointerDrag(item: MacroDragItem, title: string, downEvent: PointerEvent) {
    dragCleanupRef.current?.();

    let active = false;
    let rafId = 0;
    let lastX = downEvent.clientX;
    let lastY = downEvent.clientY;
    const startX = downEvent.clientX;
    const startY = downEvent.clientY;

    const updateHover = () => {
      const nextDrop = computeCanvasDropIndex(lastX, lastY);
      setDropIndex((prev) => (prev === nextDrop ? prev : nextDrop));
    };

    const tickEdgeScroll = () => {
      if (!active) return;
      const canvas = document.querySelector(".macro-canvas") as HTMLElement | null;
      const scroller = findScrollableContainer(canvas);
      const isDoc = scroller === document.documentElement || scroller === document.body;
      const topBound = isDoc ? 0 : scroller.getBoundingClientRect().top;
      const bottomBound = isDoc ? window.innerHeight : scroller.getBoundingClientRect().bottom;
      const edgePx = 56;
      let delta = 0;
      if (lastY < topBound + edgePx) {
        delta = -Math.ceil(((topBound + edgePx - lastY) / edgePx) * 12);
      } else if (lastY > bottomBound - edgePx) {
        delta = Math.ceil(((lastY - (bottomBound - edgePx)) / edgePx) * 12);
      }
      if (delta !== 0) {
        scroller.scrollTop += delta;
        updateHover();
      }
      rafId = window.requestAnimationFrame(tickEdgeScroll);
    };

    const cleanup = () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onCancel);
      window.removeEventListener("wheel", onWheel, true);
      window.removeEventListener("keydown", onKeyDown, true);
      if (rafId) window.cancelAnimationFrame(rafId);
      document.body.classList.remove("is-dragging-block");
      setDragState(null);
      setDropIndex(null);
      if (dragCleanupRef.current === cleanup) dragCleanupRef.current = null;
    };

    const onMove = (e: PointerEvent) => {
      lastX = e.clientX;
      lastY = e.clientY;
      if (!active) {
        if (Math.hypot(lastX - startX, lastY - startY) < 6) return;
        active = true;
        document.body.classList.add("is-dragging-block");
        window.getSelection()?.removeAllRanges();
        rafId = window.requestAnimationFrame(tickEdgeScroll);
      }
      setDragState({ item, title, x: lastX, y: lastY });
      updateHover();
    };

    const onWheel = () => {
      if (!active) return;
      window.requestAnimationFrame(updateHover);
    };

    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape" && active) {
        e.preventDefault();
        e.stopPropagation();
        cleanup();
      }
    };

    const onUp = (e: PointerEvent) => {
      const wasActive = active;
      const finalDrop = wasActive ? computeCanvasDropIndex(e.clientX, e.clientY) : null;
      cleanup();
      if (!wasActive) return;
      const swallowClick = (ev: MouseEvent) => {
        ev.preventDefault();
        ev.stopPropagation();
      };
      window.addEventListener("click", swallowClick, true);
      window.setTimeout(() => window.removeEventListener("click", swallowClick, true), 80);
      if (finalDrop !== null) dropHandlerRef.current(item, finalDrop);
    };

    const onCancel = () => cleanup();

    dragCleanupRef.current = cleanup;
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onCancel);
    window.addEventListener("wheel", onWheel, true);
    window.addEventListener("keydown", onKeyDown, true);
  }

  function cleanupDrag() {
    dragCleanupRef.current?.();
  }

  return {
    dragState,
    dropIndex,
    beginPointerDrag,
    cleanupDrag
  };
}
