import type { NavTabId, UiLanguage } from "../bridge/types";
import { translate } from "../i18n";

export type GuideMissionId = "map" | "gesture" | "macro" | "clipboard";
export type GuideIntroKey = "map:HibritCerceve" | "map:TamYuzey" | "gesture" | "macro" | "clipboard";

const INTRO_STORAGE_KEY = "ct-guide-intros-v1";

export function resolveGuideIntroKey(missionId: GuideMissionId, surfaceMode?: string): GuideIntroKey {
  if (missionId === "map") {
    return surfaceMode === "HibritCerceve" ? "map:HibritCerceve" : "map:TamYuzey";
  }
  return missionId;
}

function isGuideIntroKey(v: unknown): v is GuideIntroKey {
  return v === "map:HibritCerceve" || v === "map:TamYuzey" || v === "gesture" || v === "macro" || v === "clipboard";
}

export function loadSeenGuideIntros(): GuideIntroKey[] {
  try {
    const raw = localStorage.getItem(INTRO_STORAGE_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed.filter(isGuideIntroKey) : [];
  } catch {
    return [];
  }
}

export function markGuideIntroSeen(key: GuideIntroKey): GuideIntroKey[] {
  const existing = loadSeenGuideIntros();
  if (existing.includes(key)) return existing;
  const next = [...existing, key];
  try {
    localStorage.setItem(INTRO_STORAGE_KEY, JSON.stringify(next));
  } catch {
    // localStorage unavailable
  }
  return next;
}

export interface GuideStepDef {
  target: string;
  prompt: string;
  tab: NavTabId;
  boostTest?: boolean;
}

export interface GuideMissionDef {
  id: GuideMissionId;
  title: string;
  steps: GuideStepDef[];
}

export const GUIDE_MISSIONS: Record<GuideMissionId, GuideMissionDef> = {
  map: {
    id: "map",
    title: "Touchpad Map",
    steps: [
      { target: "map.top-left", prompt: "Click Top-Left corner (recommended zone to disable)", tab: "map" },
      { target: "map.disable-btn", prompt: "Toggle Disable to block accidental touches", tab: "map" },
      { target: "map.test-run", prompt: "Enable Command Mode & hold bottom-left to test", tab: "map", boostTest: true }
    ]
  },
  gesture: {
    id: "gesture",
    title: "Gesture Studio",
    steps: [
      { target: "gesture.new", prompt: "Click + New, then Train to start", tab: "gestures" },
      { target: "gesture.save", prompt: "Draw your shape 3 times on the touchpad", tab: "gestures" },
      { target: "gesture.bind", prompt: "Click Bind macro and pick an action", tab: "gestures" },
      { target: "gesture.test", prompt: "Enable Command Mode & draw your gesture", tab: "gestures", boostTest: true }
    ]
  },
  macro: {
    id: "macro",
    title: "Macros & UIA",
    steps: [
      { target: "macro.new", prompt: "Click + New Macro to open the editor", tab: "macros" },
      { target: "macro.pick", prompt: "Click Pick element, then Ctrl+Click Calculator keys (Esc when done)", tab: "macros" },
      { target: "macro.wait", prompt: "Add a recommended Wait block from Timing", tab: "macros" },
      { target: "macro.run", prompt: "Click Run test to watch it execute", tab: "macros", boostTest: true }
    ]
  },
  clipboard: {
    id: "clipboard",
    title: "Clipboard Mode",
    steps: [
      { target: "clipboard.bind", prompt: "Pick any zone & bind Clipboard Mode", tab: "map" },
      { target: "clipboard.practice", prompt: "Open Practice Windows, copy 3 texts & paste into 3 windows", tab: "tools", boostTest: true }
    ]
  }
};

export interface GuideState {
  activeMission: GuideMissionId | null;
  stepIndex: number;
  progress: Partial<Record<GuideMissionId, number>>;
  completed: GuideMissionId[];
  dismissed: GuideMissionId[];
}

const STORAGE_KEY = "ct-guide-state-v1";

function isMissionId(id: unknown): id is GuideMissionId {
  return id === "map" || id === "gesture" || id === "macro" || id === "clipboard";
}

function clampStepIndex(missionId: GuideMissionId, raw: unknown): number {
  const maxIdx = Math.max(0, GUIDE_MISSIONS[missionId].steps.length - 1);
  return typeof raw === "number" && Number.isFinite(raw)
    ? Math.max(0, Math.min(maxIdx, Math.floor(raw)))
    : 0;
}

export function loadGuideState(): GuideState {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return { activeMission: null, stepIndex: 0, progress: {}, completed: [], dismissed: [] };
    const parsed = JSON.parse(raw) as Partial<GuideState>;
    const mission = isMissionId(parsed.activeMission) ? parsed.activeMission : null;
    const completed = Array.isArray(parsed.completed) ? parsed.completed.filter(isMissionId) : [];
    const dismissed = Array.isArray(parsed.dismissed) ? parsed.dismissed.filter(isMissionId) : [];
    const progress: Partial<Record<GuideMissionId, number>> = {};
    if (parsed.progress && typeof parsed.progress === "object") {
      for (const id of ["map", "gesture", "macro", "clipboard"] as GuideMissionId[]) {
        if (typeof parsed.progress[id] === "number" && !completed.includes(id)) {
          progress[id] = clampStepIndex(id, parsed.progress[id]);
        }
      }
    }
    const stepIndex = mission ? clampStepIndex(mission, parsed.stepIndex) : 0;
    if (mission && progress[mission] === undefined && !completed.includes(mission)) {
      progress[mission] = stepIndex;
    }
    return { activeMission: mission, stepIndex, progress, completed, dismissed };
  } catch {
    return { activeMission: null, stepIndex: 0, progress: {}, completed: [], dismissed: [] };
  }
}

export function saveGuideState(state: GuideState): void {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(state));
  } catch {
    // localStorage unavailable
  }
}

export function getMissionForTab(tab: NavTabId): GuideMissionId | null {
  switch (tab) {
    case "map":
      return "map";
    case "gestures":
      return "gesture";
    case "macros":
      return "macro";
    case "tools":
      return "clipboard";
    default:
      return null;
  }
}

function buildStepResult(missionId: GuideMissionId, stepIndex: number): {
  mission: GuideMissionDef;
  step: GuideStepDef;
  index: number;
  total: number;
} | null {
  const mission = GUIDE_MISSIONS[missionId];
  const clamped = clampStepIndex(missionId, stepIndex);
  const step = mission.steps[clamped];
  if (!step) return null;
  return { mission, step, index: clamped, total: mission.steps.length };
}

export function getActiveGuideStep(state: GuideState): {
  mission: GuideMissionDef;
  step: GuideStepDef;
  index: number;
  total: number;
} | null {
  if (!state.activeMission || state.completed.includes(state.activeMission)) return null;
  return buildStepResult(state.activeMission, state.progress[state.activeMission] ?? state.stepIndex);
}

export function getEffectiveGuideForTab(state: GuideState, activeTab: NavTabId): {
  mission: GuideMissionDef;
  step: GuideStepDef;
  index: number;
  total: number;
} | null {
  if (
    activeTab === "overview" ||
    activeTab === "settings" ||
    activeTab === "diagnostics" ||
    activeTab === "targets"
  ) {
    return null;
  }
  const active = getActiveGuideStep(state);
  if (active && active.step.tab === activeTab && !state.dismissed.includes(active.mission.id)) {
    return active;
  }
  const tabMission = getMissionForTab(activeTab);
  if (!tabMission) return null;
  if (state.completed.includes(tabMission) || state.dismissed.includes(tabMission)) return null;
  return buildStepResult(tabMission, state.progress[tabMission] ?? 0);
}

export function isGuideTarget(state: GuideState, targetId: string): boolean {
  const active = getActiveGuideStep(state);
  return Boolean(active && active.step.target === targetId);
}

export function getGuideMissionTitle(missionId: GuideMissionId, lang: UiLanguage = "en"): string {
  switch (missionId) {
    case "map":
      return translate(lang, "guide.mission.map");
    case "gesture":
      return translate(lang, "guide.mission.gesture");
    case "macro":
      return translate(lang, "guide.mission.macro");
    case "clipboard":
      return translate(lang, "guide.mission.clipboard");
  }
}

export function getGuideCompletionMessage(missionId: GuideMissionId, lang: UiLanguage = "en"): string {
  switch (missionId) {
    case "map":
      return translate(lang, "guide.completed.map");
    case "gesture":
      return translate(lang, "guide.completed.gesture");
    case "macro":
      return translate(lang, "guide.completed.macro");
    case "clipboard":
      return translate(lang, "guide.completed.clipboard");
  }
}

export function resolveGuideStepPrompt(step: GuideStepDef, surfaceMode?: string, lang: UiLanguage = "en"): string {
  const isHybrid = surfaceMode === "HibritCerceve";
  switch (step.target) {
    case "map.top-left":
      return translate(lang, isHybrid ? "guide.step.map.topLeft.hybrid" : "guide.step.map.topLeft.full");
    case "map.disable-btn":
      return translate(lang, isHybrid ? "guide.step.map.disableBtn.hybrid" : "guide.step.map.disableBtn");
    case "map.test-run":
      return translate(lang, isHybrid ? "guide.step.map.testRun.hybrid" : "guide.step.map.testRun.full");
    case "gesture.new":
      return translate(lang, "guide.step.gesture.new");
    case "gesture.save":
      return translate(lang, "guide.step.gesture.save");
    case "gesture.bind":
      return translate(lang, "guide.step.gesture.bind");
    case "gesture.test":
      return translate(lang, isHybrid ? "guide.step.gesture.test.hybrid" : "guide.step.gesture.test.full");
    case "macro.new":
      return translate(lang, "guide.step.macro.new");
    case "macro.pick":
      return translate(lang, "guide.step.macro.pick");
    case "macro.wait":
      return translate(lang, "guide.step.macro.wait");
    case "macro.run":
      return translate(lang, "guide.step.macro.run");
    case "macro.return":
      return translate(lang, "guide.step.macro.return");
    case "clipboard.bind":
      return translate(lang, "guide.step.clipboard.bind");
    case "clipboard.practice":
      return translate(lang, "guide.step.clipboard.practice");
    default:
      return step.prompt;
  }
}

export function startGuideMission(state: GuideState, missionId: GuideMissionId): GuideState {
  const wasCompleted = state.completed.includes(missionId);
  const completed = wasCompleted ? state.completed.filter((id) => id !== missionId) : state.completed;
  const dismissed = state.dismissed.filter((id) => id !== missionId);
  const nextIdx = wasCompleted ? 0 : (state.progress[missionId] ?? (state.activeMission === missionId ? state.stepIndex : 0));
  const clamped = clampStepIndex(missionId, nextIdx);
  const next: GuideState = {
    activeMission: missionId,
    stepIndex: clamped,
    progress: { ...state.progress, [missionId]: clamped },
    completed,
    dismissed
  };
  saveGuideState(next);
  return next;
}

export function advanceMissionStep(
  state: GuideState,
  missionId: GuideMissionId
): { next: GuideState; completedMission: GuideMissionId | null } {
  const mission = GUIDE_MISSIONS[missionId];
  const currentIdx = clampStepIndex(
    missionId,
    state.progress[missionId] ?? (state.activeMission === missionId ? state.stepIndex : 0)
  );
  if (currentIdx + 1 < mission.steps.length) {
    const nextIdx = currentIdx + 1;
    const next: GuideState = {
      ...state,
      activeMission: missionId,
      stepIndex: nextIdx,
      progress: { ...state.progress, [missionId]: nextIdx }
    };
    saveGuideState(next);
    return { next, completedMission: null };
  }
  const nextProgress = { ...state.progress };
  delete nextProgress[missionId];
  const completed = state.completed.includes(missionId) ? state.completed : [...state.completed, missionId];
  const next: GuideState = {
    ...state,
    activeMission: state.activeMission === missionId ? null : state.activeMission,
    stepIndex: state.activeMission === missionId ? 0 : state.stepIndex,
    progress: nextProgress,
    completed
  };
  saveGuideState(next);
  return { next, completedMission: missionId };
}

export function advanceGuideStep(state: GuideState): { next: GuideState; completedMission: GuideMissionId | null } {
  if (!state.activeMission) return { next: state, completedMission: null };
  return advanceMissionStep(state, state.activeMission);
}

export function completeGuideMission(state: GuideState, missionId: GuideMissionId): GuideState {
  const nextProgress = { ...state.progress };
  delete nextProgress[missionId];
  const completed = state.completed.includes(missionId) ? state.completed : [...state.completed, missionId];
  const next: GuideState = {
    ...state,
    activeMission: state.activeMission === missionId ? null : state.activeMission,
    stepIndex: state.activeMission === missionId ? 0 : state.stepIndex,
    progress: nextProgress,
    completed
  };
  saveGuideState(next);
  return next;
}

export function dismissGuideMission(state: GuideState, missionId: GuideMissionId): GuideState {
  const dismissed = state.dismissed.includes(missionId) ? state.dismissed : [...state.dismissed, missionId];
  const next: GuideState = {
    ...state,
    activeMission: state.activeMission === missionId ? null : state.activeMission,
    stepIndex: state.activeMission === missionId ? 0 : state.stepIndex,
    dismissed
  };
  saveGuideState(next);
  return next;
}

export function exitGuideMission(state: GuideState): GuideState {
  if (!state.activeMission) return state;
  return dismissGuideMission(state, state.activeMission);
}
