export type CalismaModu = "Tani" | "Etkin" | "Duraklatildi";

export type ThemePreference = "Koyu" | "Acik" | "Sistem";

export type UiLanguage = "en" | "tr";

export type NavTabId =
  | "overview"
  | "map"
  | "gestures"
  | "macros"
  | "targets"
  | "tools"
  | "settings"
  | "diagnostics";

export interface StatusEventItem {
  time: string;
  text: string;
}

export type SurfaceMode = "TamYuzey" | "HibritCerceve";
export type HybridHandedness = "Sag" | "Sol";
export type HybridZoneKey = "K1" | "K2" | "K3" | "K4" | "SolKenar" | "SagKenar" | "UstOrta" | "AltOrta";
export type HybridZoneMode = "Aktif" | "FareAlani" | "DevreDisi";
export type HybridDrawTrigger = "KoseIceCek" | "KenardanDogrudan" | "Kapali";

export interface LiveTouchEvent {
  nx: number;
  ny: number;
  active: boolean;
  count: number;
  zone: string;
}

export interface HybridFrameLayoutDto {
  topHeightPct: number;
  leftWidthPct: number;
  rightWidthPct: number;
  k1WidthPct: number;
  k2WidthPct: number;
  k1HeightPct: number;
  k2HeightPct: number;
  leftBottomGapPct: number;
  rightBottomGapPct: number;
}

export interface HybridMapSummary {
  handedness: HybridHandedness;
  bottomPhysicalClick: boolean;
  primaryRailVolume: boolean;
  secondaryRailOptIn: boolean;
  drawTrigger: HybridDrawTrigger;
  zoneModes: Record<string, HybridZoneMode>;
  sleepingCounts: Record<string, number>;
  sleepingGridBindings: number;
  layout?: HybridFrameLayoutDto;
}

export type RadialTriggerOption =
  | "Kapali"
  | "XButton1"
  | "XButton2"
  | "Oem3"
  | "Alt+Oem3"
  | "CapsLock"
  | (string & {});

export interface SettingsSnapshot {
  bloke_jestleri: boolean;
  imlec_yakalama: boolean;
  tik_engelleme: boolean;
  fiziksel_tik_engelleme?: boolean;
  tepsiye_kucult: boolean;
  tepside_baslat: boolean;
  baslangic_modu: string;
  son_calisma_modu?: string | null;
  tema: string;
  dil?: UiLanguage;
  oyun_korumasi: boolean;
  gizli_one_getir?: boolean;
  hata_sonrasi_arkaya_at?: boolean;
  hata_sonrasi_arkaya_bekle_ms?: number;
  pano_onizleme: boolean;
  pano_overlay_konum?: string;
  pano_temizleme_modu?: string;
  pano_temizleme_dk?: number;
  pano_tumunu_sil_onay?: string;
  pano_otomatik_yakala?: boolean;
  pano_gecmis_log?: boolean;
  pano_gecmis_gorsel_kaydet?: boolean;
  ses_yayin: boolean;
  ses_yayin_mikrofon?: boolean;
  ses_oyunlarda: boolean;
  sol_kenar_modu: string;
  alt_kenar_modu: string;
  sag_kenar_modu?: string;
  ust_kenar_modu?: string;
  iki_parmak_yakinlastirma_engelle?: boolean;
  iki_parmak_kaydirma_engelle?: boolean;
  iki_parmak_tik_engelle?: boolean;
  kapali_bolgeler?: number[];
  ebru_ses_duzeyi?: string;
  ebru_ses_karakteri?: string;
  uc_parmak_modu?: string;
  yuzey_modu?: SurfaceMode;
  yuzey_kurulum_tamam?: boolean;
  baslangic_varsayilanlari_uygulandi?: boolean;
  giris_rehberi_kapatildi?: boolean;
  hibrit_duyuru_kapatildi?: boolean;
  hibrit_el?: HybridHandedness;
  hibrit_alt_tik?: boolean;
  hibrit_birincil_ses?: boolean;
  hibrit_ikincil_kenar?: boolean;
  hibrit_cizim_tetigi?: HybridDrawTrigger;
  hibrit_bolge_modlari?: Record<string, HybridZoneMode | null> | null;
  hibrit_cozulmus_bolgeler?: Record<string, HybridZoneMode>;
  jest_bekleme_ms?: number;
  jest_tanima_sikiligi?: number;
  hibrit_cerceve_duzeni?: HybridFrameLayoutDto | null;
  tap_bekleme_ms?: number;
  basili_tutma_ms?: number;
  kenar_surgu_hassasiyet?: number;
  pad_genislik_mm?: number;
  pad_yukseklik_mm?: number;
  halka_menu_tetik?: RadialTriggerOption;
  halka_menu_geri_ileri_koru?: boolean;
  halka_menu_slotlar?: (string | null)[] | null;
}

export type SettingsPatchPayload = Partial<{
  bloke_jestleri: boolean;
  imlec_yakalama: boolean;
  tik_engelleme: boolean;
  fiziksel_tik_engelleme: boolean;
  tepsiye_kucult: boolean;
  tepside_baslat: boolean;
  oyun_korumasi: boolean;
  gizli_one_getir: boolean;
  hata_sonrasi_arkaya_at?: boolean;
  hata_sonrasi_arkaya_bekle_ms?: number;
  pano_onizleme: boolean;
  pano_overlay_konum: string;
  pano_temizleme_modu: string;
  pano_temizleme_dk: number;
  pano_tumunu_sil_onay: string;
  pano_otomatik_yakala: boolean;
  pano_gecmis_log: boolean;
  pano_gecmis_gorsel_kaydet: boolean;
  ses_yayin: boolean;
  ses_yayin_mikrofon: boolean;
  ses_oyunlarda: boolean;
  baslangic_modu: string;
  tema: string;
  dil?: UiLanguage;
  sol_kenar_modu: string;
  alt_kenar_modu: string;
  sag_kenar_modu: string;
  ust_kenar_modu: string;
  iki_parmak_yakinlastirma_engelle: boolean;
  iki_parmak_kaydirma_engelle: boolean;
  iki_parmak_tik_engelle: boolean;
  kapali_bolgeler: number[];
  ebru_ses_duzeyi: string;
  ebru_ses_karakteri: string;
  uc_parmak_modu: string;
  yuzey_modu: SurfaceMode;
  yuzey_kurulum_tamam: boolean;
  giris_rehberi_kapatildi: boolean;
  hibrit_duyuru_kapatildi: boolean;
  hibrit_el: HybridHandedness;
  hibrit_alt_tik: boolean;
  hibrit_birincil_ses: boolean;
  hibrit_ikincil_kenar: boolean;
  hibrit_cizim_tetigi: HybridDrawTrigger;
  hibrit_bolge_modlari: Record<string, HybridZoneMode | null>;
  hibrit_cerceve_duzeni: HybridFrameLayoutDto | null;
  jest_bekleme_ms: number;
  jest_tanima_sikiligi?: number;
  tap_bekleme_ms: number;
  basili_tutma_ms: number;
  kenar_surgu_hassasiyet: number;
  pad_genislik_mm: number;
  pad_yukseklik_mm: number;
  halka_menu_tetik: RadialTriggerOption;
  halka_menu_geri_ileri_koru: boolean;
  halka_menu_slotlar: (string | null)[] | null;
  startWithWindows: boolean;
}>;

export interface AppBootstrapState {
  mode: CalismaModu;
  modeLabel: string;
  status: string;
  resolvedTheme?: "dark" | "light";
  deviceMissing: boolean;
  externalMouseDetected?: boolean;
  clickGuardActive: boolean;
  clickGuardInstalled: boolean;
  startWithWindows: boolean;
  settingsPath: string;
  traceFolder?: string | null;
  broadcastStatus: string;
  hasExistingProfile?: boolean;
  recentEvents?: StatusEventItem[];
  lastTriggeredEvent?: { trigger: string; tickMs: number } | null;
  radialMacroOptions?: { id: string; name: string }[];
  settings: SettingsSnapshot;
  counts: {
    gestures: number;
    macros: number;
    bindings: number;
    sounds: number;
  };
}

export type TriggerKind =
  | "Gesture"
  | "RegionTap"
  | "RegionClick"
  | "EdgeSwipe"
  | "MultiTap"
  | "MultiSwipe"
  | "MultiHold"
  | "MultiPinch"
  | "MultiSpread"
  | "RegionHold"
  | "CornerTap"
  | "CornerPull"
  | "RegionFlick"
  | "TipTap"
  | "EdgeTap"
  | "EdgeHold";

export type RegionButton = "Left" | "Right";
export type TouchpadEdge = "Left" | "Bottom" | "Right" | "Top";
export type SwipeDirection = "Up" | "Down" | "Left" | "Right";

export interface TriggerRefDto {
  kind: TriggerKind;
  gestureId?: string;
  region?: number;
  count?: number;
  button?: RegionButton;
  edge?: TouchpadEdge;
  direction?: SwipeDirection;
  fingers?: number;
}

export type ContextKind = "Global" | "ForegroundApplication" | "ForegroundApplicationClass";
export type ApplicationIdentityKind = "ExecutablePath" | "Aumid";

export interface ApplicationIdentityDto {
  kind: ApplicationIdentityKind;
  value: string;
}

export interface ContextConditionDto {
  kind: ContextKind;
  application?: ApplicationIdentityDto | null;
  classId?: string;
}

export interface PendingQuickBind {
  trigger?: TriggerRefDto;
  triggerLabel: string;
  condition?: ContextConditionDto;
  radialSlot?: number;
}

export interface BindingDto {
  id: string;
  trigger: TriggerRefDto;
  triggerLabel: string;
  macroId: string;
  macroName: string;
  macroKind: string;
  condition: ContextConditionDto;
  conditionLabel: string;
  priority: number;
  enabled: boolean;
  reviewRequired: boolean;
  reviewReason: string;
  conflict: boolean;
  conflictText: string;
}

export interface MacroGroupDto {
  id: string;
  name: string;
  locked: boolean;
  count: number;
}

export interface ProfileMacroDto {
  id: string;
  storeId?: string;
  name: string;
  kind: string;
  kindLabel: string;
  available: boolean;
  legacy: boolean;
  isBuiltIn?: boolean;
  groupId?: string;
}

export interface ProfileGestureDto {
  id: string;
  name: string;
  available: boolean;
}

export interface AppClassDto {
  id: string;
  name: string;
  members: ApplicationIdentityDto[];
}

export interface MacroTemplateDto {
  id: string;
  name: string;
  classId: string;
  description: string;
  suggestedSteps: string[];
}

export interface SliderSummaryDto {
  id: string;
  name: string;
  processName: string;
  orientation: string;
  preferredBackend: string;
  hasUia: boolean;
  hasVisualAnchor: boolean;
  hasWakeHint: boolean;
  uiaWriteVerified: boolean;
  uiaWriteBroken: boolean;
}

export interface TouchpadMapSnapshot {
  bindings: BindingDto[];
  macros: ProfileMacroDto[];
  macroGroups?: MacroGroupDto[];
  gestures: ProfileGestureDto[];
  classes: AppClassDto[];
  templates: MacroTemplateDto[];
  edgeModes: {
    left: string;
    bottom: string;
    right?: string;
    top?: string;
  };
  edgeSliders?: Record<string, string>;
  edgeAudioTargets?: Record<string, string>;
  edgeMicTargets?: Record<string, string>;
  activeAudioApps?: string[];
  activeMicApps?: string[];
  sliders?: SliderSummaryDto[];
  flags: {
    tik_engelleme: boolean;
    fiziksel_tik_engelleme?: boolean;
    bloke_jestleri: boolean;
    uc_parmak_modu?: string;
  };
  regionTapAdvisory: number[];
  disabledRegions?: number[];
  surfaceMode?: SurfaceMode;
  hybrid?: HybridMapSummary;
}

export interface ExplainTriggerResult {
  kind: string;
  message: string;
  foreground: string;
  selectedBindingId?: string | null;
  selectedMacroName?: string | null;
}

export interface PickerFinishedEvent {
  purpose: "bindingCondition" | "classMember" | string;
  classId?: string | null;
  cancelled: boolean;
  identity?: ApplicationIdentityDto | null;
  error?: string | null;
  snapshot?: TouchpadMapSnapshot | null;
}

export type MapZoneSelection =
  | { kind: "region"; region: number }
  | { kind: "corner"; corner: number }
  | { kind: "edge"; edge: TouchpadEdge }
  | { kind: "edgeRail"; edge: TouchpadEdge }
  | { kind: "click"; button: RegionButton }
  | { kind: "multi"; fingers: 2 | 3 | 4 }
  | { kind: "gesture"; gestureId?: string };

export interface GesturePointDto {
  x: number;
  y: number;
  id: number;
}

export interface GestureItemDto {
  name: string;
  orientationSensitive: boolean;
  bindingCount: number;
  points: GesturePointDto[];
}

export interface TrainingStateDto {
  active: boolean;
  gestureName: string;
  orientationSensitive: boolean;
  stage: string;
  acceptedCount: number;
  message: string;
  finished: boolean;
  awaitingFirstConfirm: boolean;
  awaitingConflictConfirm: boolean;
  conflictGestureName?: string | null;
  conflictScore: number;
  firstDrawingPoints: GesturePointDto[];
}

export interface GestureStudioSnapshot {
  gestures: GestureItemDto[];
  training: TrainingStateDto;
}

export interface CommandParamSchemaDto {
  name: string;
  title: string;
  kind: "text" | "int" | "app" | "choice" | "file" | "folder" | "path" | "exe" | "window" | "macro" | "device" | "layout" | "layoutName" | "script" | string;
  required: boolean;
  choices: string[];
  min: number;
  max: number;
}

export interface BlockSpecDto {
  index: number;
  category: string;
  icon: string;
  title: string;
  description: string;
  kind: string;
  command: string;
  requiresTarget: boolean;
  requiresSelectedStep: boolean;
  requiresPicker: boolean;
  params: CommandParamSchemaDto[];
}

export interface MacroExampleDto {
  id: string;
  title: string;
  description?: string;
  requiresTarget?: boolean;
}

export interface MacroQuestionDto {
  index: number;
  shortTitle: string;
  title: string;
  yes: string;
  no: string;
  help: string;
}

export interface ConditionKindDto {
  kind: string;
  title: string;
  usesValue: boolean;
  usesArg: boolean;
}

export interface MacroCatalogDto {
  categories: string[];
  blocks: BlockSpecDto[];
  examples: MacroExampleDto[];
  questions: MacroQuestionDto[];
  conditionKinds: ConditionKindDto[];
  availableMacros: { id: string; name: string }[];
  audioDevices: string[];
}

export interface MacroSummaryDto {
  id: string;
  name: string;
  technology: "Windows" | "Electron" | "System" | string;
  technologyLabel: string;
  editableInBlockEditor: boolean;
  isBuiltIn?: boolean;
  stepCount: number;
  ready: boolean;
  targetApp: string;
  targetTitle: string;
  bringToFront: boolean;
  bindingCount: number;
}

export interface MacroListSnapshot {
  macros: MacroSummaryDto[];
  isBusy: boolean;
  loadError?: string | null;
}

export interface DraftStepConditionDto {
  kind: string;
  value: string;
  arg: string;
  ignoreCase: boolean;
}

export interface DraftStepLoopDto {
  kind: string;
  count: number;
  source: string;
  value: string;
  folder: string;
  pattern: string;
}

export interface StepTrialDto {
  ok: boolean;
  usedMethod: string;
  usedMethodLabel: string;
  triedCount: number;
  candidateCount: number;
  canTryNext: boolean;
  canConfirm: boolean;
  message: string;
}

export interface DraftStepDto {
  index: number;
  kind: string;
  kindLabel: string;
  icon: string;
  title: string;
  description?: string;
  outputHint?: string;
  extraOutputs?: string[];
  parameterText: string;
  hasParameters: boolean;
  isMarker: boolean;
  palette: boolean;
  depth: number;
  groupRole: "begin" | "middle" | "end" | null;
  accentHex: string;
  output: string;
  repeat: number;
  canRepeat: boolean;
  skip: boolean;
  text: string;
  commandId?: string | null;
  commandArgs?: Record<string, string> | null;
  commandParams: CommandParamSchemaDto[];
  condition?: DraftStepConditionDto | null;
  loop?: DraftStepLoopDto | null;
  timeLimitSeconds?: number | null;
  delaySeconds?: number | null;
  delayExpr?: string | null;
  isVisual: boolean;
  relaxedVisual: boolean;
  canDelete: boolean;
  canLocate: boolean;
  supportReason: string;
  availableValues: string[];
  availableKinds: string[];
  ready: boolean;
  elementName: string;
  elementControlType: string;
  newWindowTitle?: string | null;
  method?: string;
  methodLabel?: string;
  calibration?: string;
  canApply?: boolean;
  canCycleMethod?: boolean;
  isApplying?: boolean;
  trial?: StepTrialDto | null;
}

export type MacroDragItem =
  | { kind: "palette-block"; specIndex: number; title: string }
  | { kind: "palette-example"; exampleId: string; title: string }
  | { kind: "step"; index: number };

export interface MacroWarningDto {
  id: string;
  severity: "warn" | "info";
  stepIndex?: number | null;
  title: string;
  message: string;
}

export interface MacroDraftDto {
  id: string;
  name: string;
  ready: boolean;
  dirty: boolean;
  isNew: boolean;
  isSystemOnly?: boolean;
  stale: boolean;
  stateText: string;
  selectedIndex: number;
  definedVariables?: string[];
  canRestorePrevious: boolean;
  canRevertToBaseline: boolean;
  bringToFront: boolean;
  launchIfNotRunning: boolean;
  launchArguments: string;
  launchTimeoutMs: number;
  windowScope: string;
  scope?: {
    kind: ContextKind;
    application?: ApplicationIdentityDto | null;
    classId?: string;
  };
  classes?: Array<{ id: string; name: string }>;
  bindingCount: number;
  settings: boolean[];
  flowError?: string | null;
  warnings?: MacroWarningDto[];
  target?: {
    title: string;
    app: string;
    executablePath: string;
    className: string;
  } | null;
  sections: { value: string; label: string }[];
  layoutOptions: { value: string; label: string }[];
  steps: DraftStepDto[];
  pickerActive: boolean;
  pickerMode: string;
  pendingAmbiguousPick?: { label: string; ordinal: number; mode: string } | null;
  notice?: string | null;
}

export interface ClipboardSlotDto {
  slot: number;
  filled: boolean;
  kind: string;
  textPreview: string;
  fullText?: string;
  imageDataUrl?: string | null;
  bytes: number;
  zoneStatus?: "active" | "disabled" | "mouse";
}

export interface ClipboardListSnapshot {
  slots: ClipboardSlotDto[];
}

export interface SoundBoundTriggerDto {
  bindingId: string;
  label: string;
}

export interface SoundItemDto {
  id: string;
  name: string;
  fileName: string;
  gain?: number;
  mode?: string;
  loop?: boolean;
  macroId?: string;
  hasMacro?: boolean;
  boundTriggers?: SoundBoundTriggerDto[];
}

export interface BroadcastStateDto {
  outputReady: boolean;
  microphoneRequested: boolean;
  microphoneConnected: boolean;
  warning?: string | null;
  statusText: string;
}

export interface SoundListSnapshot {
  items: SoundItemDto[];
  broadcastStatus: string;
  broadcastState?: BroadcastStateDto;
  error?: string | null;
  warning?: string | null;
}

export interface TraceRowDto {
  time: string;
  level: "info" | "warn" | "error" | string;
  area: string;
  stage: string;
  category: number;
  message: string;
  group: string;
  data: string;
}

export interface FailureBundleSummaryDto {
  folderName: string;
  folderPath: string;
  capturedLocal: string;
  macroId: string;
  macroName: string;
  trigger: string;
  status: string;
  message: string;
  primaryHint: string;
  hasScreenshot: boolean;
  hasUiaSummary: boolean;
}

export interface LogsSnapshotDto {
  rows: TraceRowDto[];
  totalCount: number;
  filteredCount: number;
  folder?: string | null;
  currentFile?: string | null;
  writeFailures: number;
  failureBundles?: FailureBundleSummaryDto[];
}

export interface ImageTemplateDto {
  id: string;
  name: string;
  width: number;
  height: number;
  censored: boolean;
  appHint: string;
  searchScopeMode: "ActiveWindow" | "VirtualDesktop" | "Quadrant" | "CustomRatioRect" | string;
  quadrant: string;
  disambiguationMode:
    | "NearestToAnchor"
    | "FailOnAmbiguous"
    | "HighestScore"
    | "TopMost"
    | "BottomMost"
    | "LeftMost"
    | "RightMost"
    | string;
  enableColorGate: boolean;
  themeInvariant: boolean;
  enableClearTypeFilter: boolean;
  enableMultiScale: boolean;
  minScore: number;
  previewDataUrl?: string | null;
}

export interface TemplateTestFindResultDto {
  found: boolean;
  reason: string;
  stage: string;
  elapsedMs: number;
  bestScore: number;
  secondBestScore: number;
  secondBestMargin: number;
  clickX?: number | null;
  clickY?: number | null;
  bounds?: { x: number; y: number; width: number; height: number } | null;
  candidateCount: number;
}

export interface BlueprintSelectOptionDto {
  value: string;
  label: string;
}

export interface BlueprintParameterDto {
  key: string;
  label: string;
  type: "MediaTarget" | "NumberRange" | "Boolean" | "Select" | string;
  defaultValue: string;
  min?: number | null;
  max?: number | null;
  step?: number | null;
  unit?: string | null;
  options?: BlueprintSelectOptionDto[] | null;
}

export interface BlueprintTriggerDto {
  kind: string;
  gestureId?: string;
  region?: number;
  count?: number;
  button?: string;
  edge?: string;
  direction?: string;
  fingers?: number;
  displayLabel: string;
}

export interface BlueprintItemDto {
  id: string;
  packId: string;
  title: string;
  summary: string;
  icon: string;
  scope: string;
  stealsFocus: boolean;
  optionalInPack: boolean;
  tags: string[];
  parameters: BlueprintParameterDto[];
  compiledMacroId: string;
  installed: boolean;
  currentParams?: Record<string, string> | null;
  hasManualEdits?: boolean;
  boundBindingId?: string | null;
  boundTriggerLabel?: string | null;
  boundTrigger?: BlueprintTriggerDto | null;
  recommendedTrigger: BlueprintTriggerDto;
  recommendedConflict: boolean;
  alternativeTrigger?: BlueprintTriggerDto | null;
}

export interface BlueprintPackDto {
  id: string;
  title: string;
  subtitle: string;
  category: string;
  priority: number;
  blueprintIds: string[];
  installedCount: number;
  totalCoreCount: number;
  totalCount: number;
}

export interface BlueprintSnapshotDto {
  packs: BlueprintPackDto[];
  blueprints: BlueprintItemDto[];
}

export interface BlueprintTestResultDto {
  ok: boolean;
  status: string;
  message: string;
}

export interface BlueprintInstallResultDto {
  blueprintId: string;
  installedMacroId: string;
  bindingId?: string | null;
  triggerLabel?: string | null;
  skipped: boolean;
  reason?: string | null;
  snapshot: BlueprintSnapshotDto;
}

export interface BlueprintPackInstallResultDto {
  packId: string;
  installedCount: number;
  skippedCount: number;
  snapshot: BlueprintSnapshotDto;
}
