export type StageTemplateKind =
  | "TableWindow"
  | "ClipboardPipe"
  | "ProcessWindow"
  | "BrowserSplit";

export type MiniTraceKind =
  | "loop-ocr"
  | "clean-pipe"
  | "calc-pipe"
  | "watch-bar"
  | "tab-loop"
  | "gate-table";

export interface StageCursorState {
  /** Percentage coordinate (0..100) */
  x: number;
  y: number;
  clicking?: boolean;
  hover?: boolean;
  hidden?: boolean;
}

export interface StageCrosshairState {
  x: number;
  y: number;
  w: number;
  h: number;
  label?: string;
}

export interface StageLoupeState {
  anchorLabel: string;
  offsetLabel: string;
  scannedText: string;
  scanning?: boolean;
}

export interface StageCompareBridgeState {
  left: string;
  op: string;
  right: string;
  passed: boolean;
}

export interface StageDelayBarState {
  fromLabel: string;
  toLabel: string;
}

export interface StageBannerState {
  text: string;
  sound?: boolean;
  handoff?: boolean;
  tone?: "ink" | "ok" | "warn";
}

export interface StageVarItem {
  name: string;
  value: string;
  changed?: boolean;
  delta?: string;
  linked?: boolean;
}

export interface StageSnapshot {
  cursor?: StageCursorState;
  crosshair?: StageCrosshairState;
  loupe?: StageLoupeState;
  compareBridge?: StageCompareBridgeState;
  delayBar?: StageDelayBarState;
  roundBadge?: string;
  banner?: StageBannerState;
  vars: StageVarItem[];
  scene: Record<string, unknown>;
}

export interface ExampleStepSpec {
  id: string;
  title: string;
  kindLabel: string;
  indent: 0 | 1 | 2;
  loopRole?: "start" | "mid" | "end";
  microNote?: string;
  stepIndices: number[];
  skippedInA?: boolean;
  skippedInB?: boolean;
  stateA: StageSnapshot;
  stateB: StageSnapshot;
}

export interface ExampleMacroSpec {
  id: string;
  title: string;
  goal: string;
  tags: [string, string];
  template: StageTemplateKind;
  traceKind: MiniTraceKind;
  directRun: boolean;
  dimmedIndicesA?: number[];
  dimmedIndicesB?: number[];
  stepNotes?: Record<number, string>;
  whatIf: {
    labelA: string;
    labelB: string;
  };
  steps: ExampleStepSpec[];
}
