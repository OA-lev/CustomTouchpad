import { getBridgeTimeoutMs } from "./manifest.generated";

type BridgeResponse<T = unknown> = {
  type: "res";
  id: string;
  ok: boolean;
  payload?: T;
  error?: string | null;
};

type BridgeEvent<T = unknown> = {
  type: "evt";
  event: string;
  payload?: T;
};

type Listener<T = unknown> = (payload: T) => void;

const pending = new Map<string, { resolve: (v: unknown) => void; reject: (e: Error) => void; timer: number }>();
const listeners = new Map<string, Set<Listener>>();
let hooked = false;

export function isWebViewBridgeAvailable(): boolean {
  return Boolean(window.chrome?.webview);
}

let seq = 0;

function ensureHooked(): void {
  if (hooked || !window.chrome?.webview) return;
  hooked = true;
  window.chrome.webview.addEventListener("message", (ev: MessageEvent) => {
    const raw = typeof ev.data === "string" ? JSON.parse(ev.data) : ev.data;
    if (raw?.type === "res") {
      const msg = raw as BridgeResponse;
      const waiter = pending.get(msg.id);
      if (!waiter) return;
      window.clearTimeout(waiter.timer);
      pending.delete(msg.id);
      if (msg.ok) waiter.resolve(msg.payload);
      else waiter.reject(new Error(msg.error || "Bridge error"));
      return;
    }
    if (raw?.type === "evt") {
      const evt = raw as BridgeEvent;
      if (evt.event === "touch.live" && evt.payload) {
        window.dispatchEvent(new CustomEvent("ptp:live-touch", { detail: evt.payload }));
      }
      const set = listeners.get(evt.event);
      if (set) set.forEach((fn) => fn(evt.payload));
    }
  });
}

export function bridgeCall<T = unknown>(method: string, payload: unknown = {}): Promise<T> {
  ensureHooked();
  if (!window.chrome?.webview) {
    return import("./previewMock").then((m) => m.handlePreviewCall(method, payload) as T);
  }
  return new Promise<T>((resolve, reject) => {
    const id = "r-" + ++seq;
    const timeoutMs = getBridgeTimeoutMs(method);
    const timer = window.setTimeout(() => {
      if (pending.delete(id)) {
        reject(new Error("Bridge request timed out."));
      }
    }, timeoutMs);
    pending.set(id, { resolve: resolve as (v: unknown) => void, reject, timer });
    window.chrome!.webview!.postMessage({ type: "req", id, method, payload });
  });
}

export function onBridgeEvent<T = unknown>(eventName: string, listener: Listener<T>): () => void {
  ensureHooked();
  let set = listeners.get(eventName);
  if (!set) {
    set = new Set();
    listeners.set(eventName, set);
  }
  const wrapped = listener as Listener;
  set.add(wrapped);
  return () => set!.delete(wrapped);
}

declare global {
  interface Window {
    chrome?: {
      webview?: {
        postMessage(message: unknown): void;
        addEventListener(type: "message", handler: (ev: MessageEvent) => void): void;
      };
    };
  }
}
