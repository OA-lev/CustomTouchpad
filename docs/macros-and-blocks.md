# Macros, Blocks & Tools

CustomTouchpad macros are assembled visually in **Macros** (Block Macro Editor) without writing scripts from scratch.

## Targeting Controls: `Ctrl + Click`, Image Targets & Sliders

![CustomTouchpad Block Macro Editor](img/app-macro-editor.png)

### Verified UI Targeting (`Ctrl + Click`)
Use **Pick element (Ctrl+Click)** (`Ctrl + Click`) on a button, input box, or control in a target window to record it. Instead of blindly clicking screen coordinates, CustomTouchpad verifies the window and control first:

- Uses **UI Automation 3** when the app exposes reliable control metadata.
- **Rontgen Layer Picker (mouse wheel):** Scrolling the mouse wheel while hovering freezes the hit-test stack (up to 14 layers) inside a non-activating (`WS_EX_NOACTIVATE`) popup so transient menus stay open. Layers are ranked deterministically (`0–100`) by real interactivity, selector durability, and geometry (with `Fake Invoke` excluded and offscreen layers pinned to the bottom), and clicking a row picks that exact `RuntimeId`.
- For nameless toolbar or sidebar icons (common in Discord, browsers, and Electron apps), recording falls back to **container-scoped visual matching** inside that window region.
- If the target window is missing, obscured, or changed beyond recognition, the macro stops and asks instead of clicking the wrong button.

### Freeze-Screen Image Targets (`Image Targets`)
For canvas UIs or stubborn controls that UI Automation cannot see, freeze the screen to capture a button crop and optionally mask out unstable outer areas.

- **`image.click`** (**Find and click image**) — waits for a stable match (2 consecutive matching frames) and clicks it.
- **`image.wait`** (**Wait for image**) — pauses the workflow until the captured visual appears or disappears.

Keep app zoom and display DPI scaling consistent for visual steps.

### Sliders & Dynamic Bar
Edge rails (**Touchpad Map**) and slider blocks (**Set slider position**) can drive system volume, display brightness, microphone level, per-app volume, or compatible UI slider controls directly.

You can also assign **Dynamic Bar** to an edge rail so it adapts automatically to the foreground app—for example, switching browser tabs, **clutch-accelerated media seeking** (`1× → 2× → 4× → 6×` on rapid same-direction re-swipes within `800 ms`, resetting immediately to `1×` on direction reversal or pause), or navigating timelines with a **theme-matched Dark/Light live HUD**.

### Multilingual Screen OCR (`screen.readText`)
When UI Automation cannot expose text inside an image, game, or custom-drawn window, use **`screen.readText`** to read either a fixed region or a visual-anchor offset region using the Windows OCR language packs installed on your PC.

- Supports any Windows OCR language pack installed locally (for example `en-US`, `tr-TR`, `de-DE`, `fr-FR`, `es-ES`, `ru-RU`, `ar-SA`).
- Use the bundled `install_ocr_languages.ps1` helper (run as Administrator) to install packs interactively. Installing additional language packs through Windows Settings, `install_ocr_languages.ps1`, or `Install-Language <tag>` requires **Windows Update** to be enabled (otherwise Windows returns error `0x800F081F` / `-2146498529`).
- **Multi-monitor (`VirtualDesktop`) coordinates:** `VirtualDesktop` OCR and screen-region templates use **physical screen pixels** (not DPI-scaled logical units), including negative X/Y offsets for displays positioned left of or above the primary monitor.

## Variables, Conditions & Loops

- **Variables (`{{name}}`):** Store captured text, clipboard contents, user prompts, math results, or system values (such as battery level, charging state, network status, or active app). Insert them into text, template, or script blocks using `{{name}}` or by typing `[`.
- **Conditions (`If / Else`):** Branch based on text comparisons, numeric checks, file existence, image visibility, or control availability. Conditions use three-state logic (`True`, `False`, `Unknown`)—if a check cannot be determined reliably, the macro halts safely rather than guessing a branch.
- **Loops & time limits:** Repeat a group `N` times, loop over lines/files, or run for at most `N` seconds. Nested macro calls are supported up to a safe depth limit to prevent infinite loops.

## Why Delays Matter (and Editor Warnings)

Real desktop apps do not update instantaneously after receiving a click, shortcut, or focus change:

- **Short step delays (200–500 ms):** After focusing a window, opening a menu, or switching tabs, add a brief **Wait** step before typing text or sending a shortcut so the target UI finishes rendering.
- **Long fixed delay warnings (`long_fixed_delay`):** Large single sleeps (for example, waiting 30 seconds in one block) make a macro feel stuck and slow to cancel. Prefer shorter **~4 second** polling steps inside a time-bounded loop so you can cancel promptly with `Ctrl+Alt+Esc`.
- **Missing delay warnings (`missing_delay_between_steps`):** The editor flags back-to-back UI actions that commonly race without a brief pause. Built-in **Examples** already follow these spacing guidelines.

## `Windows Clipboard` vs. `Multi-Clipboard (1–6)`

CustomTouchpad separates the standard system clipboard from its persistent multi-slot clipboard so the two never get confused:

| Category | UI Location | What It Does |
| --- | --- | --- |
| **Windows Clipboard** | Block Palette | Reads, writes, cleans, transforms, or saves/restores the single Windows OS clipboard. |
| **Multi-Clipboard (1–6)** | `Tools → Multi-Clipboard (1–6)` & Block Palette | Manages **6 persistent slots** independently of the OS clipboard. Slots accept **text**, **image files**, and **file drops**. |

Use **Windows Clipboard** when you want to transform what you just copied with `Ctrl+C`. Use **Multi-Clipboard (1–6)** for reusable snippets, images, or file sets that macros should paste or load on demand.

### Built-in Clipboard Mode (`Clipboard Mode`)
Bind the built-in **Clipboard Mode** action (under **Built-in Controls**) to any trigger to toggle a **persistent, theme-matched (dark/light) overlay** that stays active across window/focus changes and always targets the current foreground window:

- **Compact, draggable & resizable (focus-safe):** Opens at a compact default size (`364×196`, or `184 px` wide for the vertical left strip) with DPI-aware taskbar clearance. Drag the body to move it or drag any edge/corner (including the bottom-right grip) to resize without stealing focus (`WS_EX_NOACTIVATE` / `MA_NOACTIVATE`). Double-click the header or change the position setting to reset to the preset layout.
- **Full Surface:** All **6 slots** arranged in a 2×3 grid.
- **Hybrid Frame:** The center `Mouse area` stays active for cursor/scroll/clicks, surrounded by **5 perimeter slots** (`1 • TL`, `2 • TC`, `3 • TR`, `4 • L`, `5 • R`). The 6-slot backing store is preserved.
- **In-slot feedback & Toast:** While open, actions show brief in-slot status badges (`Copied`, `Pasted`, `Cleared`, `Auto`) instead of overlapping toasts. When closed, a matching theme **Toast** appears at bottom-center so it never collides with the bottom-right Ebru overlay.
- **Common gesture language:**
  - `1× tap` — Paste slot into the foreground window
  - `2× tap` — Copy / overwrite slot from the foreground selection
  - `1-finger hold (~0.7s)` — Clear that slot (works on Full Surface even without a separate Hold macro)
  - `2-finger stationary hold (~1.2s, scroll-safe)` — Clear all slots (requires a second confirmation hold within 5s by default)
  - `3-finger tap`, `Esc`, or trigger again — Exit Clipboard Mode (also automatically releases `Esc` hotkey, clipboard listener, and `HoldMs` on **Paused**, **Diagnostic**, or **Emergency stop**)

#### Clipboard Mode Settings (`Tools → Multi-Clipboard (1–6)`)
All new options are off or conservative by default and remain backwards-compatible with existing `ayarlar.json` files:

- **Overlay position (`pano_overlay_konum`):** `Bottom right` (default), `Bottom left`, `Top left`, `Top right`, or `Left vertical strip (6 slots)`.
- **Auto-clear slots (`pano_temizleme_modu` / `pano_temizleme_dk`):** `Never` (default), `When exiting mode (Active only)`, or `After TTL timeout (Active only)` (`1–1440` minutes, default `30`). Both automatic clear modes preserve `Manual` slots seeded from blocks/UI.
- **Clear-all gesture (`pano_tumunu_sil_onay`):** `Require second hold (confirm)` (default) or `Clear immediately`.
- **Auto-capture (`pano_otomatik_yakala`, default `false`):** While Clipboard Mode is open, listens to `WM_CLIPBOARDUPDATE` (including `Win+Shift+S`) and stores external copies into the first empty slot (FIFO over the oldest `ActiveMode` slot when full, never overwriting `Manual` slots). Deduplicates identical content via SHA-256 fingerprint (even across Windows delayed format synthesis), yields during `2× tap` copy, and ignores own writes and privacy-flagged content.
- **Separate history log (`pano_gecmis_log`, default `false`):** Writes privacy-filtered captures to `pano-gecmisi.jsonl` inside the active settings directory (completely separate from `MacroTrace`), with **5 MB / 14-day** rotation and **Open / Clear** buttons. Non-file images log `[image: WxH, KB]` by default.
- **Save images in history (`pano_gecmis_gorsel_kaydet`, default `false`):** When history logging is enabled, saves clipboard images without a file path under `pano-gecmisi-gorsel\` (max **50 files / 100 MB** quota, oldest deleted automatically).

## Organizing Macros: Macro Groups & Built-in Controls

Use **Macros → Macro Groups** to organize macros into folders shown as grouped headers inside the **Touchpad Map** and **Gesture Studio** binding pickers:

- **Built-in Controls** *(locked)*: Contains protected system actions (**Touchpad Test**, **Pause / Resume CustomTouchpad**, **Enter Gesture Mode**, and **Clipboard Mode**).
- **Default editable groups**: **Sound Clips** (auto-assigned for `sound.play` macros), **Window & App Macros**, and **System & Script Macros**.
- **Custom groups**: Add, rename, or delete your own groups at any time. Deleting a group keeps all macros intact under **Ungrouped**.

## Soundboard (`Tools → Soundboard`)

The **Soundboard** lets you manage local audio clips and tie them directly to touchpad triggers, gestures, or macro steps:

1. **Add and edit clips:** Import audio files and click **Settings** to adjust clip name, volume, playback mode (**Restart**, **Overlap**, **Play / Stop**, **Loop playback**), or delete the clip. Renaming a clip automatically updates macro references that point to it.
2. **Play & Virtual Mic Output:**
   - Click **Play** to test a clip through your speakers/headphones (or both local + VB-Cable when broadcast is active).
   - Toggle **Enable virtual mic broadcast** in the **Virtual Mic Output** panel if you use **VB-Cable**. By itself, this routes only sound effects to VB-Cable without opening your microphone. Optionally toggle **Pass my microphone through to VB-Cable** *(off by default)* to mix your default mic locally in memory with sound effects—only then does Windows show the microphone indicator. See [Why does Windows show the microphone icon?](troubleshooting.md#why-does-windows-show-the-microphone-icon-for-customtouchpad). Open **Setup guide** in the panel header for full Discord/OBS/game setup tips.
3. **Bind flow:** Click **Bind** on any clip to prepare its macro and jump straight to **Touchpad Map** or **Gesture Studio** to attach it to any trigger or drawn shape.
4. **Macro blocks:** Use `sound.play`, `sound.stop`, and `sound.stopAll` inside multi-step macros (for example, muting background effects before starting a meeting).

![CustomTouchpad Soundboard and VB-Cable panel](img/app-soundboard.png)

## Safety Guardrails Built In

- **Target-bound keyboard input:** Shortcuts and typing only run when the verified target window is in front, the expected control is focused, no modifier keys are held down, and the field is not a password box. Dangerous system combos (`Alt+F4`, `Alt+Tab`, `Ctrl+Alt+Del`, `Win+*`) are blocked.
- **File deletion:** File blocks only move items to the **Recycle Bin**—there is no permanent delete block.
- **PowerShell block:** Runs in a separate non-elevated `powershell.exe` process with values passed safely as variables, bounded output, and timeouts.
