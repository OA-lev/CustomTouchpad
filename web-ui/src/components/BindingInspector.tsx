import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { bridgeCall } from "../bridge/client";
import type {
  ApplicationIdentityDto,
  BindingDto,
  ContextConditionDto,
  ContextKind,
  ExplainTriggerResult,
  HybridZoneKey,
  HybridZoneMode,
  MapZoneSelection,
  PendingQuickBind,
  SliderSummaryDto,
  TouchpadMapSnapshot,
  TriggerRefDto
} from "../bridge/types";
import { paintEbruRiver } from "../utils/ebruSurface";
import { translate, useI18n } from "../i18n";
import { GroupedMacroSelect } from "./GroupedMacroSelect";
import { HelpTip } from "./HelpTip";

interface TriggerSubOption {
  key: string;
  label: string;
  trigger: TriggerRefDto;
}

const REGION_TITLES: Record<number, string> = {
  1: "Zone 1 · Top left",
  2: "Zone 2 · Top center",
  3: "Zone 3 · Top right",
  4: "Zone 4 · Bottom left",
  5: "Zone 5 · Bottom center",
  6: "Zone 6 · Bottom right"
};

const CORNER_TITLES: Record<number, string> = {
  1: "Top-left corner",
  2: "Top-right corner",
  3: "Bottom-left corner",
  4: "Bottom-right corner"
};

function triggerKey(t: TriggerRefDto): string {
  switch (t.kind) {
    case "Gesture":
      return `Gesture:${t.gestureId ?? ""}`;
    case "RegionTap":
      return `RegionTap:${t.region}:${t.count}`;
    case "RegionClick":
      return `RegionClick:${t.region}:${t.button}`;
    case "RegionHold":
      return `RegionHold:${t.region}`;
    case "RegionFlick":
      return `RegionFlick:${t.region}:${t.direction}`;
    case "CornerTap":
      return `CornerTap:${t.region}`;
    case "CornerPull":
      return `CornerPull:${t.region}`;
    case "EdgeSwipe":
      return `EdgeSwipe:${t.edge}:${t.direction}`;
    case "EdgeTap":
      return `EdgeTap:${t.edge}:${t.count}`;
    case "EdgeHold":
      return `EdgeHold:${t.edge}`;
    case "MultiTap":
      return `MultiTap:${t.fingers}:${t.count}`;
    case "MultiSwipe":
      return `MultiSwipe:${t.fingers}:${t.direction}`;
    case "MultiHold":
      return `MultiHold:${t.fingers}`;
    case "MultiPinch":
      return `MultiPinch:${t.fingers}`;
    case "MultiSpread":
      return `MultiSpread:${t.fingers}`;
    case "TipTap":
      return `TipTap:${t.direction}`;
  }
}

function buildSubOptions(selection: MapZoneSelection, snapshot: TouchpadMapSnapshot): TriggerSubOption[] {
  const list: TriggerSubOption[] = [];
  if (selection.kind === "region") {
    const r = selection.region;
    for (const c of [1, 2, 3]) {
      const t: TriggerRefDto = { kind: "RegionTap", region: r, count: c };
      list.push({ key: triggerKey(t), label: `${c}× tap`, trigger: t });
    }
    const hold: TriggerRefDto = { kind: "RegionHold", region: r };
    list.push({ key: triggerKey(hold), label: "Hold", trigger: hold });
    for (const d of [
      { dir: "Up" as const, lbl: "Flick up" },
      { dir: "Down" as const, lbl: "Flick down" },
      { dir: "Left" as const, lbl: "Flick left" },
      { dir: "Right" as const, lbl: "Flick right" }
    ]) {
      const t: TriggerRefDto = { kind: "RegionFlick", region: r, direction: d.dir };
      list.push({ key: triggerKey(t), label: d.lbl, trigger: t });
    }
    return list;
  }

  if (selection.kind === "click") {
    const canonicalRegion = selection.button === "Left" ? 4 : 6;
    const t: TriggerRefDto = { kind: "RegionClick", region: canonicalRegion, button: selection.button };
    list.push({
      key: triggerKey(t),
      label: selection.button === "Left" ? "Physical left click" : "Physical right click",
      trigger: t
    });
    return list;
  }

  if (selection.kind === "corner") {
    const tap: TriggerRefDto = { kind: "CornerTap", region: selection.corner };
    list.push({ key: triggerKey(tap), label: `${CORNER_TITLES[selection.corner]} tap`, trigger: tap });
    return list;
  }

  if (selection.kind === "edgeRail") {
    const edgeMode = edgeModeFor(snapshot, selection.edge);
    if (edgeMode === "CustomMacro") {
      if (selection.edge === "Left" || selection.edge === "Right") {
        const up: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Up" };
        const down: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Down" };
        list.push({ key: triggerKey(up), label: "Swipe up", trigger: up });
        list.push({ key: triggerKey(down), label: "Swipe down", trigger: down });
      } else {
        const left: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Left" };
        const right: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Right" };
        list.push({ key: triggerKey(left), label: "Swipe left", trigger: left });
        list.push({ key: triggerKey(right), label: "Swipe right", trigger: right });
      }
    }
    return list;
  }

  if (selection.kind === "edge") {
    const tap1: TriggerRefDto = { kind: "EdgeTap", edge: selection.edge, count: 1 };
    const tap2: TriggerRefDto = { kind: "EdgeTap", edge: selection.edge, count: 2 };
    const tap3: TriggerRefDto = { kind: "EdgeTap", edge: selection.edge, count: 3 };
    const edgeHold: TriggerRefDto = { kind: "EdgeHold", edge: selection.edge };
    list.push({ key: triggerKey(tap1), label: "1× tap", trigger: tap1 });
    list.push({ key: triggerKey(tap2), label: "2× tap", trigger: tap2 });
    list.push({ key: triggerKey(tap3), label: "3× tap", trigger: tap3 });
    list.push({ key: triggerKey(edgeHold), label: "Hold", trigger: edgeHold });
    if (snapshot.surfaceMode !== "HibritCerceve") {
      const edgeMode = edgeModeFor(snapshot, selection.edge);
      if (edgeMode !== "Volume" && edgeMode !== "Brightness" && edgeMode !== "AppSlider" && edgeMode !== "AppAudio" && edgeMode !== "MicVolume") {
        if (selection.edge === "Left" || selection.edge === "Right") {
          const up: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Up" };
          const down: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Down" };
          list.push({ key: triggerKey(up), label: "Swipe up", trigger: up });
          list.push({ key: triggerKey(down), label: "Swipe down", trigger: down });
        } else {
          const left: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Left" };
          const right: TriggerRefDto = { kind: "EdgeSwipe", edge: selection.edge, direction: "Right" };
          list.push({ key: triggerKey(left), label: "Swipe left", trigger: left });
          list.push({ key: triggerKey(right), label: "Swipe right", trigger: right });
        }
      }
    }
    return list;
  }

  if (selection.kind === "multi") {
    const f = selection.fingers;
    if (f >= 3) {
      for (const c of [1, 2]) {
        const t: TriggerRefDto = { kind: "MultiTap", fingers: f, count: c };
        list.push({ key: triggerKey(t), label: `${f}-finger · ${c}× tap`, trigger: t });
      }
      const multiHold: TriggerRefDto = { kind: "MultiHold", fingers: f };
      list.push({ key: triggerKey(multiHold), label: `${f}-finger · Hold`, trigger: multiHold });
      for (const d of [
        { dir: "Up" as const, lbl: "Swipe up" },
        { dir: "Down" as const, lbl: "Swipe down" },
        { dir: "Left" as const, lbl: "Swipe left" },
        { dir: "Right" as const, lbl: "Swipe right" }
      ]) {
        const t: TriggerRefDto = { kind: "MultiSwipe", fingers: f, direction: d.dir };
        list.push({ key: triggerKey(t), label: `${f}-finger · ${d.lbl}`, trigger: t });
      }
    }
    const multiPinch: TriggerRefDto = { kind: "MultiPinch", fingers: f };
    list.push({ key: triggerKey(multiPinch), label: `${f}-finger · Pinch`, trigger: multiPinch });
    const multiSpread: TriggerRefDto = { kind: "MultiSpread", fingers: f };
    list.push({ key: triggerKey(multiSpread), label: `${f}-finger · Spread`, trigger: multiSpread });
    if (f === 2) {
      const tipLeft: TriggerRefDto = { kind: "TipTap", fingers: 2, direction: "Left" };
      list.push({ key: triggerKey(tipLeft), label: "TipTap (1+1) · Left tap", trigger: tipLeft });
      const tipRight: TriggerRefDto = { kind: "TipTap", fingers: 2, direction: "Right" };
      list.push({ key: triggerKey(tipRight), label: "TipTap (1+1) · Right tap", trigger: tipRight });
    }
    return list;
  }

  for (const g of snapshot.gestures) {
    const t: TriggerRefDto = { kind: "Gesture", gestureId: g.id };
    list.push({
      key: triggerKey(t),
      label: g.available ? g.name : `${g.name} (deleted)`,
      trigger: t
    });
  }
  return list;
}

function zoneTitle(selection: MapZoneSelection, snapshot: TouchpadMapSnapshot | undefined, lang: "en" | "tr"): string {
  if (selection.kind === "region") {
    const r = selection.region;
    if (r >= 1 && r <= 6) return translate(lang, `inspector.zone.${r}` as Parameters<typeof translate>[1]);
    return `${translate(lang, "inspector.zone.1").split(" ")[0]} ${r}`;
  }
  if (selection.kind === "corner") {
    const c = selection.corner;
    if (c >= 1 && c <= 4) return translate(lang, `inspector.corner.${c}` as Parameters<typeof translate>[1]);
    return `Corner ${c}`;
  }
  if (selection.kind === "edgeRail")
    return selection.edge === "Left"
      ? translate(lang, "map.rail.left")
      : selection.edge === "Right"
        ? translate(lang, "map.rail.right")
        : selection.edge === "Top"
          ? translate(lang, "map.rail.top")
          : translate(lang, "map.rail.bottom");
  if (selection.kind === "edge")
    return selection.edge === "Left"
      ? translate(lang, "map.edge.left")
      : selection.edge === "Right"
        ? translate(lang, "map.edge.right")
        : selection.edge === "Top"
          ? translate(lang, "map.edge.top")
          : translate(lang, "map.edge.bottom");
  if (selection.kind === "click") return selection.button === "Left" ? translate(lang, "map.clickLeft") : translate(lang, "map.clickRight");
  if (selection.kind === "multi") return translate(lang, "map.fingers", { count: selection.fingers });
  if (selection.gestureId && snapshot) {
    const g = snapshot.gestures.find((x) => x.id === selection.gestureId);
    if (g) return translate(lang, "inspector.customGestureNamed", { name: g.name });
  }
  return translate(lang, "inspector.customGestures");
}

function shortBindingTriggerLabel(b: BindingDto, selection: MapZoneSelection, snapshot?: TouchpadMapSnapshot): string {
  if (selection.kind === "gesture") {
    const g = snapshot?.gestures.find((x) => x.id === b.trigger.gestureId);
    if (selection.gestureId && g) return g.name;
    if (g) return g.name;
  }
  const raw = (b.triggerLabel ?? "").trim();
  const sep = raw.indexOf("•");
  if (sep >= 0 && (selection.kind === "region" || selection.kind === "edge" || selection.kind === "edgeRail" || selection.kind === "corner" || selection.kind === "multi" || selection.kind === "click")) {
    const rest = raw.slice(sep + 1).trim();
    if (rest.length > 0) return rest[0].toUpperCase() + rest.slice(1);
  }
  return raw;
}

function belongsToZone(b: BindingDto, selection: MapZoneSelection, isHybrid = false): boolean {
  const t = b.trigger;
  if (selection.kind === "region") {
    return (
      (t.kind === "RegionTap" || t.kind === "RegionHold" || t.kind === "RegionFlick") &&
      t.region === selection.region
    );
  }
  if (selection.kind === "corner")
    return (t.kind === "CornerTap" || t.kind === "CornerPull") && t.region === selection.corner;
  if (selection.kind === "edgeRail") return t.kind === "EdgeSwipe" && t.edge === selection.edge;
  if (selection.kind === "edge") {
    return isHybrid
      ? (t.kind === "EdgeTap" || t.kind === "EdgeHold") && t.edge === selection.edge
      : (t.kind === "EdgeSwipe" || t.kind === "EdgeTap" || t.kind === "EdgeHold") && t.edge === selection.edge;
  }
  if (selection.kind === "click") return t.kind === "RegionClick" && t.button === selection.button;
  if (selection.kind === "multi")
    return (
      (t.kind === "TipTap" && selection.fingers === 2) ||
      ((t.kind === "MultiTap" ||
        t.kind === "MultiSwipe" ||
        t.kind === "MultiHold" ||
        t.kind === "MultiPinch" ||
        t.kind === "MultiSpread") &&
        t.fingers === selection.fingers)
    );
  if (selection.gestureId) return t.kind === "Gesture" && t.gestureId === selection.gestureId;
  return t.kind === "Gesture";
}

export interface SaveBindingRequest {
  id?: string;
  trigger: TriggerRefDto;
  macroId: string;
  condition: { kind: ContextKind; application?: ApplicationIdentityDto | null; classId?: string };
  priority: number;
  enabled: boolean;
}

function edgeModeFor(snapshot: TouchpadMapSnapshot, edge: "Left" | "Right" | "Top" | "Bottom"): string {
  if (edge === "Left") return snapshot.edgeModes.left;
  if (edge === "Right") return snapshot.edgeModes.right ?? "CustomMacro";
  if (edge === "Top") return snapshot.edgeModes.top ?? "CustomMacro";
  return snapshot.edgeModes.bottom;
}

function selectionKey(selection: MapZoneSelection): string {
  switch (selection.kind) {
    case "region":
      return `region:${selection.region}`;
    case "corner":
      return `corner:${selection.corner}`;
    case "edge":
      return `edge:${selection.edge}`;
    case "edgeRail":
      return `edgeRail:${selection.edge}`;
    case "click":
      return `click:${selection.button}`;
    case "multi":
      return `multi:${selection.fingers}`;
    case "gesture":
      return `gesture:${selection.gestureId ?? ""}`;
  }
}

function hybridZoneKeyFor(selection: MapZoneSelection): HybridZoneKey | null {
  if (selection.kind === "corner") return `K${selection.corner}` as HybridZoneKey;
  if (selection.kind === "edge") {
    if (selection.edge === "Left") return "SolKenar";
    if (selection.edge === "Right") return "SagKenar";
    if (selection.edge === "Top") return "UstOrta";
    return "AltOrta";
  }
  return null;
}

interface BindingInspectorProps {
  snapshot: TouchpadMapSnapshot;
  filteredBindings: BindingDto[];
  selection: MapZoneSelection;
  pickedIdentity: ApplicationIdentityDto | null;
  pickingActive: boolean;
  activeGuideTarget?: string | null;
  onStartPickApp: () => void;
  onCancelPickApp: () => void;
  onSaveBinding: (req: SaveBindingRequest) => Promise<void>;
  onDeleteBinding: (id: string) => Promise<void>;
  onExplainTrigger?: (trigger: TriggerRefDto) => Promise<ExplainTriggerResult>;
  onUpdateEdgeMode: (edge: "Left" | "Bottom" | "Right" | "Top", mode: string) => Promise<void>;
  onToggleRegionDisabled: (region: number, disabled: boolean) => Promise<void>;
  onUpdateThreeFingerMode: (mode: string) => Promise<void>;
  onUpdateHybridZoneMode?: (zoneKey: HybridZoneKey, mode: HybridZoneMode) => Promise<void>;
  onStartQuickMacro?: (bind: PendingQuickBind) => void;
}

export function BindingInspector({
  snapshot,
  filteredBindings,
  selection,
  pickedIdentity,
  pickingActive,
  activeGuideTarget = null,
  onStartPickApp,
  onCancelPickApp,
  onSaveBinding,
  onDeleteBinding,
  onUpdateEdgeMode,
  onToggleRegionDisabled,
  onUpdateThreeFingerMode,
  onUpdateHybridZoneMode,
  onStartQuickMacro
}: BindingInspectorProps) {
  const { lang, t, te } = useI18n();
  const subOptions = useMemo(() => buildSubOptions(selection, snapshot), [selection, snapshot]);
  const isHybridSurface = snapshot.surfaceMode === "HibritCerceve";
  const zoneBindings = useMemo(
    () => filteredBindings.filter((b) => belongsToZone(b, selection, isHybridSurface)),
    [filteredBindings, selection, isHybridSurface]
  );

  const [editingId, setEditingId] = useState<string | null>(null);
  const [formOpen, setFormOpen] = useState<boolean>(false);
  const [selectedTriggerKey, setSelectedTriggerKey] = useState<string>("");
  const [macroId, setMacroId] = useState<string>("");
  const [conditionKind, setConditionKind] = useState<ContextKind>("Global");
  const [classId, setClassId] = useState<string>("");
  const [appIdentity, setAppIdentity] = useState<ApplicationIdentityDto | null>(null);
  const [enabled, setEnabled] = useState<boolean>(true);
  const [saving, setSaving] = useState(false);
  const [localError, setLocalError] = useState<string | null>(null);

  // Reset and close the form when the selected zone changes.
  useEffect(() => {
    setEditingId(null);
    setFormOpen(false);
    const preferredKey =
      selection.kind === "gesture" && selection.gestureId
        ? `Gesture:${selection.gestureId}`
        : (subOptions[0]?.key ?? "");
    setSelectedTriggerKey(preferredKey);
    setMacroId(snapshot.macros.find((m) => m.available)?.id ?? snapshot.macros[0]?.id ?? "");
    setConditionKind("Global");
    setClassId(snapshot.classes[0]?.id ?? "");
    setAppIdentity(null);
    setEnabled(true);
    setLocalError(null);
  }, [selection]);

  // Populate the form when an app is picked via AltGr.
  useEffect(() => {
    if (pickedIdentity) {
      setAppIdentity(pickedIdentity);
      setConditionKind("ForegroundApplication");
      setFormOpen(true);
      setLocalError(null);
    }
  }, [pickedIdentity]);

  function loadIntoForm(b: BindingDto) {
    setEditingId(b.id);
    setFormOpen(true);
    setSelectedTriggerKey(triggerKey(b.trigger));
    setMacroId(b.macroId);
    setConditionKind(b.condition.kind);
    setAppIdentity(b.condition.application ?? null);
    setClassId(b.condition.classId || snapshot.classes[0]?.id || "");
    setEnabled(b.enabled);
    setLocalError(null);
  }

  function resetNewForm(openForm = false) {
    setEditingId(null);
    setFormOpen(openForm);
    const preferredKey =
      selection.kind === "gesture" && selection.gestureId
        ? `Gesture:${selection.gestureId}`
        : (subOptions[0]?.key ?? "");
    setSelectedTriggerKey(preferredKey);
    setMacroId(snapshot.macros.find((m) => m.available)?.id ?? snapshot.macros[0]?.id ?? "");
    setConditionKind("Global");
    setAppIdentity(null);
    setClassId(snapshot.classes[0]?.id ?? "");
    setEnabled(true);
    setLocalError(null);
  }

  const activeTrigger =
    subOptions.find((o) => o.key === selectedTriggerKey)?.trigger ??
    zoneBindings.find((b) => b.id === editingId)?.trigger ??
    subOptions[0]?.trigger;

  const hasConflictInZone = zoneBindings.some((b) => b.conflict);
  const bindingRiverRef = useRef<HTMLCanvasElement | null>(null);
  const bindingRiverSeedRef = useRef<number>(Math.floor(Math.random() * 1_000_000_000));

  const selectedZoneKey = selectionKey(selection);

  useEffect(() => {
    bindingRiverSeedRef.current = Math.floor(Math.random() * 1_000_000_000);
  }, [selectedZoneKey]);

  useEffect(() => {
    const canvas = bindingRiverRef.current;
    if (!canvas || zoneBindings.length === 0) return;
    const draw = () => {
      const theme = document.documentElement.dataset.theme === "light" ? "light" : "dark";
      paintEbruRiver(canvas, theme, bindingRiverSeedRef.current);
    };
    draw();
    const ro = new ResizeObserver(draw);
    ro.observe(canvas);
    const mo = new MutationObserver(draw);
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });
    return () => {
      ro.disconnect();
      mo.disconnect();
    };
  }, [zoneBindings.length, formOpen, selectedZoneKey]);

  async function handleSave() {
    if (!activeTrigger) {
      setLocalError("Select a valid trigger first.");
      return;
    }
    if (!macroId) {
      setLocalError("Select a macro to bind.");
      return;
    }
    if (conditionKind === "ForegroundApplication" && !appIdentity) {
      setLocalError("Pick the target app with AltGr for this condition.");
      return;
    }
    if (conditionKind === "ForegroundApplicationClass" && !classId) {
      setLocalError("Select an app group for this condition.");
      return;
    }
    setSaving(true);
    setLocalError(null);
    try {
      const saveCondition = {
        kind: conditionKind,
        application: conditionKind === "ForegroundApplication" ? appIdentity : null,
        classId: conditionKind === "ForegroundApplicationClass" ? classId : ""
      };
      await onSaveBinding({
        id: editingId ?? undefined,
        trigger: activeTrigger,
        macroId,
        condition: saveCondition,
        priority: 0,
        enabled
      });
      setEditingId(null);
      setFormOpen(false);
    } catch (err: unknown) {
      setLocalError(err instanceof Error ? err.message : "Could not save binding.");
    } finally {
      setSaving(false);
    }
  }

  async function handleDelete() {
    if (!editingId) return;
    setSaving(true);
    setLocalError(null);
    try {
      await onDeleteBinding(editingId);
      resetNewForm();
    } catch (err: unknown) {
      setLocalError(err instanceof Error ? err.message : "Could not delete binding.");
    } finally {
      setSaving(false);
    }
  }

  const isEdgeSlideTarget =
    selection.kind === "edgeRail" || (selection.kind === "edge" && snapshot.surfaceMode !== "HibritCerceve");
  const currentEdgeMode = isEdgeSlideTarget ? edgeModeFor(snapshot, selection.edge) : "";
  const isBuiltInEdgeMode =
    isEdgeSlideTarget &&
    (currentEdgeMode === "Volume" ||
      currentEdgeMode === "Brightness" ||
      currentEdgeMode === "AppSlider" ||
      currentEdgeMode === "AppAudio" ||
      currentEdgeMode === "MicVolume");
  const [sliderItems, setSliderItems] = useState<SliderSummaryDto[]>(snapshot.sliders ?? []);
  const [edgeSliderAssignments, setEdgeSliderAssignments] = useState<Record<string, string>>(snapshot.edgeSliders ?? {});
  const [sliderBusy, setSliderBusy] = useState(false);
  const [sliderMsg, setSliderMsg] = useState<string | null>(null);
  const [edgeAudioTargets, setEdgeAudioTargets] = useState<Record<string, string>>(snapshot.edgeAudioTargets ?? {});
  const [edgeMicTargets, setEdgeMicTargets] = useState<Record<string, string>>(snapshot.edgeMicTargets ?? {});
  const [activeAudioApps, setActiveAudioApps] = useState<string[]>(snapshot.activeAudioApps ?? []);
  const [activeMicApps, setActiveMicApps] = useState<string[]>(snapshot.activeMicApps ?? []);
  const [customAudioProc, setCustomAudioProc] = useState("");
  const [showCustomAudioInput, setShowCustomAudioInput] = useState(false);
  const [audioBusy, setAudioBusy] = useState(false);
  const [audioMsg, setAudioMsg] = useState<string | null>(null);

  useEffect(() => {
    setShowCustomAudioInput(false);
    setCustomAudioProc("");
  }, [selection.kind === "edge" ? selection.edge : "", currentEdgeMode]);

  useEffect(() => {
    setSliderItems(snapshot.sliders ?? []);
    setEdgeSliderAssignments(snapshot.edgeSliders ?? {});
    setEdgeAudioTargets(snapshot.edgeAudioTargets ?? {});
    setEdgeMicTargets(snapshot.edgeMicTargets ?? {});
    setActiveAudioApps(snapshot.activeAudioApps ?? []);
    setActiveMicApps(snapshot.activeMicApps ?? []);
  }, [snapshot.sliders, snapshot.edgeSliders, snapshot.edgeAudioTargets, snapshot.edgeMicTargets, snapshot.activeAudioApps, snapshot.activeMicApps]);

  async function handleAssignEdgeAudioTarget(edge: string, kind: "AppAudio" | "MicVolume", target: string) {
    setAudioBusy(true);
    setAudioMsg(null);
    try {
      const res = await bridgeCall<TouchpadMapSnapshot>("map.setEdgeAudioTarget", { edge, kind, target });
      if (res.edgeAudioTargets) setEdgeAudioTargets(res.edgeAudioTargets);
      if (res.edgeMicTargets) setEdgeMicTargets(res.edgeMicTargets);
      if (res.activeAudioApps) setActiveAudioApps(res.activeAudioApps);
      if (res.activeMicApps) setActiveMicApps(res.activeMicApps);
      setAudioMsg("Target saved.");
    } catch (e) {
      setAudioMsg(e instanceof Error ? e.message : "Could not save target.");
    } finally {
      setAudioBusy(false);
    }
  }

  async function handleAssignEdgeSlider(edge: string, sliderId: string) {
    setSliderBusy(true);
    setSliderMsg(null);
    try {
      const res = await bridgeCall<{ edgeAssignments?: Record<string, string> }>("slider.assignEdge", { edge, sliderId });
      if (res.edgeAssignments) setEdgeSliderAssignments(res.edgeAssignments);
      setSliderMsg("Edge slider updated.");
    } catch (e) {
      setSliderMsg(e instanceof Error ? e.message : "Could not assign slider.");
    } finally {
      setSliderBusy(false);
    }
  }

  async function handleCaptureEdgeSlider(edge: string) {
    setSliderBusy(true);
    setSliderMsg(null);
    try {
      const res = await bridgeCall<{
        cancelled?: boolean;
        slider?: SliderSummaryDto | null;
        sliders?: SliderSummaryDto[];
        edgeAssignments?: Record<string, string>;
      }>("slider.capture", { name: "", assignEdge: edge });
      if (Array.isArray(res.sliders)) setSliderItems(res.sliders);
      if (res.edgeAssignments) setEdgeSliderAssignments(res.edgeAssignments);
      if (!res.cancelled && res.slider?.name)
        setSliderMsg(`"${res.slider.name}" assigned to this edge.`);
    } catch (e) {
      setSliderMsg(e instanceof Error ? e.message : "Could not capture slider.");
    } finally {
      setSliderBusy(false);
    }
  }
  const currentThreeFingerMode = snapshot.flags.uc_parmak_modu ?? "Discrete";
  const isThreeFingerDragMode =
    selection.kind === "multi" && selection.fingers === 3 && currentThreeFingerMode === "ThreeFingerDrag";
  const activeHybridZoneKey: HybridZoneKey | null =
    snapshot.surfaceMode === "HibritCerceve" ? hybridZoneKeyFor(selection) : null;
  const activeHybridZoneMode: HybridZoneMode | null = activeHybridZoneKey
    ? (snapshot.hybrid?.zoneModes?.[activeHybridZoneKey] ?? "FareAlani")
    : null;
  const isHybridZoneInactive = activeHybridZoneMode !== null && activeHybridZoneMode !== "Aktif";
  const isClipboardMacroSelected =
    macroId === "builtin-clipboard-mode" ||
    snapshot.macros.some((m) => m.id === macroId && m.name.toLowerCase() === "clipboard mode");
  const pulseClipboardMacroSelect =
    activeGuideTarget === "clipboard.bind" && formOpen && !isClipboardMacroSelected;
  const pulseClipboardSave =
    activeGuideTarget === "clipboard.bind" && formOpen && isClipboardMacroSelected;

  return (
    <aside class="surface-panel tp-inspector" aria-label={t("map.inspectorAria")}>
      <div class="tp-inspector-head">
        <div class="tp-inline-label">
          <h2 class="section-title">{zoneTitle(selection, snapshot, lang)}</h2>
        </div>
        {!isThreeFingerDragMode && !formOpen ? (
          <button
            type="button"
            class={`btn btn--primary tp-add-binding-btn${activeGuideTarget === "clipboard.bind" ? " guide-pulse" : ""}`}
            data-guide-active={activeGuideTarget === "clipboard.bind" ? "true" : undefined}
            disabled={subOptions.length === 0}
            onClick={() => resetNewForm(true)}
          >
            {t("inspector.addBinding")}
          </button>
        ) : null}
      </div>

      {/* Two-finger TipTap hint */}
      {selection.kind === "multi" && selection.fingers === 2 && (
        <div class="alert-banner alert-banner--info" style={{ fontSize: "12px" }}>
          <span>
            {t("inspector.twoFingerHint")}
          </span>
        </div>
      )}

      {/* Three-finger tree root mode selector */}
      {selection.kind === "multi" && selection.fingers === 3 && (
        <div class="tp-edge-config">
          <div class="tp-inline-label">
            <span class="field-label">{t("inspector.threeFingerMode")}</span>
            <HelpTip
              title={t("inspector.threeFingerHelpTitle")}
              body={t("inspector.threeFingerHelpBody")}
              align="right"
            />
          </div>
          <div class="segment-group segment-group--full" role="group" aria-label={t("inspector.threeFingerMode")}>
            {[
              { id: "Discrete", label: t("inspector.threeFingerDiscrete") },
              { id: "ThreeFingerDrag", label: t("inspector.threeFingerDrag") }
            ].map((opt) => (
              <button
                key={opt.id}
                type="button"
                class="segment-btn"
                aria-pressed={currentThreeFingerMode === opt.id}
                onClick={() => void onUpdateThreeFingerMode(opt.id)}
              >
                {opt.label}
              </button>
            ))}
          </div>
        </div>
      )}

      {/* Hybrid frame 3-state zone selector (Active | Mouse area | Disabled) */}
      {snapshot.surfaceMode === "HibritCerceve" &&
        activeHybridZoneKey !== null &&
        (() => {
          const zKey: HybridZoneKey = activeHybridZoneKey;
          const zMode: HybridZoneMode = snapshot.hybrid?.zoneModes?.[zKey] ?? "FareAlani";
          const sleepCount = snapshot.hybrid?.sleepingCounts?.[zKey] ?? 0;
          return (
            <div class="tp-edge-config">
              <div class="tp-inline-label">
                <span class="field-label">{t("inspector.zoneBehavior")}</span>
                <HelpTip
                  title={t("inspector.zoneBehaviorHelpTitle")}
                  body={t("inspector.zoneBehaviorHelpBody")}
                  align="right"
                />
              </div>
              <div class="segment-group segment-group--full" role="group" aria-label={t("inspector.zoneBehavior")}>
                {(
                  [
                    { id: "Aktif", label: t("inspector.hybridActive") },
                    { id: "FareAlani", label: t("inspector.hybridMouse") },
                    { id: "DevreDisi", label: t("inspector.hybridDisabled") }
                  ] as const
                ).map((opt) => {
                  const isGuideDisable = activeGuideTarget === "map.disable-btn" && opt.id === "DevreDisi";
                  return (
                    <button
                      key={opt.id}
                      type="button"
                      class={`segment-btn${isGuideDisable ? " guide-pulse" : ""}`}
                      data-guide-active={isGuideDisable ? "true" : undefined}
                      aria-pressed={zMode === opt.id}
                      onClick={() => void onUpdateHybridZoneMode?.(zKey, opt.id)}
                    >
                      {opt.label}
                    </button>
                  );
                })}
              </div>
              {zMode !== "Aktif" && sleepCount > 0 && (
                <p class="tp-sleep-note">
                  {t("inspector.hybridSleepNote", { count: sleepCount })}
                </p>
              )}
            </div>
          );
        })()}

      {/* Edge mode selector (shown only on thin scroll rails in Hybrid mode) */}
      {isEdgeSlideTarget && (
        <div class={`tp-edge-config ${isHybridZoneInactive ? "settings-row-muted" : ""}`}>
          {isHybridZoneInactive && (
            <div class="tp-alert tp-alert--info">
              {t("inspector.hybridInactiveAlert", {
                state: activeHybridZoneMode === "DevreDisi" ? t("inspector.hybridDisabled") : t("inspector.hybridMouse")
              })}
            </div>
          )}
          <div class="tp-inline-label">
            <span class="field-label">{t("inspector.edgeBehavior")}</span>
            <HelpTip
              title={t("inspector.edgeBehaviorHelpTitle")}
              body={t("inspector.edgeBehaviorHelpBody")}
              align="right"
            />
          </div>
          <div
            class="tp-mode-choices"
            style={{ gridTemplateColumns: "repeat(auto-fit, minmax(100px, 1fr))" }}
            role="group"
            aria-label={t("inspector.edgeModeAria")}
          >
            {(selection.edge === "Top" || selection.edge === "Bottom"
              ? [
                  { id: "Volume", label: t("edgeMode.Volume") },
                  { id: "Brightness", label: t("edgeMode.Brightness") },
                  { id: "AppAudio", label: t("edgeMode.AppAudio") },
                  { id: "MicVolume", label: t("edgeMode.MicVolume") },
                  { id: "CustomMacro", label: t("edgeMode.CustomMacro") },
                  { id: "DynamicBar", label: t("edgeMode.DynamicBar") },
                  { id: "AppSlider", label: t("edgeMode.AppSlider") },
                  { id: "Disabled", label: t("edgeMode.Disabled") }
                ]
              : [
                  { id: "Volume", label: t("edgeMode.Volume") },
                  { id: "Brightness", label: t("edgeMode.Brightness") },
                  { id: "AppAudio", label: t("edgeMode.AppAudio") },
                  { id: "MicVolume", label: t("edgeMode.MicVolume") },
                  { id: "CustomMacro", label: t("edgeMode.CustomMacro") },
                  { id: "AppSlider", label: t("edgeMode.AppSlider") },
                  { id: "Disabled", label: t("edgeMode.Disabled") }
                ]
            ).map((opt) => (
              <button
                key={opt.id}
                type="button"
                class="tp-mode-choice"
                disabled={isHybridZoneInactive}
                aria-pressed={currentEdgeMode === opt.id}
                onClick={() => void onUpdateEdgeMode(selection.edge, opt.id)}
              >
                {opt.label}
              </button>
            ))}
          </div>
        </div>
      )}

      {hasConflictInZone && (
        <div class="tp-alert tp-alert--danger" role="alert">
          {t("inspector.conflictAlert")}
        </div>
      )}

      {isEdgeSlideTarget && currentEdgeMode === "Disabled" && (
        <div class="tp-alert tp-alert--info">
          {t("inspector.edgeDisabledAlert")}
        </div>
      )}

      {isEdgeSlideTarget && currentEdgeMode === "DynamicBar" && (
        <div class="tp-alert tp-alert--info">
          {t("inspector.dynamicBarAlert")}
        </div>
      )}

      {isEdgeSlideTarget && currentEdgeMode === "AppSlider" && (
        <div class={`tp-builtin-edge-card ${isHybridZoneInactive ? "settings-row-muted" : ""}`}>
          <div class="form-field" style={{ marginBottom: "8px" }}>
            <label class="form-label" for={`edge-slider-${selection.edge}`}>{t("inspector.assignedSlider")}</label>
            <select
              id={`edge-slider-${selection.edge}`}
              class="form-select"
              disabled={sliderBusy || isHybridZoneInactive}
              value={edgeSliderAssignments[selection.edge] ?? "auto"}
              onChange={(e) => void handleAssignEdgeSlider(selection.edge, (e.target as HTMLSelectElement).value)}
            >
              <option value="auto">{t("inspector.sliderAuto")}</option>
              {sliderItems.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name}{s.processName ? ` · ${s.processName}` : ""}
                </option>
              ))}
            </select>
          </div>
          <div style={{ display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" }}>
            <button
              type="button"
              class="btn btn--primary"
              disabled={sliderBusy || isHybridZoneInactive}
              onClick={() => void handleCaptureEdgeSlider(selection.edge)}
            >
              {t("inspector.captureSlider")}
            </button>
            {sliderMsg ? <span class="form-hint">{te(sliderMsg)}</span> : null}
          </div>
        </div>
      )}

      {isEdgeSlideTarget && (currentEdgeMode === "AppAudio" || currentEdgeMode === "MicVolume") && (() => {
        const isMic = currentEdgeMode === "MicVolume";
        const currentTarget = isMic
          ? (edgeMicTargets[selection.edge] ?? "system")
          : (edgeAudioTargets[selection.edge] ?? "foreground");
        const apps = isMic ? activeMicApps : activeAudioApps;
        const isSpecial = currentTarget === "system" || currentTarget === "foreground";
        const hasCustom = !isSpecial && !apps.some((a) => a.toLowerCase() === currentTarget.toLowerCase());
        return (
          <div class={`tp-builtin-edge-card ${isHybridZoneInactive ? "settings-row-muted" : ""}`}>
            <div class="form-field" style={{ marginBottom: "8px" }}>
              <label class="form-label" for={`edge-audio-${selection.edge}`}>
                {isMic ? t("inspector.micTarget") : t("inspector.audioTarget")}
              </label>
              <select
                id={`edge-audio-${selection.edge}`}
                class="form-select"
                disabled={audioBusy || isHybridZoneInactive}
                value={showCustomAudioInput ? "__custom__" : currentTarget}
                onChange={(e) => {
                  const val = (e.target as HTMLSelectElement).value;
                  if (val === "__custom__") {
                    setShowCustomAudioInput(true);
                    setCustomAudioProc("");
                    return;
                  }
                  setShowCustomAudioInput(false);
                  void handleAssignEdgeAudioTarget(selection.edge, currentEdgeMode, val);
                }}
              >
                {isMic ? (
                  <option value="system">{t("inspector.systemMic")}</option>
                ) : null}
                <option value="foreground">
                  {isMic ? t("inspector.activeAppMic") : t("inspector.activeAppAuto")}
                </option>
                {apps.map((app) => (
                  <option key={app} value={app}>{app}</option>
                ))}
                {hasCustom ? <option value={currentTarget}>{currentTarget} {t("inspector.savedSuffix")}</option> : null}
                <option value="__custom__">{t("inspector.addCustomApp")}</option>
              </select>
            </div>
            {showCustomAudioInput ? (
              <div style={{ display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" }}>
                <input
                  type="text"
                  class="form-input"
                  style={{ flex: "1 1 130px" }}
                  placeholder={isMic ? "e.g. discord" : "e.g. spotify"}
                  disabled={audioBusy || isHybridZoneInactive}
                  value={customAudioProc}
                  onInput={(e) => setCustomAudioProc((e.target as HTMLInputElement).value)}
                />
                <button
                  type="button"
                  class="btn btn--secondary"
                  disabled={audioBusy || isHybridZoneInactive || !customAudioProc.trim()}
                  onClick={() => {
                    const val = customAudioProc.trim();
                    setCustomAudioProc("");
                    setShowCustomAudioInput(false);
                    void handleAssignEdgeAudioTarget(selection.edge, currentEdgeMode, val);
                  }}
                >
                  {t("inspector.apply")}
                </button>
              </div>
            ) : null}
            {audioMsg ? <span class="form-hint" style={{ display: "block", marginTop: "4px" }}>{te(audioMsg)}</span> : null}
            {isMic ? (
              <p class="form-hint" style={{ marginTop: "6px" }}>
                {t("inspector.micHint")}
              </p>
            ) : null}
          </div>
        );
      })()}

      {isBuiltInEdgeMode && currentEdgeMode !== "AppSlider" && currentEdgeMode !== "AppAudio" && currentEdgeMode !== "MicVolume" && (
        <div class={`tp-builtin-edge-card ${isHybridZoneInactive ? "settings-row-muted" : ""}`}>
          <p>
            {currentEdgeMode === "Brightness"
              ? t("inspector.brightnessHint")
              : t("inspector.volumeHint")}
          </p>
        </div>
      )}

      {isThreeFingerDragMode ? (
        <div class="tp-builtin-edge-card">
          <strong>{t("inspector.threeFingerDragTitle")}</strong>
          <p>
            {t("inspector.threeFingerDragBody")}
          </p>
        </div>
      ) : !formOpen ? (
        <>
          {zoneBindings.length > 0 && (
            <div class="tp-binding-list-head">
              <span class="tp-binding-list-title num">{t("inspector.bindingsCount", { count: zoneBindings.length })}</span>
              <HelpTip
                title={t("inspector.whichRunsTitle")}
                body={t("inspector.whichRunsBody")}
                align="right"
              />
            </div>
          )}
          <div class="tp-binding-list ebru-river-host">
            {zoneBindings.length > 0 && (
              <canvas ref={bindingRiverRef} class="ebru-river-canvas" aria-hidden="true" />
            )}
            {zoneBindings.length === 0 ? (
              <div class="tp-empty-note">{t("inspector.noBindings")}</div>
            ) : (
              zoneBindings.map((b) => (
                <button
                  key={b.id}
                  type="button"
                  class="tp-binding-row"
                  data-selected="false"
                  data-conflict={b.conflict ? "true" : "false"}
                  onClick={() => loadIntoForm(b)}
                >
                  <div class="tp-binding-row-top">
                    <span class="tp-binding-trig">{shortBindingTriggerLabel(b, selection, snapshot)}</span>
                  </div>
                  <div class="tp-binding-macro">{b.macroName}</div>
                  <div class="tp-binding-row-meta">
                    {b.condition.kind !== "Global" ? <span>{b.conditionLabel}</span> : null}
                    {b.conflict ? (
                      <span class="tp-state-tag tp-state-tag--danger">{t("inspector.conflictTag")}</span>
                    ) : !b.enabled ? (
                      <span class="tp-state-tag">{t("common.off")}</span>
                    ) : null}
                  </div>
                </button>
              ))
            )}
          </div>
        </>
      ) : (
        /* Edit / Add binding form */
        <div class="tp-form">
          {editingId && (
            <div class="tp-form-head">
              <span class="field-section-title">{t("inspector.editBinding")}</span>
            </div>
          )}

          <label class="field-group">
            <span class="field-label">{t("inspector.trigger")}</span>
            <select
              class="field-control"
              value={selectedTriggerKey}
              onChange={(e) => setSelectedTriggerKey((e.target as HTMLSelectElement).value)}
            >
              {subOptions.length === 0 && <option value="">{t("inspector.noSavedGestures")}</option>}
              {subOptions.map((o) => (
                <option key={o.key} value={o.key}>
                  {o.label}
                </option>
              ))}
            </select>
          </label>

          <div class="field-group">
            <span class="field-label">{t("inspector.macro")}</span>
            <div
              class={pulseClipboardMacroSelect ? "guide-pulse" : undefined}
              data-guide-active={pulseClipboardMacroSelect ? "true" : undefined}
              style={pulseClipboardMacroSelect ? { borderRadius: "6px" } : undefined}
            >
              <GroupedMacroSelect
                macros={snapshot.macros}
                groups={snapshot.macroGroups ?? []}
                value={macroId}
                onChange={setMacroId}
                onQuickMacro={
                  onStartQuickMacro && activeTrigger
                    ? () => {
                        const subLabel =
                          subOptions.find((o) => o.key === selectedTriggerKey)?.label ??
                          subOptions[0]?.label ??
                          "";
                        const zTitle = zoneTitle(selection, snapshot, lang);
                        const triggerLabel = subLabel ? `${zTitle} · ${subLabel}` : zTitle;
                        const condition: ContextConditionDto =
                          conditionKind === "ForegroundApplication" && appIdentity
                            ? { kind: "ForegroundApplication", application: appIdentity, classId: "" }
                            : conditionKind === "ForegroundApplicationClass" && classId
                              ? { kind: "ForegroundApplicationClass", application: null, classId }
                              : { kind: "Global", application: null, classId: "" };
                        onStartQuickMacro({ trigger: activeTrigger, triggerLabel, condition });
                      }
                    : undefined
                }
              />
            </div>
            {pulseClipboardMacroSelect ? (
              <span class="form-hint" style={{ color: "var(--accent)", fontWeight: 600 }}>
                {t("inspector.selectClipboardMode")}
              </span>
            ) : null}
          </div>

          {localError && (
            <div class="tp-alert tp-alert--danger" role="alert">
              {te(localError)}
            </div>
          )}

          <div class="tp-form-actions">
            <button type="button" class="btn" disabled={saving} onClick={() => resetNewForm(false)}>
              {t("common.cancel")}
            </button>
            {editingId && (
              <button
                type="button"
                class="btn btn--danger"
                disabled={saving}
                onClick={() => void handleDelete()}
              >
                {t("inspector.delete")}
              </button>
            )}
            <button
              type="button"
              class={`btn btn--primary${pulseClipboardSave ? " guide-pulse" : ""}`}
              style={{ marginLeft: "auto" }}
              data-guide-active={pulseClipboardSave ? "true" : undefined}
              disabled={saving || subOptions.length === 0}
              onClick={() => void handleSave()}
            >
              {saving ? t("inspector.saving") : editingId ? t("inspector.update") : t("common.save")}
            </button>
          </div>
        </div>
      )}

      {/* Dead-zone toggle for the selected region */}
      {selection.kind === "region" && (() => {
        const regionDisabled = (snapshot.disabledRegions ?? []).includes(selection.region);
        return (
          <div class="tp-inspector-footer">
            <div class="tp-region-toggle" style={{ width: "100%" }}>
              <div class="tp-inline-label">
                <span class="field-label">{t("inspector.disableZone")}</span>
                <HelpTip
                  title={t("inspector.disableZoneHelpTitle")}
                  body={t("inspector.disableZoneHelpBody")}
                  align="right"
                />
              </div>
              <button
                type="button"
                role="switch"
                aria-checked={regionDisabled}
                aria-label={t("inspector.disableZone")}
                class={`switch-track switch-track-btn${activeGuideTarget === "map.disable-btn" ? " guide-pulse" : ""}`}
                data-guide-active={activeGuideTarget === "map.disable-btn" ? "true" : undefined}
                onClick={() => void onToggleRegionDisabled(selection.region, !regionDisabled)}
              >
                <span class="switch-thumb" aria-hidden="true" />
              </button>
            </div>
          </div>
        );
      })()}
    </aside>
  );
}
