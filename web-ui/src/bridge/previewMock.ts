import type {
  AppBootstrapState,
  BindingDto,
  CalismaModu,
  ContextConditionDto,
  GestureItemDto,
  GesturePointDto,
  GestureStudioSnapshot,
  ImageTemplateDto,
  SettingsPatchPayload,
  TouchpadMapSnapshot,
  TrainingStateDto,
  TriggerRefDto
} from "./types";

let previewTemplates: ImageTemplateDto[] = [
  {
    id: "tpl_demo_onayla",
    name: "Confirm Button",
    width: 88,
    height: 32,
    censored: true,
    appHint: "Preview",
    searchScopeMode: "ActiveWindow",
    quadrant: "TopLeft",
    disambiguationMode: "NearestToAnchor",
    enableColorGate: true,
    themeInvariant: false,
    enableClearTypeFilter: false,
    enableMultiScale: false,
    minScore: 0.86,
    previewDataUrl: null
  },
  {
    id: "tpl_demo_gonder",
    name: "Send Icon",
    width: 36,
    height: 36,
    censored: false,
    appHint: "Preview",
    searchScopeMode: "ActiveWindow",
    quadrant: "TopLeft",
    disambiguationMode: "NearestToAnchor",
    enableColorGate: false,
    themeInvariant: true,
    enableClearTypeFilter: false,
    enableMultiScale: false,
    minScore: 0.88,
    previewDataUrl: null
  }
];

let previewSeq = 1;

function nowTimeText(): string {
  const d = new Date();
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

function resolvePreviewTheme(tema: string): "dark" | "light" {
  if (tema === "Acik") return "light";
  if (tema === "Sistem") {
    return window.matchMedia?.("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }
  return "dark";
}

function previewModeLabel(mode: CalismaModu): string {
  if (mode === "Etkin") return "Command Mode";
  if (mode === "Duraklatildi") return "Paused";
  return "Diagnostic (no commands)";
}

let previewState: AppBootstrapState = {
  mode: "Tani",
  modeLabel: "Diagnostic (no commands)",
  status: "Browser preview mode: the live app connects inside the WebView2 window.",
  resolvedTheme: "dark",
  deviceMissing: false,
  clickGuardActive: false,
  clickGuardInstalled: false,
  startWithWindows: false,
  settingsPath: "%LOCALAPPDATA%\\CustomTouchpad\\ayarlar.json",
  traceFolder: "%LOCALAPPDATA%\\CustomTouchpad\\gunluk",
  broadcastStatus: "Off",
  recentEvents: [
    { time: "17:50:12", text: "Diagnostic mode: commands and sliders are paused." },
    { time: "17:49:58", text: "Preview session started." }
  ],
  settings: {
    bloke_jestleri: false,
    imlec_yakalama: true,
    tik_engelleme: false,
    fiziksel_tik_engelleme: false,
    tepsiye_kucult: true,
    tepside_baslat: false,
    baslangic_modu: "Tani",
    son_calisma_modu: null,
    tema: "Koyu",
    dil: "en",
    oyun_korumasi: true,
    gizli_one_getir: false,
    hata_sonrasi_arkaya_at: false,
    hata_sonrasi_arkaya_bekle_ms: 1000,
    pano_onizleme: true,
    pano_overlay_konum: "bottom-right",
    pano_temizleme_modu: "never",
    pano_temizleme_dk: 30,
    pano_tumunu_sil_onay: "confirm",
    pano_otomatik_yakala: false,
    pano_gecmis_log: false,
    pano_gecmis_gorsel_kaydet: false,
    ses_yayin: false,
    ses_yayin_mikrofon: false,
    ses_oyunlarda: false,
    sol_kenar_modu: "Volume",
    alt_kenar_modu: "Brightness",
    sag_kenar_modu: "CustomMacro",
    ust_kenar_modu: "DynamicBar",
    iki_parmak_yakinlastirma_engelle: false,
    iki_parmak_kaydirma_engelle: false,
    iki_parmak_tik_engelle: false,
    ebru_ses_duzeyi: "35",
    ebru_ses_karakteri: "Ebru",
    uc_parmak_modu: "Discrete"
  },
  counts: {
    gestures: 4,
    macros: 4,
    bindings: 5,
    sounds: 2
  }
};

let previewMap: TouchpadMapSnapshot = {
  macros: [
    { id: "m-1", name: "Open new tab", kind: "Windows", kindLabel: "Windows", available: true, legacy: false },
    { id: "m-2", name: "Close tab", kind: "Windows", kindLabel: "Windows", available: true, legacy: false },
    { id: "m-3", name: "Play / Pause media", kind: "System", kindLabel: "System", available: true, legacy: false },
    { id: "m-4", name: "Add note", kind: "Windows", kindLabel: "Windows", available: true, legacy: false }
  ],
  gestures: [
    { id: "g-1", name: "V Gesture", available: true },
    { id: "g-2", name: "Up Z", available: true }
  ],
  classes: [
    {
      id: "c-browsers",
      name: "Browsers",
      members: [{ kind: "ExecutablePath", value: "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe" }]
    },
    {
      id: "c-editors",
      name: "Text editors",
      members: [{ kind: "ExecutablePath", value: "C:\\Windows\\System32\\notepad.exe" }]
    }
  ],
  templates: [
    {
      id: "t-1",
      classId: "c-browsers",
      name: "Open new tab",
      description: "Opens a new tab when a browser is focused.",
      suggestedSteps: ["Target: pick browser window with AltGr", "Invoke step on the New Tab button"]
    }
  ],
  bindings: [
    {
      id: "b-1",
      trigger: { kind: "RegionTap", region: 2, count: 1 },
      triggerLabel: "Zone 2 • 1 tap",
      macroId: "m-3",
      macroName: "Play / Pause media",
      macroKind: "System",
      condition: { kind: "Global" },
      conditionLabel: "Always",
      priority: 0,
      enabled: true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    },
    {
      id: "b-2",
      trigger: { kind: "RegionTap", region: 2, count: 2 },
      triggerLabel: "Zone 2 • 2 taps",
      macroId: "m-1",
      macroName: "Open new tab",
      macroKind: "Windows",
      condition: { kind: "ForegroundApplicationClass", classId: "c-browsers" },
      conditionLabel: "Group: Browsers",
      priority: 0,
      enabled: true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    },
    {
      id: "b-3",
      trigger: { kind: "CornerTap", region: 2 },
      triggerLabel: "Top-right corner • tap",
      macroId: "m-2",
      macroName: "Close tab",
      macroKind: "Windows",
      condition: { kind: "ForegroundApplicationClass", classId: "c-browsers" },
      conditionLabel: "Group: Browsers",
      priority: 0,
      enabled: true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    },
    {
      id: "b-4",
      trigger: { kind: "MultiTap", fingers: 3, count: 1 },
      triggerLabel: "3 fingers • 1 tap",
      macroId: "m-3",
      macroName: "Play / Pause media",
      macroKind: "System",
      condition: { kind: "Global" },
      conditionLabel: "Always",
      priority: 0,
      enabled: true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    },
    {
      id: "b-5",
      trigger: { kind: "Gesture", gestureId: "g-1" },
      triggerLabel: "Gesture • V Gesture",
      macroId: "m-4",
      macroName: "Add note",
      macroKind: "Windows",
      condition: { kind: "Global" },
      conditionLabel: "Always",
      priority: 0,
      enabled: true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    }
  ],
  edgeModes: {
    left: "Volume",
    bottom: "Brightness",
    right: "CustomMacro",
    top: "DynamicBar"
  },
  flags: {
    tik_engelleme: false,
    fiziksel_tik_engelleme: false,
    bloke_jestleri: false,
    uc_parmak_modu: "Discrete"
  },
  regionTapAdvisory: [2]
};

function syncPreviewMapFromSettings(): TouchpadMapSnapshot {
  previewMap = {
    ...previewMap,
    edgeModes: {
      left: previewState.settings.sol_kenar_modu,
      bottom: previewState.settings.alt_kenar_modu,
      right: previewState.settings.sag_kenar_modu ?? "CustomMacro",
      top: previewState.settings.ust_kenar_modu ?? "DynamicBar"
    },
    flags: {
      tik_engelleme: previewState.settings.tik_engelleme,
      fiziksel_tik_engelleme: previewState.settings.fiziksel_tik_engelleme ?? previewState.settings.tik_engelleme,
      bloke_jestleri: previewState.settings.bloke_jestleri,
      uc_parmak_modu: previewState.settings.uc_parmak_modu ?? "Discrete"
    }
  };
  previewState = {
    ...previewState,
    counts: {
      ...previewState.counts,
      bindings: previewMap.bindings.length
    }
  };
  return structuredClone(previewMap);
}

function previewTriggerLabel(t: TriggerRefDto): string {
  if (t.kind === "Gesture") {
    const g = previewMap.gestures.find((x) => x.id === t.gestureId);
    return `Gesture • ${g?.name ?? t.gestureId ?? ""}`;
  }
  if (t.kind === "RegionTap") return `Zone ${t.region} • ${t.count} tap`;
  if (t.kind === "RegionClick") return `Zone ${t.region} • ${t.button} click`;
  if (t.kind === "RegionHold") return `Zone ${t.region} • hold`;
  if (t.kind === "RegionFlick") return `Zone ${t.region} • ${t.direction} flick`;
  if (t.kind === "CornerTap") return `${t.region}. corner • tap`;
  if (t.kind === "CornerPull") return `${t.region}. corner • diagonal pull`;
  if (t.kind === "EdgeSwipe")
    return `${t.edge === "Left" ? "Left" : t.edge === "Right" ? "Right" : t.edge === "Top" ? "Top" : "Bottom"} edge • ${t.direction}`;
  if (t.kind === "MultiTap") return `${t.fingers} fingers • ${t.count} tap`;
  if (t.kind === "MultiHold") return `${t.fingers} fingers • hold`;
  if (t.kind === "MultiPinch") return `${t.fingers} fingers • pinch`;
  if (t.kind === "MultiSpread") return `${t.fingers} fingers • spread`;
  if (t.kind === "TipTap") return `TipTap (1+1) • ${t.direction === "Left" ? "left" : "right"} tap`;
  return `${t.fingers} fingers • ${t.direction} swipe`;
}

function previewConditionLabel(c: ContextConditionDto): string {
  if (c.kind === "Global") return "Always";
  if (c.kind === "ForegroundApplication") return `App: ${c.application?.value ?? ""}`;
  const cls = previewMap.classes.find((x) => x.id === c.classId);
  return `Group: ${cls?.name ?? "deleted group"}`;
}

function samplePolyline(strokes: [number, number][][]): GesturePointDto[] {
  const out: GesturePointDto[] = [];
  strokes.forEach((pts, strokeId) => {
    for (let i = 0; i < pts.length - 1; i++) {
      const [x1, y1] = pts[i];
      const [x2, y2] = pts[i + 1];
      const steps = 16;
      for (let s = 0; s < steps; s++) {
        const t = s / steps;
        out.push({ x: x1 + (x2 - x1) * t, y: y1 + (y2 - y1) * t, id: strokeId });
      }
    }
    const last = pts[pts.length - 1];
    out.push({ x: last[0], y: last[1], id: strokeId });
  });
  return out;
}

let previewGestures: GestureItemDto[] = [
  {
    name: "V_SHAPE",
    orientationSensitive: false,
    bindingCount: 1,
    points: samplePolyline([[[15, 20], [50, 82], [85, 20]]])
  },
  {
    name: "Z_UP",
    orientationSensitive: true,
    bindingCount: 0,
    points: samplePolyline([[[20, 22], [82, 22], [18, 78], [82, 78]]])
  },
  {
    name: "DOUBLE_LINE",
    orientationSensitive: false,
    bindingCount: 0,
    points: samplePolyline([
      [[18, 36], [82, 36]],
      [[18, 66], [82, 66]]
    ])
  }
];

let previewTraining: TrainingStateDto = {
  active: false,
  gestureName: "",
  orientationSensitive: false,
  stage: "Idle",
  acceptedCount: 0,
  message: "",
  finished: false,
  awaitingFirstConfirm: false,
  awaitingConflictConfirm: false,
  conflictGestureName: null,
  conflictScore: 0,
  firstDrawingPoints: []
};

function getPreviewGestureSnapshot(): GestureStudioSnapshot {
  previewState = {
    ...previewState,
    counts: { ...previewState.counts, gestures: previewGestures.length }
  };
  return structuredClone({ gestures: previewGestures, training: previewTraining });
}

export function handlePreviewCall(method: string, payload: unknown): unknown {
  if (method === "app.bootstrap" || method === "app.reloadSettings") {
    previewState = {
      ...previewState,
      resolvedTheme: resolvePreviewTheme(previewState.settings.tema)
    };
    return structuredClone(previewState);
  }
  if (method === "app.setMode") {
    const mode = ((payload as { mode?: CalismaModu })?.mode ?? "Tani") as CalismaModu;
    const label = previewModeLabel(mode);
    const msg = `${label}.`;
    previewState = {
      ...previewState,
      mode,
      modeLabel: label,
      status: msg,
      clickGuardActive: mode !== "Duraklatildi" && previewState.settings.tik_engelleme,
      recentEvents: [{ time: nowTimeText(), text: msg }, ...(previewState.recentEvents ?? [])].slice(0, 10)
    };
    return structuredClone(previewState);
  }
  if (method === "settings.patch") {
    const patch = (payload ?? {}) as SettingsPatchPayload;
    const nextSettings = { ...previewState.settings, ...patch };
    delete (nextSettings as Record<string, unknown>).startWithWindows;
    previewState = {
      ...previewState,
      startWithWindows: patch.startWithWindows ?? previewState.startWithWindows,
      resolvedTheme: resolvePreviewTheme(nextSettings.tema),
      clickGuardActive: previewState.mode !== "Duraklatildi" && nextSettings.tik_engelleme,
      settings: nextSettings
    };
    syncPreviewMapFromSettings();
    return structuredClone(previewState);
  }
  if (method === "settings.previewEbruSound") {
    const p = (payload ?? {}) as { character?: string; level?: string };
    return {
      played: true,
      character: p.character ?? previewState.settings.ebru_ses_karakteri ?? "Ebru",
      level: p.level ?? previewState.settings.ebru_ses_duzeyi ?? "35"
    };
  }
  if (method === "map.getSnapshot") {
    return syncPreviewMapFromSettings();
  }
  if (method === "map.saveBinding") {
    const req = payload as {
      id?: string;
      trigger: TriggerRefDto;
      macroId: string;
      condition: ContextConditionDto;
      priority: number;
      enabled: boolean;
    };
    const macro = previewMap.macros.find((m) => m.id === req.macroId);
    const next: BindingDto = {
      id: req.id || "b-" + Date.now(),
      trigger: req.trigger,
      triggerLabel: previewTriggerLabel(req.trigger),
      macroId: req.macroId,
      macroName: macro?.name ?? req.macroId,
      macroKind: macro?.kind ?? "Windows",
      condition: req.condition,
      conditionLabel: previewConditionLabel(req.condition),
      priority: req.priority ?? 0,
      enabled: req.enabled ?? true,
      reviewRequired: false,
      reviewReason: "",
      conflict: false,
      conflictText: ""
    };
    previewMap = {
      ...previewMap,
      bindings: [...previewMap.bindings.filter((b) => b.id !== next.id), next]
    };
    return { savedId: next.id, snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.deleteBinding") {
    const id = (payload as { id: string }).id;
    previewMap = { ...previewMap, bindings: previewMap.bindings.filter((b) => b.id !== id) };
    return { snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.explainTrigger") {
    const trigger = (payload as { trigger: TriggerRefDto }).trigger;
    const match = previewMap.bindings.find(
      (b) => b.enabled && JSON.stringify(b.trigger) === JSON.stringify(trigger)
    );
    return match
      ? {
          kind: "Selected",
          message: `Selected: ${match.macroName} • ${match.conditionLabel} • priority ${match.priority}.`,
          foreground: "Preview window",
          selectedBindingId: match.id,
          selectedMacroName: match.macroName
        }
      : {
          kind: "NoMatch",
          message: "No active binding for this trigger.",
          foreground: "Preview window",
          selectedBindingId: null,
          selectedMacroName: null
        };
  }
  if (method === "map.saveClass") {
    const req = payload as { id?: string; name: string };
    if (req.id) {
      previewMap = {
        ...previewMap,
        classes: previewMap.classes.map((c) => (c.id === req.id ? { ...c, name: req.name } : c))
      };
      return { savedId: req.id, snapshot: syncPreviewMapFromSettings() };
    }
    const id = "c-" + Date.now();
    previewMap = {
      ...previewMap,
      classes: [...previewMap.classes, { id, name: req.name, members: [] }]
    };
    return { savedId: id, snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.deleteClass") {
    const id = (payload as { id: string }).id;
    previewMap = {
      ...previewMap,
      classes: previewMap.classes.filter((c) => c.id !== id),
      templates: previewMap.templates.filter((t) => t.classId !== id)
    };
    return { snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.removeClassMember") {
    const req = payload as { classId: string; kind: string; value: string };
    previewMap = {
      ...previewMap,
      classes: previewMap.classes.map((c) =>
        c.id === req.classId
          ? { ...c, members: c.members.filter((m) => !(m.kind === req.kind && m.value === req.value)) }
          : c
      )
    };
    return { snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.saveTemplate") {
    const req = payload as { id?: string; classId: string; name: string; description?: string };
    const id = req.id || "t-" + Date.now();
    const item = {
      id,
      classId: req.classId,
      name: req.name,
      description: req.description ?? "",
      suggestedSteps: []
    };
    previewMap = {
      ...previewMap,
      templates: [...previewMap.templates.filter((t) => t.id !== id), item]
    };
    return { savedId: id, snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "map.deleteTemplate") {
    const id = (payload as { id: string }).id;
    previewMap = { ...previewMap, templates: previewMap.templates.filter((t) => t.id !== id) };
    return { snapshot: syncPreviewMapFromSettings() };
  }
  if (method === "gesture.list") {
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.startTraining") {
    const req = payload as { name: string; orientationSensitive?: boolean; retrain?: boolean };
    const clean = (req.name || "").trim().toUpperCase();
    if (!clean) throw new Error("Enter a valid gesture name.");
    if (!req.retrain && previewGestures.some((g) => g.name === clean)) {
      throw new Error("This name is already saved.");
    }
    previewTraining = {
      active: true,
      gestureName: clean,
      orientationSensitive: Boolean(req.orientationSensitive),
      stage: "WaitingFirst",
      acceptedCount: 0,
      message: "Draw shape 1; pause briefly to finish.",
      finished: false,
      awaitingFirstConfirm: false,
      awaitingConflictConfirm: false,
      conflictGestureName: null,
      conflictScore: 0,
      firstDrawingPoints: []
    };
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.cancelTraining") {
    previewTraining = {
      active: false,
      gestureName: "",
      orientationSensitive: false,
      stage: "Idle",
      acceptedCount: 0,
      message: "Training cancelled.",
      finished: true,
      awaitingFirstConfirm: false,
      awaitingConflictConfirm: false,
      conflictGestureName: null,
      conflictScore: 0,
      firstDrawingPoints: []
    };
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.confirmFirst") {
    previewTraining = {
      ...previewTraining,
      stage: "WaitingSecond",
      acceptedCount: 1,
      awaitingFirstConfirm: false,
      message: "First drawing confirmed. Draw shape 2."
    };
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.retryFirst") {
    previewTraining = {
      ...previewTraining,
      stage: "WaitingFirst",
      acceptedCount: 0,
      awaitingFirstConfirm: false,
      firstDrawingPoints: [],
      message: "Retry the first drawing."
    };
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.confirmConflict" || method === "gesture.discardConflict") {
    previewTraining = {
      ...previewTraining,
      active: false,
      stage: "Idle",
      awaitingConflictConfirm: false,
      finished: true
    };
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.rename") {
    const req = payload as { oldName: string; newName: string };
    const clean = (req.newName || "").trim().toUpperCase();
    previewGestures = previewGestures.map((g) => (g.name === req.oldName ? { ...g, name: clean } : g));
    return getPreviewGestureSnapshot();
  }
  if (method === "gesture.delete") {
    const req = payload as { name: string };
    previewGestures = previewGestures.filter((g) => g.name !== req.name);
    return getPreviewGestureSnapshot();
  }
  if (method.startsWith("macro.") || method.startsWith("blueprint.") || method.startsWith("template.")) {
    return handlePreviewMacroCall(method, payload);
  }
  if (method.startsWith("clipboard.") || method.startsWith("sound.") || method.startsWith("logs.")) {
    return handlePreviewSettingsSubCall(method, payload);
  }
  if (method === "app.openClassicUi") return { opened: true };
  if (method === "app.exit") return { exiting: true };
  return {};
}

let previewClipboardSlots: import("./types").ClipboardSlotDto[] = [
  { slot: 1, filled: true, kind: "Text", textPreview: "https://developer.microsoft.com/en-us/microsoft-edge/webview2/", bytes: 62 },
  { slot: 2, filled: true, kind: "Rich text", textPreview: "CustomTouchpad checklist — 5 slices", bytes: 1480 },
  { slot: 3, filled: false, kind: "empty", textPreview: "", bytes: 0 },
  { slot: 4, filled: true, kind: "Image", textPreview: "1280×820 bitmap image", bytes: 428100 },
  { slot: 5, filled: false, kind: "empty", textPreview: "", bytes: 0 },
  { slot: 6, filled: false, kind: "empty", textPreview: "", bytes: 0 }
];

let previewSounds: import("./types").SoundItemDto[] = [
  { id: "snd-1", name: "Confirm Sound", fileName: "onay.wav" },
  { id: "snd-2", name: "Soft Chime", fileName: "bildirim.mp3" }
];

let previewTraceRows: import("./types").TraceRowDto[] = [
  { time: "20:48:11.204", level: "info", area: "input", stage: "contact", category: 0, message: "Single-finger touchpad contact detected (Zone 2).", group: "attempt:41", data: "{\"region\":2,\"x\":0.51,\"y\":0.24}" },
  { time: "20:48:11.209", level: "info", area: "trigger", stage: "admission", category: 1, message: "Diagnostic mode active: macro not executed.", group: "attempt:41", data: "{\"mode\":\"Tani\"}" },
  { time: "20:48:15.882", level: "warn", area: "driver", stage: "step", category: 4, message: "Warning raised because Notepad window was not in front.", group: "run:12", data: "{\"process\":\"notepad.exe\"}" },
  { time: "20:48:18.010", level: "info", area: "editor", stage: "record", category: 3, message: "Block draft validated successfully.", group: "pick:7", data: "" }
];

function handlePreviewSettingsSubCall(method: string, payload: unknown): unknown {
  if (method === "clipboard.openHistoryLog") {
    return { ok: true, message: "Opened clipboard history folder (preview)." };
  }
  if (method === "clipboard.openPracticeWindows") {
    return { opened: true };
  }
  if (method === "clipboard.clearHistoryLog") {
    return { ok: true, message: "Clipboard history log cleared (preview)." };
  }
  if (method === "clipboard.setupRecommended") {
    return { message: "Recommended shortcuts ready for 6 clipboard slots (preview)." };
  }
  if (method === "clipboard.list") {
    return { slots: previewClipboardSlots };
  }
  if (method === "clipboard.setText") {
    const req = payload as { slot: number; text: string };
    const text = req.text ?? "";
    previewClipboardSlots = previewClipboardSlots.map((s) =>
      s.slot === req.slot
        ? text
          ? { ...s, filled: true, kind: "text", textPreview: text.slice(0, 40), fullText: text, imageDataUrl: null, bytes: text.length * 2 }
          : { ...s, filled: false, kind: "empty", textPreview: "", fullText: "", imageDataUrl: null, bytes: 0 }
        : s
    );
    return { ok: true, message: text ? `Slot ${req.slot} saved.` : `Slot ${req.slot} cleared.`, slots: previewClipboardSlots };
  }
  if (method === "clipboard.pasteFromSystem") {
    const req = payload as { slot: number };
    const sample = "Sample text pasted from clipboard";
    previewClipboardSlots = previewClipboardSlots.map((s) =>
      s.slot === req.slot
        ? { ...s, filled: true, kind: "text", textPreview: sample, fullText: sample, imageDataUrl: null, bytes: sample.length * 2 }
        : s
    );
    return { ok: true, message: `Slot ${req.slot}: text captured (preview).`, slots: previewClipboardSlots };
  }
  if (method === "clipboard.copyToSystem") {
    const req = payload as { slot: number };
    return { ok: true, message: `Slot ${req.slot} copied to clipboard (preview).`, slots: previewClipboardSlots };
  }
  if (method === "clipboard.clearSlot") {
    const req = payload as { slot: number };
    previewClipboardSlots = previewClipboardSlots.map((s) =>
      s.slot === req.slot ? { ...s, filled: false, kind: "empty", textPreview: "", fullText: "", imageDataUrl: null, bytes: 0 } : s
    );
    return { message: `Slot ${req.slot} cleared.`, slots: previewClipboardSlots };
  }
  if (method === "clipboard.clearAll") {
    previewClipboardSlots = previewClipboardSlots.map((s) => ({ ...s, filled: false, kind: "empty", textPreview: "", bytes: 0 }));
    return { message: "All clipboard slots cleared.", slots: previewClipboardSlots };
  }
  if (method === "sound.list") {
    return {
      items: previewSounds,
      broadcastStatus: previewState.settings.ses_yayin ? "Broadcast: VB-Cable (preview)" : "Broadcast off",
      error: null
    };
  }
  if (method === "sound.addDialog") {
    const next: import("./types").SoundItemDto = { id: "snd-" + Date.now(), name: "New Clip", fileName: "efekt.wav" };
    previewSounds = [...previewSounds, next];
    return { cancelled: false, item: next, error: null, list: { items: previewSounds, broadcastStatus: "Broadcast off" } };
  }
  if (method === "sound.delete") {
    const req = payload as { id: string };
    previewSounds = previewSounds.filter((s) => s.id !== req.id);
    return { items: previewSounds, broadcastStatus: "Broadcast off" };
  }
  if (method === "sound.play") {
    return { status: "Verified", message: "Sound played in preview." };
  }
  if (method === "sound.stopAll") {
    return { status: "Verified", message: "All sounds stopped." };
  }
  if (method === "logs.snapshot") {
    const req = (payload || {}) as { categories?: boolean[]; warningsOnly?: boolean; query?: string };
    const cats = req.categories ?? [true, true, true, true, true, true];
    const q = (req.query ?? "").trim().toLowerCase();
    const filtered = previewTraceRows.filter((r) => {
      if (cats[r.category] === false) return false;
      if (req.warningsOnly && r.level !== "warn" && r.level !== "error") return false;
      if (q && !`${r.message} ${r.area} ${r.stage} ${r.data}`.toLowerCase().includes(q)) return false;
      return true;
    });
    return {
      rows: filtered,
      totalCount: previewTraceRows.length,
      filteredCount: filtered.length,
      folder: previewState.traceFolder,
      currentFile: "gunluk-bugun.jsonl",
      writeFailures: 0,
      failureBundles: []
    };
  }
  if (method === "logs.clearView") {
    previewTraceRows = [];
    return { cleared: true, totalCount: 0 };
  }
  if (method === "logs.openFolder" || method === "logs.openFailureBundle") {
    return { opened: true };
  }
  return {};
}

interface PreviewDraftState {
  id: string;
  name: string;
  dirty: boolean;
  bringToFront: boolean;
  launchIfNotRunning: boolean;
  launchArguments: string;
  launchTimeoutMs: number;
  windowScope: "OnlyListed" | "CurrentDocument";
  selectedIndex: number;
  pickerActive: boolean;
  pickerMode: string;
  notice: string | null;
  target: { title: string; app: string; executablePath: string; className: string } | null;
  steps: import("./types").DraftStepDto[];
}

const PREVIEW_CATALOG: import("./types").MacroCatalogDto = {
  categories: [
    "Apps & Launch",
    "Windows",
    "Wait",
    "Keyboard & Typing",
    "Text",
    "Clipboard",
    "Flow",
    "Audio & Media",
    "Display & Power",
    "Files & System",
    "Variables & Prompts",
    "Web",
    "Timing",
    "Visual Mouse"
  ],
  blocks: [
    { index: 0, category: "Apps & Launch", icon: "⊕", title: "Pick element in app", description: "Picks a window element with AltGr.", kind: "Unsupported", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: true, params: [] },
    { index: 1, category: "Apps & Launch", icon: "↗", title: "Launch app", description: "Starts a program.", kind: "SystemCommand", command: "open.app", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "path", title: "App", kind: "file", required: true, choices: [], min: 0, max: 0 }, { name: "args", title: "Arguments", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 2, category: "Windows", icon: "↗", title: "Bring window to front", description: "Activates the target window.", kind: "FocusWindow", command: "", requiresTarget: true, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 3, category: "Wait", icon: "◷", title: "Wait", description: "Waits for the specified duration.", kind: "Delay", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 4, category: "Wait", icon: "◷", title: "Wait for new window", description: "Picks an element from a newly opened window.", kind: "WaitForNewWindow", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: true, params: [] },
    { index: 5, category: "Keyboard & Typing", icon: "⌨", title: "Send shortcut", description: "Sends a key combination.", kind: "SendShortcut", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 6, category: "Keyboard & Typing", icon: "⌨", title: "Type text", description: "Types text into the focused field.", kind: "TypeText", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 7, category: "Text", icon: "◇", title: "Text template", description: "Builds text from variables.", kind: "SystemCommand", command: "text.template", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "template", title: "Template", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 8, category: "Clipboard", icon: "▤", title: "Read clipboard text", description: "Reads clipboard text into a variable.", kind: "SystemCommand", command: "clipboard.read", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 9, category: "Clipboard", icon: "▤", title: "Copy to clipboard", description: "Writes text to the clipboard.", kind: "SystemCommand", command: "clipboard.setText", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "text", title: "Text", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 10, category: "Flow", icon: "◇", title: "If", description: "Adds a conditional branch group.", kind: "IfBegin", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 11, category: "Flow", icon: "↻", title: "Repeat N times", description: "Repeats the nested steps.", kind: "LoopBegin", command: "group.repeat", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 12, category: "Flow", icon: "⏱", title: "Time limit", description: "Stops the group when time runs out.", kind: "TimeLimitBegin", command: "group.timeLimit", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 13, category: "Audio & Media", icon: "♪", title: "Stop media", description: "Stops playing media.", kind: "SystemCommand", command: "media.stop", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 14, category: "Audio & Media", icon: "♪", title: "System volume", description: "Sets the volume level.", kind: "SystemCommand", command: "audio.setSystemVolume", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "level", title: "Level (%)", kind: "int", required: true, choices: [], min: 0, max: 100 }] },
    { index: 15, category: "Display & Power", icon: "◉", title: "Turn off display", description: "Turns off the display.", kind: "SystemCommand", command: "system.monitorOff", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [] },
    { index: 16, category: "Files & System", icon: "◇", title: "Append text to file", description: "Appends a line to a file.", kind: "SystemCommand", command: "file.appendText", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "path", title: "File", kind: "file", required: true, choices: [], min: 0, max: 0 }, { name: "text", title: "Text", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 17, category: "Variables & Prompts", icon: "◇", title: "Show notification", description: "Shows a desktop notification.", kind: "SystemCommand", command: "notify.show", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "başlık", title: "Title", kind: "text", required: false, choices: [], min: 0, max: 0 }, { name: "metin", title: "Text", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 18, category: "Timing", icon: "◷", title: "Format date / time", description: "Formats the current date/time.", kind: "SystemCommand", command: "time.format", requiresTarget: false, requiresSelectedStep: false, requiresPicker: false, params: [{ name: "format", title: "Format", kind: "text", required: false, choices: [], min: 0, max: 0 }] },
    { index: 19, category: "Visual Mouse", icon: "⌖", title: "Click point", description: "Clicks relative to a visual anchor.", kind: "PointClick", command: "", requiresTarget: false, requiresSelectedStep: false, requiresPicker: true, params: [] }
  ],
  examples: [
    { id: "shutdown", title: "Shut down in 10 min" },
    { id: "meeting", title: "Prepare for meeting" },
    { id: "saveCopy", title: "Save & copy with date" },
    { id: "pomodoro", title: "25 min focus timer" }
  ],
  questions: [
    { index: 0, shortTitle: "Other windows", title: "Allow running in other windows of the same app?", yes: "Runs in the currently active window of the same app", no: "Only runs in the recorded window", help: "No: only the recorded window. Yes: any active window of the same app." },
    { index: 1, shortTitle: "Ask if missing", title: "Ask if the window is missing?", yes: "Asks and remembers the new window", no: "Stops without doing anything", help: "Lets you pick a replacement window if closed or renamed." },
    { index: 2, shortTitle: "Launch if closed", title: "Launch the app if closed?", yes: "Launches the app first, then runs steps", no: "Stops and reports the app is closed", help: "Starts the app and waits until ready before running steps." },
    { index: 3, shortTitle: "Bring to front", title: "Bring window to front before running?", yes: "Brings the window forward first (recommended)", no: "Tries without focusing; many apps ignore background input", help: "Yes (recommended): activates the target window first for reliable input in browsers, Spotify, Discord, and Electron apps." },
    { index: 4, shortTitle: "Trigger", title: "Bound trigger", yes: "Bound on Map", no: "Open Map to bind", help: "Choose which touchpad gesture or zone runs this macro in Touchpad Map." }
  ],
  conditionKinds: [
    { kind: "empty", title: "empty", usesValue: true, usesArg: false },
    { kind: "notEmpty", title: "not empty", usesValue: true, usesArg: false },
    { kind: "contains", title: "contains", usesValue: true, usesArg: true },
    { kind: "equals", title: "equals", usesValue: true, usesArg: true },
    { kind: "greater", title: "greater than", usesValue: true, usesArg: true },
    { kind: "less", title: "less than", usesValue: true, usesArg: true },
    { kind: "foregroundApp", title: "app in front", usesValue: false, usesArg: true }
  ],
  availableMacros: [
    { id: "m-notepad-date", name: "Append date to Notepad" },
    { id: "m-meeting-prep", name: "Prepare for meeting" },
    { id: "m-media-stop", name: "Stop media" }
  ],
  audioDevices: ["Speakers (Realtek High Definition Audio)", "Headset (USB Audio)"]
};

let previewMacros: import("./types").MacroSummaryDto[] = [
  {
    id: "m-notepad-date",
    name: "Append date to Notepad",
    technology: "Windows",
    technologyLabel: "Windows UI",
    editableInBlockEditor: true,
    stepCount: 6,
    ready: true,
    targetApp: "notepad.exe",
    targetTitle: "Untitled - Notepad",
    bringToFront: true,
    bindingCount: 2
  },
  {
    id: "m-meeting-prep",
    name: "Prepare for meeting",
    technology: "Windows",
    technologyLabel: "Windows UI",
    editableInBlockEditor: true,
    stepCount: 4,
    ready: true,
    targetApp: "ms-teams.exe",
    targetTitle: "Microsoft Teams",
    bringToFront: true,
    bindingCount: 1
  },
  {
    id: "m-media-stop",
    name: "Stop media",
    technology: "System",
    technologyLabel: "System",
    editableInBlockEditor: false,
    stepCount: 1,
    ready: true,
    targetApp: "System",
    targetTitle: "System command",
    bringToFront: false,
    bindingCount: 1
  }
];

function createInitialPreviewDraft(): PreviewDraftState {
  return {
    id: "m-notepad-date",
    name: "Append date to Notepad",
    dirty: false,
    bringToFront: true,
    launchIfNotRunning: false,
    launchArguments: "",
    launchTimeoutMs: 15000,
    windowScope: "CurrentDocument",
    selectedIndex: 1,
    pickerActive: false,
    pickerMode: "element",
    notice: null,
    target: {
      title: "Untitled - Notepad",
      app: "notepad.exe",
      executablePath: "C:\\Windows\\System32\\notepad.exe",
      className: "Notepad"
    },
    steps: [
      {
        index: 0,
        kind: "SystemCommand",
        kindLabel: "Format date / time",
        icon: "◉",
        title: "Format date / time",
        parameterText: "yyyy-MM-dd HH:mm",
        hasParameters: true,
        isMarker: false,
        palette: true,
        depth: 0,
        groupRole: null,
        accentHex: "#2F6FB0",
        output: "date1",
        repeat: 1,
        canRepeat: false,
        skip: false,
        text: JSON.stringify({ id: "time.format", args: { format: "yyyy-MM-dd HH:mm" } }),
        commandId: "time.format",
        commandArgs: { format: "yyyy-MM-dd HH:mm" },
        commandParams: [{ name: "format", title: "Format", kind: "text", required: false, choices: [], min: 0, max: 0 }],
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: false,
        supportReason: "",
        availableValues: ["tarih", "saat", "pano"],
        availableKinds: ["SystemCommand"],
        ready: true,
        elementName: "Untitled - Notepad",
        elementControlType: "Window"
      },
      {
        index: 1,
        kind: "IfBegin",
        kindLabel: "If",
        icon: "◇",
        title: "If",
        parameterText: "[date1] not empty",
        hasParameters: true,
        isMarker: true,
        palette: true,
        depth: 0,
        groupRole: "begin",
        accentHex: "#AB65D8",
        output: "",
        repeat: 1,
        canRepeat: false,
        skip: false,
        text: JSON.stringify({ kind: "notEmpty", value: "date1", arg: "", ignoreCase: true }),
        commandParams: [],
        condition: { kind: "notEmpty", value: "date1", arg: "", ignoreCase: true },
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: false,
        supportReason: "",
        availableValues: ["date1", "date", "time"],
        availableKinds: ["IfBegin"],
        ready: true,
        elementName: "Window",
        elementControlType: "Window"
      },
      {
        index: 2,
        kind: "AppendText",
        kindLabel: "Append text",
        icon: "▣",
        title: "Append to Text Editor",
        parameterText: "{{date1}} — Note:",
        hasParameters: true,
        isMarker: false,
        palette: false,
        depth: 1,
        groupRole: null,
        accentHex: "#4A4F58",
        output: "",
        repeat: 1,
        canRepeat: true,
        skip: false,
        text: "{{date1}} — Note:",
        commandParams: [],
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: true,
        supportReason: "",
        availableValues: ["date1"],
        availableKinds: ["AppendText", "SetText", "ClearText"],
        ready: true,
        elementName: "Text Editor",
        elementControlType: "Edit"
      },
      {
        index: 3,
        kind: "Else",
        kindLabel: "Else",
        icon: "◇",
        title: "Else",
        parameterText: "",
        hasParameters: false,
        isMarker: true,
        palette: true,
        depth: 0,
        groupRole: "middle",
        accentHex: "#AB65D8",
        output: "",
        repeat: 1,
        canRepeat: false,
        skip: false,
        text: "",
        commandParams: [],
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: false,
        supportReason: "",
        availableValues: [],
        availableKinds: ["Else"],
        ready: true,
        elementName: "Window",
        elementControlType: "Window"
      },
      {
        index: 4,
        kind: "Delay",
        kindLabel: "Wait",
        icon: "◷",
        title: "Wait 1.5 s",
        parameterText: "1.5 s",
        hasParameters: true,
        isMarker: false,
        palette: true,
        depth: 1,
        groupRole: null,
        accentHex: "#8A6A1F",
        output: "",
        repeat: 1,
        canRepeat: false,
        skip: false,
        text: "1500",
        delaySeconds: 1.5,
        commandParams: [],
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: false,
        supportReason: "",
        availableValues: [],
        availableKinds: ["Delay"],
        ready: true,
        elementName: "Window",
        elementControlType: "Window"
      },
      {
        index: 5,
        kind: "EndIf",
        kindLabel: "End If",
        icon: "◇",
        title: "End If",
        parameterText: "",
        hasParameters: false,
        isMarker: true,
        palette: true,
        depth: 0,
        groupRole: "end",
        accentHex: "#AB65D8",
        output: "",
        repeat: 1,
        canRepeat: false,
        skip: false,
        text: "",
        commandParams: [],
        isVisual: false,
        relaxedVisual: false,
        canDelete: true,
        canLocate: false,
        supportReason: "",
        availableValues: [],
        availableKinds: ["EndIf"],
        ready: true,
        elementName: "Window",
        elementControlType: "Window"
      }
    ]
  };
}

let previewDraft: PreviewDraftState = createInitialPreviewDraft();

function toDraftDto(d: PreviewDraftState): import("./types").MacroDraftDto {
  return {
    id: d.id,
    name: d.name,
    ready: d.steps.length > 0,
    dirty: d.dirty,
    isNew: false,
    stale: false,
    stateText: d.steps.length > 0 ? "Ready" : "New draft",
    selectedIndex: d.selectedIndex,
    canRestorePrevious: false,
    canRevertToBaseline: d.dirty,
    bringToFront: d.bringToFront,
    launchIfNotRunning: d.launchIfNotRunning,
    launchArguments: d.launchArguments,
    launchTimeoutMs: d.launchTimeoutMs,
    windowScope: d.windowScope,
    bindingCount: 2,
    settings: [d.bringToFront, d.launchIfNotRunning, d.windowScope === "OnlyListed", d.windowScope === "CurrentDocument", false],
    flowError: null,
    target: d.target,
    sections: d.target ? [{ value: "ana", label: `Main window — ${d.target.title}` }] : [],
    layoutOptions: [],
    steps: d.steps.map((s, idx) => ({ ...s, index: idx })),
    pickerActive: d.pickerActive,
    pickerMode: d.pickerMode,
    notice: d.notice
  };
}

function handlePreviewMacroCall(method: string, payload: unknown): unknown {
  if (method === "macro.list") {
    return { macros: previewMacros, isBusy: false, loadError: null };
  }
  if (method === "macro.getCatalog") {
    return PREVIEW_CATALOG;
  }
  if (method === "macro.getDraft") {
    return toDraftDto(previewDraft);
  }
  if (method === "macro.newDraft") {
    previewDraft = {
      id: "new-" + Date.now(),
      name: "New macro",
      dirty: true,
      bringToFront: false,
      launchIfNotRunning: false,
      launchArguments: "",
      launchTimeoutMs: 15000,
      windowScope: "OnlyListed",
      selectedIndex: -1,
      pickerActive: false,
      pickerMode: "element",
      notice: null,
      target: null,
      steps: []
    };
    return toDraftDto(previewDraft);
  }
  if (method === "macro.openDraft") {
    const req = payload as { id: string };
    previewDraft = createInitialPreviewDraft();
    const found = previewMacros.find((m) => m.id === req.id);
    if (found) {
      previewDraft.id = found.id;
      previewDraft.name = found.name;
    }
    return toDraftDto(previewDraft);
  }
  if (method === "macro.previewShowcase") {
    const req = payload as { id: string };
    const base = createInitialPreviewDraft();
    return toDraftDto({
      ...base,
      id: "preview-" + req.id,
      name: "Example: " + req.id,
      dirty: false,
      target: null,
      notice: null
    });
  }
  if (method === "macro.loadShowcase") {
    const req = payload as { id: string };
    previewDraft = {
      id: "showcase-" + req.id,
      name: "Example: " + req.id,
      dirty: true,
      bringToFront: false,
      launchIfNotRunning: false,
      launchArguments: "",
      launchTimeoutMs: 15000,
      windowScope: "OnlyListed",
      selectedIndex: -1,
      pickerActive: false,
      pickerMode: "element",
      notice: "Example macro opened as draft (preview).",
      target: null,
      steps: []
    };
    return {
      draft: toDraftDto(previewDraft),
      notice: previewDraft.notice
    };
  }
  if (method === "macro.saveDraft") {
    previewDraft.dirty = false;
    previewDraft.notice = "Makro saved.";
    previewMacros = previewMacros.map((m) => (m.id === previewDraft.id ? { ...m, name: previewDraft.name, stepCount: previewDraft.steps.length } : m));
    return { saved: true, id: previewDraft.id, draft: toDraftDto(previewDraft) };
  }
  if (method === "macro.delete") {
    const req = payload as { id: string };
    previewMacros = previewMacros.filter((m) => m.id !== req.id);
    return { deleted: true, id: req.id };
  }
  if (method === "macro.runDraft") {
    return { status: "Verified", message: "All steps verified in preview.", stepCount: previewDraft.steps.length };
  }
  if (method === "macro.mutateDraft") {
    const req = payload as Record<string, unknown>;
    const op = String(req.op ?? "");
    if (op === "setName") previewDraft.name = String(req.name ?? "");
    else if (op === "selectStep") previewDraft.selectedIndex = Number(req.index ?? -1);
    else if (op === "setSetting") {
      const idx = Number(req.index);
      const yes = Boolean(req.yes);
      if (idx === 0) previewDraft.windowScope = yes ? "CurrentDocument" : "OnlyListed";
      if (idx === 2) {
        previewDraft.launchIfNotRunning = yes;
        if (typeof req.launchArguments === "string") previewDraft.launchArguments = req.launchArguments;
        if (typeof req.launchTimeoutMs === "number") previewDraft.launchTimeoutMs = req.launchTimeoutMs;
      }
      if (idx === 3) previewDraft.bringToFront = yes;
    } else if (op === "insertBlock") {
      const spec = PREVIEW_CATALOG.blocks.find((b) => b.index === req.specIndex || (req.command && b.command === req.command) || b.kind === req.kind);
      if (spec) {
        const idx = previewDraft.steps.length;
        previewDraft.steps.push({
          index: idx,
          kind: spec.kind,
          kindLabel: spec.title,
          icon: spec.icon,
          title: spec.title,
          parameterText: spec.kind === "Delay" ? "4 s" : "",
          hasParameters: spec.params.length > 0 || spec.kind === "Delay" || spec.kind === "SendShortcut" || spec.kind === "TypeText",
          isMarker: false,
          palette: true,
          depth: 0,
          groupRole: null,
          accentHex: "#2F6FB0",
          output: "",
          repeat: 1,
          canRepeat: false,
          skip: false,
          text: spec.kind === "Delay" ? "4000" : "",
          commandId: spec.command || null,
          commandArgs: {},
          commandParams: spec.params,
          delaySeconds: spec.kind === "Delay" ? 4 : undefined,
          isVisual: false,
          relaxedVisual: false,
          canDelete: true,
          canLocate: false,
          supportReason: "",
          availableValues: [],
          availableKinds: [spec.kind],
          ready: true,
          elementName: "Window",
          elementControlType: "Window"
        });
        previewDraft.selectedIndex = idx;
      }
    } else if (op === "removeBlock") {
      const idx = Number(req.index);
      previewDraft.steps = previewDraft.steps.filter((_, i) => i !== idx);
    } else if (op === "updateStep") {
      const idx = Number(req.index);
      const step = previewDraft.steps[idx];
      if (step) {
        if (typeof req.skip === "boolean") step.skip = req.skip;
        if (typeof req.repeat === "number") step.repeat = req.repeat;
        if (typeof req.delaySeconds === "number") {
          step.delaySeconds = req.delaySeconds;
          step.title = `${req.delaySeconds} s wait`;
          step.parameterText = `${req.delaySeconds} sn`;
        }
        if (typeof req.text === "string") {
          step.text = req.text;
          step.parameterText = req.text;
        }
      }
    } else if (op === "startElementPick") {
      previewDraft.pickerActive = true;
      previewDraft.pickerMode = String(req.mode ?? "element");
      previewDraft.notice = "Hold AltGr and click an app element; Esc cancels picking.";
    } else if (op === "cancelElementPick") {
      previewDraft.pickerActive = false;
      previewDraft.notice = "Element picking cancelled.";
    }
    previewDraft.dirty = true;
    return toDraftDto(previewDraft);
  }
  if (method === "template.list") {
    return { items: previewTemplates };
  }
  if (method === "slider.list") {
    return { sliders: [], edgeAssignments: {} };
  }
  if (method === "slider.capture") {
    return { cancelled: true, slider: null, sliders: [] };
  }
  if (method === "slider.delete") {
    return { deleted: false, sliders: [], edgeAssignments: {} };
  }
  if (method === "slider.test") {
    return { ok: true, message: "Slider test simulated in preview mode." };
  }
  if (method === "slider.assignEdge") {
    return { edge: "Left", sliderId: "auto", edgeAssignments: {} };
  }
  if (method === "map.setEdgeAudioTarget") {
    return handlePreviewCall("map.getSnapshot", {});
  }
  if (method === "template.captureFreeze" || method === "template.importPng") {
    const req = (payload || {}) as Record<string, unknown>;
    const id = `tpl_preview_${++previewSeq}`;
    const created: ImageTemplateDto = {
      id,
      name: String(req.name || `Captured Button ${previewSeq}`),
      width: 84,
      height: 30,
      censored: method === "template.captureFreeze",
      appHint: "Preview",
      searchScopeMode: "ActiveWindow",
      quadrant: "TopLeft",
      disambiguationMode: "NearestToAnchor",
      enableColorGate: true,
      themeInvariant: false,
      enableClearTypeFilter: false,
      enableMultiScale: false,
      minScore: 0.86,
      previewDataUrl: null
    };
    previewTemplates = [created, ...previewTemplates];
    return { cancelled: false, template: created, items: previewTemplates };
  }
  if (method === "template.updatePolicy") {
    const req = (payload || {}) as Record<string, unknown>;
    const id = String(req.id || "");
    previewTemplates = previewTemplates.map((t) =>
      t.id === id
        ? {
            ...t,
            name: typeof req.name === "string" && req.name.trim() ? req.name.trim() : t.name,
            searchScopeMode: typeof req.searchScopeMode === "string" ? req.searchScopeMode : t.searchScopeMode,
            quadrant: typeof req.quadrant === "string" ? req.quadrant : t.quadrant,
            disambiguationMode: typeof req.disambiguationMode === "string" ? req.disambiguationMode : t.disambiguationMode,
            enableColorGate: typeof req.enableColorGate === "boolean" ? req.enableColorGate : t.enableColorGate,
            themeInvariant: typeof req.themeInvariant === "boolean" ? req.themeInvariant : t.themeInvariant,
            enableClearTypeFilter: typeof req.enableClearTypeFilter === "boolean" ? req.enableClearTypeFilter : t.enableClearTypeFilter,
            enableMultiScale: typeof req.enableMultiScale === "boolean" ? req.enableMultiScale : t.enableMultiScale,
            minScore: typeof req.minScore === "number" ? Math.max(0.5, Math.min(0.99, req.minScore)) : t.minScore
          }
        : t
    );
    return { template: previewTemplates.find((t) => t.id === id) ?? null, items: previewTemplates };
  }
  if (method === "template.delete") {
    const req = (payload || {}) as Record<string, unknown>;
    const id = String(req.id || "");
    previewTemplates = previewTemplates.filter((t) => t.id !== id);
    return { deleted: true, items: previewTemplates };
  }
  if (method === "template.testFind") {
    return {
      found: true,
      reason: "Preview mode: synthetic match found.",
      stage: "NearestEdgeAnchor",
      elapsedMs: 1.4,
      bestScore: 0.982,
      secondBestScore: 0.41,
      secondBestMargin: 0.572,
      clickX: 640,
      clickY: 420,
      bounds: { x: 596, y: 404, width: 88, height: 32 },
      candidateCount: 1
    };
  }
  if (method === "blueprint.list") {
    return {
      packs: [
        {
          id: "pack.background_music",
          title: "Background Music Control",
          subtitle: "Play, skip, duck, and view track info without switching windows.",
          category: "Music",
          priority: 1,
          blueprintIds: ["music.play_pause", "music.next_track", "music.duck_toggle", "music.now_playing", "music.like_spotify"],
          installedCount: 2,
          totalCoreCount: 4,
          totalCount: 5
        },
        {
          id: "pack.meeting_comms",
          title: "Meeting & Comms Control",
          subtitle: "Mute mic, pause music, and manage audio in one motion.",
          category: "Meetings",
          priority: 2,
          blueprintIds: ["meeting.mic_mute", "meeting.prep"],
          installedCount: 0,
          totalCoreCount: 2,
          totalCount: 2
        }
      ],
      blueprints: [
        {
          id: "music.play_pause",
          packId: "pack.background_music",
          title: "Play / Pause",
          summary: "Toggles playback without switching windows.",
          icon: "play-pause",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "Music", "GSMTC"],
          parameters: [
            {
              key: "app",
              label: "Media App",
              type: "MediaTarget",
              defaultValue: "auto_active",
              options: [
                { value: "auto_active", label: "Auto (Active Media)" },
                { value: "spotify", label: "Spotify only" },
                { value: "ytmusic_pwa", label: "YouTube Music only" }
              ]
            },
            { key: "showHud", label: "Show HUD overlay", type: "Boolean", defaultValue: "true" }
          ],
          compiledMacroId: "bp-music-play_pause",
          installed: true,
          boundBindingId: "b-prev-1",
          boundTriggerLabel: "Bottom-right corner • tap",
          boundTrigger: { kind: "CornerTap", region: 4, count: 0, displayLabel: "Bottom-right corner • tap" },
          recommendedTrigger: { kind: "CornerTap", region: 4, count: 0, displayLabel: "Bottom-Right Corner Tap" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "music.next_track",
          packId: "pack.background_music",
          title: "Next Track",
          summary: "Skips to the next track seamlessly.",
          icon: "skip-forward",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "Music", "GSMTC"],
          parameters: [],
          compiledMacroId: "bp-music-next_track",
          installed: true,
          boundBindingId: "b-prev-2",
          boundTriggerLabel: "3 fingers • swipe right",
          boundTrigger: { kind: "MultiSwipe", fingers: 3, direction: "Right", displayLabel: "3 fingers • swipe right" },
          recommendedTrigger: { kind: "MultiSwipe", fingers: 3, direction: "Right", displayLabel: "3-Finger Swipe Right" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "music.duck_toggle",
          packId: "pack.background_music",
          title: "Quick Audio Ducking",
          summary: "Lowers only music volume and restores it on the next trigger.",
          icon: "volume-duck",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "CoreAudio", "Toggle"],
          parameters: [
            { key: "level", label: "Duck Level", type: "NumberRange", defaultValue: "15", min: 0, max: 50, step: 5, unit: "%" }
          ],
          compiledMacroId: "bp-music-duck_toggle",
          installed: false,
          recommendedTrigger: { kind: "RegionTap", region: 1, count: 2, displayLabel: "Top-Left Double Tap" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "music.now_playing",
          packId: "pack.background_music",
          title: "Now Playing (HUD)",
          summary: "Shows the current track and artist briefly.",
          icon: "music-info",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "HUD", "GSMTC"],
          parameters: [],
          compiledMacroId: "bp-music-now_playing",
          installed: false,
          recommendedTrigger: { kind: "CornerTap", region: 3, count: 0, displayLabel: "Bottom-Left Corner Tap" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "music.like_spotify",
          packId: "pack.background_music",
          title: "Like Track in Spotify",
          summary: "Briefly focuses Spotify to press Alt+Shift+B and returns focus.",
          icon: "heart",
          scope: "BriefFocusReturn",
          stealsFocus: true,
          optionalInPack: true,
          tags: ["Brief Focus (~0.3s)", "Spotify", "Optional"],
          parameters: [],
          compiledMacroId: "bp-music-like_spotify",
          installed: false,
          recommendedTrigger: { kind: "RegionHold", region: 6, count: 0, displayLabel: "Zone 6 Hold" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "meeting.mic_mute",
          packId: "pack.meeting_comms",
          title: "Global Mic Mute + HUD",
          summary: "Toggles the default mic with an on-screen indicator.",
          icon: "mic-off",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "Microphone", "HUD"],
          parameters: [],
          compiledMacroId: "bp-meeting-mic_mute",
          installed: false,
          recommendedTrigger: { kind: "RegionTap", region: 2, count: 1, displayLabel: "Top-Center Tap" },
          recommendedConflict: false,
          alternativeTrigger: null
        },
        {
          id: "meeting.prep",
          packId: "pack.meeting_comms",
          title: "Quick Meeting Mode",
          summary: "Saves audio state, stops music, and mutes the mic.",
          icon: "video",
          scope: "SystemBackground",
          stealsFocus: false,
          optionalInPack: false,
          tags: ["No Focus Steal", "Multi-Step", "Meetings"],
          parameters: [],
          compiledMacroId: "bp-meeting-prep",
          installed: false,
          recommendedTrigger: { kind: "MultiTap", fingers: 4, count: 1, displayLabel: "4-Finger Tap" },
          recommendedConflict: false,
          alternativeTrigger: null
        }
      ]
    };
  }
  return {};
}
