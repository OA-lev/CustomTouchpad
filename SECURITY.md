# Security & Privacy Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `1.0.x` | Yes |
| `< 1.0` | No |

## Reporting a Vulnerability

If you discover a security issue in CustomTouchpad, please **do not** open a public issue with exploit details.

Instead, report it privately using **GitHub Private Vulnerability Reporting** on the repository:
`https://github.com/OA-lev/CustomTouchpad/security/advisories/new`

Please include:
- A clear description of the issue and its potential impact.
- Steps to reproduce (or a minimal proof-of-concept).
- Your Windows version, CustomTouchpad version, and relevant settings (without personal data).

## Why CustomTouchpad Uses Windows Input & Accessibility APIs

Because CustomTouchpad turns a Precision Touchpad into a macro deck and context-aware controller, it relies on standard Windows desktop APIs:

- **RawInput (`WM_INPUT`)** — Reads multi-touch Precision Touchpad HID descriptors and finger positions without replacing your touchpad driver.
- **Low-level mouse hook (`WH_MOUSE_LL`)** — Keeps single-finger macro/pad touches from accidentally moving the cursor or clicking, while letting external mice and multi-finger gestures pass through normally.
- **Scoped low-level keyboard hook (`WH_KEYBOARD_LL`)** — Activated only during explicit `Ctrl+Click` / `AltGr` window/element picking and Radial Menu operation. It never records, logs, or transmits keystrokes.
- **Registry entries (user-controlled only)** — When *Start with Windows* is enabled, CustomTouchpad writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\CustomTouchpad`. In Command Mode with Windows gesture override enabled, it writes temporary keys under `HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad` and restores them on pause/exit. Only if you explicitly run a `theme.setMode` macro does it write `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`.
- **UI Automation 3 (`UIA3` / `FlaUI`)** — Identifies and verifies real controls in target windows when running user-created macros, instead of blindly clicking fixed screen coordinates.
- **`SendInput`** — Sends user-configured actions (media keys, shortcuts, text, or verified clicks) only when triggered by the user in Command Mode.

## Privacy Guarantee

- **No telemetry or analytics.** CustomTouchpad does not collect usage statistics, crash dumps, or personal data.
- **No unsolicited network access.** The application does not contact any external server in the background. Network requests happen **only** when the user explicitly runs a macro/action that opens a URL or queries the web (for example, a web search action).
- **Local storage only.** Settings, gestures, macro profiles, runtime logs (`gunluk\`), local failure bundles (`failure-bundles\`, capped at 25 folders), and opt-in clipboard history logs (off by default) stay strictly on your machine (under `%LOCALAPPDATA%\CustomTouchpad\` or your chosen `--settings` path). They are never transmitted.
- **No keylogging.** CustomTouchpad does not record or transmit keystrokes typed into other applications.

## Built-In Safety Boundaries

- **Standard-user execution (`asInvoker`):** CustomTouchpad runs without administrator elevation by default. Windows **UIPI** isolates elevated windows (such as Task Manager or Administrator terminals) from input injection.
- **Target & password protection:** Keyboard macro actions verify the target window/control before sending and refuse to type into password fields or send restricted system combinations (`Ctrl+Alt+Del`, `Alt+F4`, `Alt+Tab`).
- **Recycle-Bin-only file deletion:** Built-in file delete blocks send files to the Recycle Bin on volumes that support a Recycle Bin, and operations targeting protected system, app, and Windows Startup folders are blocked.
- **Bounded PowerShell execution:** User-defined `script.powershell` blocks run strictly on explicit user trigger in a separate non-elevated `powershell.exe -NoLogo -NoProfile -NonInteractive -EncodedCommand` process. Base64 `-EncodedCommand` is used solely to prevent command-line escaping/injection bugs across arbitrary script text. Every execution runs inside a `KILL_ON_JOB_CLOSE` Job Object with a bounded timeout (1–600 s), 64 KB stdout/stderr cap, and SHA-256-only script hashing in diagnostic traces.
- **Emergency stop & safe default:** First launch starts in **Diagnostic Mode** (no commands sent). Hold **Bottom-Center** to pause/resume anytime, or press **`Ctrl+Alt+Esc`** as an instant emergency stop.

## SmartScreen & Code Signing Status

Official release binaries are built directly from this public repository. Until free open-source code signing (for example, via SignPath Foundation) is enabled, `CustomTouchpad.exe` is **unsigned**, so Windows SmartScreen (*More info → Run anyway*) or heuristic antivirus warnings may appear due to the input/automation APIs listed above. On Windows 11 installations with **Smart App Control** enabled, unsigned executables may be blocked without a *Run anyway* button.

You can verify downloaded archives against the published `SHA256SUMS.txt` on the GitHub Releases page, or build CustomTouchpad directly from source using `tools\publish_portable.ps1`. See [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) for release signing scope, team roles, and build provenance.
