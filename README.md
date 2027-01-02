<p align="left">
  <img src="assets/icons/app.svg" width="84" alt="CustomTouchpad emblem" />
</p>

# CustomTouchpad

Turn your Windows touchpad into a macro pad. Run workflows, draw custom gestures, and slide along the edges for continuous control, without losing normal mouse use.

Lightweight, portable, and completely offline: idles quietly in the system tray with near-zero resource usage and collects zero telemetry.

![CustomTouchpad Hero Demo](docs/img/hero-demo.gif)

## What It Does

1. **Custom Shape Gestures**
   Draw a quick shape on the pad to trigger an action, like saving the current Spotify track or switching apps, and jump right back to what you were doing.
2. **One-Tap Controls, Multi-Clipboard & Soundboard**
   Trigger focus-free media controls (play/pause, skip, mic mute, audio ducking), open the floating **Clipboard Mode** overlay to store and paste text, images, or files across 6 slots, or play clips with **Soundboard** mode locally and over **VB-Cable** *(microphone passthrough is separate and off by default)*.
3. **Continuous Edge Controls & Dynamic Bar**
   Slide along the touchpad edges to smoothly adjust system volume, screen brightness, or per-app audio, or use the **Dynamic Bar**, which adapts to your active app for switching browser tabs, fast-forwarding media, and timeline scrubbing.
4. **Visual Block Macros (`Macros`)**
   Build multi-step automations without writing code: pick real buttons with `Ctrl + Click`, match on-screen images, read text with built-in Screen OCR, and combine variables, `If / Else` logic, loops, window layouts, or safe file and PowerShell actions.

![CustomTouchpad Touchpad Map with Ebru surface](docs/img/app-map-full.png)

![CustomTouchpad Block Macro Editor](docs/img/app-macro-editor.png)

## How do I still use my touchpad as a mouse?

This is the first question most laptop users ask, so CustomTouchpad gives you two non-destructive surface layouts on the **Touchpad Map**. Switch between them anytime with a single toggle: bindings from the inactive layout simply pause and are never deleted.

![CustomTouchpad surface layout selector: Full Surface vs. Hybrid Frame](docs/img/app-surface-choice.png)

- **Hybrid Frame: Mouse + Edge Commands (no external mouse needed):**
  Keeps the center of the pad and the bottom thumb/click strip as your regular Windows cursor and 2-finger scroll/click surface. Commands live strictly along the perimeter with **5 customizable perimeter blocks** (**Top Left**, **Top**, **Top Right**, **Left**, **Right** supporting `1×–3×` tap and hold triggers) and functionally separate **thin outer slide rails** (volume, brightness, per-app audio, or **Dynamic Bar**) so sliding inside a block never accidentally adjusts volume or brightness. One-shot shape gestures can start directly from inside a block or via the built-in **Enter Gesture Mode** action, with adjustable frame widths.
- **Full Surface: Dedicated Macro & Gesture Pad:**
  Turns the entire touchpad into a 3×2 region grid (taps, holds, flicks), 4 edge rails, multi-finger gestures (tap/swipe/pinch/spread, Three-Finger Drag, and 1+1 TipTap), and freehand shape drawing anywhere on the pad. Best when paired with an external mouse (which always takes priority when moved), or paused and resumed on demand.

## Quick Start

1. Download `CustomTouchpad-win-x64-portable.zip` from [GitHub Releases](https://github.com/OA-lev/CustomTouchpad/releases/latest) (or build it locally with `tools\publish_portable.ps1`, no separate `.NET` install required).
2. Extract the `CustomTouchpad` folder to any writable directory.
3. Run `CustomTouchpad.exe`.

### First 60 Seconds

1. **First-launch theme & language:** Choose **Dark / Light** theme and **English / Turkish (`EN | TR`)** right in the top-right corner of the welcome screen, then follow the interactive per-tab guides.
2. **Diagnostic mode by default:** On first launch, touches are visualized without sending any keys or clicks.
3. **Touch the touchpad once:** Touch the touchpad once so CustomTouchpad detects it automatically.
4. **Switch to Command Mode** when ready. Hold **Bottom-Center** (`Pause/Resume`, Full Surface) or use the system tray to pause anytime, or press **`Ctrl+Alt+Esc`** as an instant emergency stop.

Fresh profiles come pre-populated with safe, non-focus-stealing Full Surface starter holds (media play/pause, mic mute, now playing, audio ducking) and right/left edge sliders for volume and brightness (edge sliders work in both layouts). Existing user profiles are never overwritten.

## Requirements & Known Limitations

- **OS & hardware:** **Windows 10 (build 19041+) or Windows 11 (x64)** with a **Windows Precision Touchpad**. Raw HID multi-touch descriptors are required; legacy PS/2 or mouse-only drivers do not expose absolute finger coordinates.
- **WebView2 Runtime:** Microsoft Edge WebView2 Runtime is required for the settings, map, and editor window (preinstalled on Windows 11 and up-to-date Windows 10).
- **Multilingual Screen OCR:** Built-in screen text reading uses Windows OCR language packs installed on your machine. Installing additional languages (via `install_ocr_languages.ps1` as Administrator, Windows Settings, or `Install-Language <tag>`) requires **Windows Update** to be enabled (otherwise error `0x800F081F` / `-2146498529` occurs).
- **SmartScreen & antivirus:** `CustomTouchpad.exe` is currently unsigned and uses standard Windows input and accessibility APIs (`RawInput`, low-level mouse/keyboard hooks, `UIAutomation`), so Windows SmartScreen (*More info → Run anyway*) or heuristic antivirus warnings can appear. On clean Windows 11 systems with **Smart App Control** turned on, unsigned executables may be blocked without a *Run anyway* button; each release includes `SHA256SUMS.txt` and full build-from-source instructions below.
- **Administrator windows (UIPI):** When running as a standard user (recommended), Windows User Interface Privilege Isolation blocks input injection into elevated windows such as Task Manager or Administrator terminals.
- **VB-Cable (optional):** Only needed if you want Soundboard clips routed into a virtual microphone for voice apps alongside local playback.

## Documentation

- [Quick Start & Hybrid Frame Guide](docs/quick-start.md) — First 3 minutes, Hybrid Frame vs. Full Surface, starter bindings, pause & emergency stop.
- [Macros, Blocks & Tools](docs/macros-and-blocks.md) — `Ctrl + Click`, Image Targets, Multilingual OCR, Dynamic Bar, variables, delays, clipboard separation, and Soundboard.
- [Troubleshooting](docs/troubleshooting.md) — Undetected touchpad, cursor control, background apps, OCR language packs, browsers/Electron, Admin windows, and SmartScreen.
- [AI Agent Block & JSON Reference (`BLOCK-MAP.md`)](docs/BLOCK-MAP.md) — Full backend block catalog, JSON schema, variable/scope rules, and examples for generating valid CustomTouchpad macro JSONs with an AI agent (Turkish/AI-readable JSON reference).
- [Screenshots Folder](docs/img/README.md) — Captures rendered from the app UI.

## Build from Source

Requires the `.NET 8+` SDK (tested targeting `net8.0-windows10.0.19041.0`) and `Node.js` (for `web-ui/`).

```powershell
# Build the WebView2 UI into wwwroot/
cd web-ui
npm ci
npm run build
cd ..

# Build the desktop app to bin\codex\CustomTouchpad.exe
dotnet build CustomTouchpad.csproj -c Release -o bin\codex

# Or build a self-contained portable .zip in dist\
powershell -ExecutionPolicy Bypass -File tools\publish_portable.ps1
```

## Security & Privacy

CustomTouchpad contains **no telemetry, no analytics, and no background network traffic**. It runs as a standard user (`asInvoker`), uses Windows `RawInput`, `WH_MOUSE_LL`, `UIAutomation`, and `SendInput` solely for user-configured actions, and provides built-in safety boundaries (Diagnostic Mode by default, password-field refusal, Recycle-Bin-only file deletion, and `Ctrl+Alt+Esc` emergency stop).

See [SECURITY.md](SECURITY.md) for full details and private vulnerability reporting, and [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) for release signing and build provenance.

## License

CustomTouchpad is licensed under the **GNU General Public License v3.0** ([LICENSE](LICENSE)), with a **GPLv3 Section 7 Additional Permission** for linking and distributing with Microsoft Edge WebView2 SDK/Runtime and standard Windows/.NET platform components ([GPL-EXCEPTION.md](GPL-EXCEPTION.md)).

Third-party software license notices and attributions are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
