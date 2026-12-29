import { HelpTip } from "../../components/HelpTip";

export interface SwitchRowProps {
  label: string;
  badge?: string;
  checked: boolean;
  disabled?: boolean;
  helpTitle: string;
  onText: string;
  offText: string;
  onToggle: (next: boolean) => void;
}

export function SettingSwitchRow({
  label,
  badge,
  checked,
  disabled,
  helpTitle,
  onText,
  offText,
  onToggle
}: SwitchRowProps) {
  return (
    <div
      role="switch"
      tabIndex={disabled ? -1 : 0}
      aria-checked={checked}
      aria-disabled={disabled}
      class={`rack-row ${disabled ? "is-disabled" : ""}`}
      onClick={() => {
        if (!disabled) onToggle(!checked);
      }}
      onKeyDown={(e) => {
        if (disabled) return;
        if (e.key === " " || e.key === "Enter") {
          e.preventDefault();
          onToggle(!checked);
        }
      }}
    >
      <div class="toggle-copy">
        <div class="toggle-label-row">
          <span class="toggle-label">{label}</span>
          <HelpTip title={helpTitle} onText={onText} offText={offText} align="right" />
          {badge ? <span class="settings-row-badge">{badge}</span> : null}
        </div>
      </div>
      <span class="switch-track" aria-hidden="true">
        <span class="switch-thumb" />
      </span>
    </div>
  );
}

export function parseSoundPercent(raw?: string): number {
  if (!raw) return 35;
  if (raw === "Kapali") return 0;
  if (raw === "Fisilti") return 35;
  if (raw === "Normal") return 70;
  const n = Number.parseInt(raw, 10);
  if (!Number.isFinite(n)) return 35;
  return Math.max(0, Math.min(100, n));
}
