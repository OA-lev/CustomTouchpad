/* Shared icon set: 16x16 viewBox, strokeWidth 1.5, currentColor */

type IconProps = {
  size?: number;
};

export function OverviewIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2.25" y="2.25" width="4.75" height="4.75" rx="1.2" />
      <rect x="9" y="2.25" width="4.75" height="4.75" rx="1.2" />
      <rect x="2.25" y="9" width="4.75" height="4.75" rx="1.2" />
      <rect x="9" y="9" width="4.75" height="4.75" rx="1.2" />
    </svg>
  );
}

export function TouchpadMapIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="1.75" y="3" width="12.5" height="10" rx="1.75" />
      <path d="M1.75 10.25h12.5" />
      <path d="M8 10.25V13" />
    </svg>
  );
}

export function GesturesIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M3 11.5C3 7.5 6.5 9.5 7 5.5c.35-2.6 3.5-2.6 4 0 .45 2.4 2 2.75 2 5.25" />
      <circle cx="3" cy="11.5" r="1.25" fill="currentColor" stroke="none" />
    </svg>
  );
}

export function MacrosIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2.25" y="2.5" width="11.5" height="3.25" rx="1" />
      <rect x="4.5" y="7.25" width="9.25" height="3" rx="1" />
      <rect x="2.25" y="11.75" width="9.25" height="2.25" rx="1" />
    </svg>
  );
}

export function BlueprintsIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2.25" y="2.25" width="11.5" height="11.5" rx="1.75" />
      <path d="M5.5 6h5" />
      <path d="M5.5 9h3.25" />
      <circle cx="10.75" cy="9.5" r="1.25" />
    </svg>
  );
}

export function SettingsLogsIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M2.5 4.5h11" />
      <circle cx="5.75" cy="4.5" r="1.5" fill="var(--bg-rail)" />
      <path d="M2.5 8h11" />
      <circle cx="10.25" cy="8" r="1.5" fill="var(--bg-rail)" />
      <path d="M2.5 11.5h11" />
      <circle cx="6.5" cy="11.5" r="1.5" fill="var(--bg-rail)" />
    </svg>
  );
}

export function RefreshIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M13 8a5 5 0 1 1-1.35-3.42" />
      <path d="M13 2.75v2.75h-2.75" />
    </svg>
  );
}

export function FolderIcon({ size = 14 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M2.25 4.25A1.25 1.25 0 0 1 3.5 3h2.8l1.35 1.5h4.85a1.25 1.25 0 0 1 1.25 1.25v6a1.25 1.25 0 0 1-1.25 1.25h-9a1.25 1.25 0 0 1-1.25-1.25v-7.5Z" />
    </svg>
  );
}

export function ChevronRightIcon({ size = 14 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M6 3.75 10.25 8 6 12.25" />
    </svg>
  );
}

export function ExternalWindowIcon({ size = 14 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M9.5 2.75h3.75V6.5" />
      <path d="M13.25 2.75 7.5 8.5" />
      <path d="M12.25 9.25v3a1 1 0 0 1-1 1h-7.5a1 1 0 0 1-1-1v-7.5a1 1 0 0 1 1-1h3" />
    </svg>
  );
}

export function ToolsIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2" y="4.75" width="12" height="8.5" rx="1.5" />
      <path d="M5.5 4.75V3.5A1.25 1.25 0 0 1 6.75 2.25h2.5A1.25 1.25 0 0 1 10.5 3.5v1.25" />
      <path d="M2 8.25h12" />
    </svg>
  );
}

export function ClipboardIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="3.25" y="3" width="9.5" height="11" rx="1.5" />
      <path d="M6 2.25h4v1.75H6z" />
      <path d="M5.5 7.25h5" />
      <path d="M5.5 10.25h3.5" />
    </svg>
  );
}

export function SoundIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M3 6.5h2.4l3.35-2.75v8.5L5.4 9.5H3z" />
      <path d="M11.15 5.6a3.25 3.25 0 0 1 0 4.8" />
      <path d="M12.9 3.9a5.65 5.65 0 0 1 0 8.2" />
    </svg>
  );
}

export function DiagnosticsIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2" y="2.5" width="12" height="11" rx="1.5" />
      <path d="M4.25 8.5h2l1.25-2.75 1.5 4.5 1.25-1.75h1.5" />
    </svg>
  );
}

export function SidebarIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <rect x="2" y="2.5" width="12" height="11" rx="1.5" />
      <path d="M5.75 2.5v11" />
    </svg>
  );
}

export function SearchIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <circle cx="7.25" cy="7.25" r="4.5" />
      <path d="M10.75 10.75 13.75 13.75" />
    </svg>
  );
}

export function FilterIcon({ size = 14 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M2.25 4h11.5" />
      <path d="M4.5 8h7" />
      <path d="M6.75 12h2.5" />
    </svg>
  );
}

export function CurvedForwardArrowIcon({ size = 14 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M3 12.75C3 8.6 5.6 6 9.75 6H13" />
      <path d="M10.25 3.25 13 6l-2.75 2.75" />
    </svg>
  );
}

export function ScreenTargetIcon({ size = 16 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="M2.5 5.25V3.5A1 1 0 0 1 3.5 2.5h1.75" />
      <path d="M10.75 2.5h1.75a1 1 0 0 1 1 1v1.75" />
      <path d="M13.5 10.75v1.75a1 1 0 0 1-1 1h-1.75" />
      <path d="M5.25 13.5H3.5a1 1 0 0 1-1-1v-1.75" />
      <circle cx="8" cy="8" r="2" />
      <path d="M8 4.75v1.25M8 10v1.25M4.75 8H6M10 8h1.25" />
    </svg>
  );
}

export function CompassIcon({ size = 15 }: IconProps) {
  return (
    <svg width={size} height={size} viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <circle cx="8" cy="8" r="5.75" />
      <circle cx="8" cy="8" r="1.4" />
      <path d="M8 2.25v1.5M13.75 8h-1.5M8 13.75v-1.5M2.25 8h1.5" />
    </svg>
  );
}
