# Troubleshooting

Quick answers for the most common setup and runtime issues on Windows 10/11.

## Touchpad is not detected

- **Confirm Precision Touchpad support:** Open Windows **Settings → Bluetooth & devices → Touchpad**. Look for `"Your PC has a precision touchpad"` at the top of that page. CustomTouchpad requires a **Windows Precision Touchpad** that exposes absolute multi-touch HID descriptors. Legacy PS/2 drivers or mouse-emulation-only pads do not provide the touch data needed for zones, rails, and shape gestures.
- **Touch the pad once after startup:** On launch, RawInput waits for the first physical contact to lock onto the active touchpad device.
- **First touch after long idle is ignored:** Windows power management may put the HID touchpad controller to sleep. Open **Device Manager → Human Interface Devices**, inspect your HID-compliant touch pad / I2C HID device, and check **Power Management** if available. Also confirm the app is not set to **Paused**.
- **External USB/wireless touchpad:** Reconnect the receiver or verify Bluetooth is awake, then press **Refresh** on **Touchpad Map** or restart `CustomTouchpad.exe`.

## I want to move the cursor normally while Command mode is on

- **Use Hybrid Frame:** Open **Touchpad Map** and switch to **Hybrid Frame**. The center area and bottom thumb/click strip behave as your normal Windows cursor and 2-finger scroll surface while commands stay on the outer edges and top L-corners.
- **Check Full Surface dead zones:** If you prefer **Full Surface**, you can disable specific zones (`1`–`6`) in the binding inspector (**Disable this zone**) to avoid accidental touches.
- **Pause on demand:** Hold **Bottom-Center** (default starter binding in Full Surface mode) or press **`Ctrl+Alt+Esc`** to drop out of Command mode instantly.
- **External mouse:** Moving an external mouse automatically overrides touchpad cursor locks.

## A macro works in the editor test or foreground, but fails in the background

- **Focus-free actions** (media keys, system/app volume, mic mute, **Multi-Clipboard (1–6)** slot storage, on-screen alerts, **Soundboard** playback) run without switching windows.
- **Focus-required actions** (typing text, keyboard shortcuts, replacing/reading selections, visual clicks, context menus) require the target window to be in the foreground. Turn on **Bring to front** in the macro's **Settings** panel if you want it to activate the target window automatically before acting.
- **Timing race:** If the window comes forward but the shortcut/text lands too early, add a **200–500 ms** **Wait** step after bringing the window forward or opening a dialog.

## Browser address bars, tabs & Electron apps (Discord, VS Code, Chromium)

- **Icon-only buttons with no name:** Chromium/Electron apps frequently hide accessible names on sidebar/toolbar buttons. Re-record with **`Ctrl + Click`** so CustomTouchpad engages container-scoped visual matching automatically, or use **Image Targets** (freeze-screen capture).
- **Zoom or DPI changes:** Visual matching expects the target window to keep roughly the same zoom level and monitor DPI scaling as when recorded. If you change zoom (e.g., `Ctrl++` / `Ctrl+-`) or move a window across differently scaled monitors, recapture the target.
- **Address bar / tab switching:** Browser chrome redraws slightly slower than native Win32 controls—give tab/menu transitions a brief pause before sending the next keystroke.

## Macros do nothing inside Administrator windows

This is a Windows security boundary (**UIPI — User Interface Privilege Isolation**). When CustomTouchpad runs as a normal user (recommended), Windows blocks keyboard/mouse injection into elevated windows such as Task Manager, Registry Editor, or Administrator terminals—and while an elevated window is in the foreground and focused, UIPI also temporarily pauses touchpad input reading via `WM_INPUT` and `WH_MOUSE_LL`.

- Normal desktop apps, browsers, editors, and media apps work without elevation, and touchpad input resumes automatically as soon as focus returns to a normal window.
- Only elevate CustomTouchpad if you specifically understand the risk and trust every macro you run.

## Screen OCR misses text or a language is unavailable

`screen.readText` uses Windows' built-in OCR engine and only recognizes languages whose OCR pack is installed on your machine.

- Check installed packs in PowerShell with `Get-WindowsCapability -Online | Where-Object Name -like 'Language.OCR*'`.
- Install a missing language using the bundled `install_ocr_languages.ps1` script (as Administrator), through Windows **Settings → Time & language → Language & region**, or via `Install-Language <tag>` (for example `en-US`, `tr-TR`, `de-DE`, `ru-RU`).
- If installation fails with error **`0x800F081F`** (`-2146498529`), confirm **Windows Update** is enabled, not paused, and not blocked by policy—Windows downloads OCR packs through Windows Update.

## Windows SmartScreen or Antivirus warning

`CustomTouchpad.exe` is currently **unsigned**, and it uses standard Windows input and accessibility APIs (`RawInput`, low-level mouse/keyboard hooks, `UIAutomation`) that security scanners sometimes treat cautiously.

- **Windows SmartScreen:** Click **More info → Run anyway** only if you downloaded from the official repository or built it yourself.
- **Windows 11 Smart App Control:** On newer Windows 11 installations where **Smart App Control** is enabled, unsigned `.exe` files are blocked without a **Run anyway** button. You can verify release checksums via `SHA256SUMS.txt` or build the app yourself from source.
- **Build it yourself:** You can verify every line of code and generate your own portable `.zip` using `powershell -ExecutionPolicy Bypass -File tools\publish_portable.ps1`.
- **Security & API transparency:** See [SECURITY.md](../SECURITY.md) for full details on Windows APIs used, privacy boundaries, and vulnerability reporting.

## Why does Windows show the microphone icon for CustomTouchpad?

**Enable virtual mic broadcast** alone routes only sound effects to VB-Cable without opening your microphone. Windows only shows the microphone icon when **Pass my microphone through to VB-Cable** is also turned on (**Tools → Soundboard**, **off by default**).

- **Why it happens:** Voice apps like Discord only listen to one microphone input (`VB-Cable`). When you enable microphone passthrough, CustomTouchpad opens your default microphone locally via Windows `AudioGraph` and mixes it with Soundboard clips into VB-Cable without installing a custom kernel audio driver.
- **Privacy:** Audio is mixed strictly in memory on your PC—it is never recorded to disk or sent over the network.
- **How to turn it off:** Open **Tools → Soundboard** and toggle off **Pass my microphone through to VB-Cable**. The Windows microphone indicator disappears immediately, and both local playback and sound-effect-only VB-Cable routing continue to work normally.

## Still stuck?

1. Open **Live Log** inside the control center to inspect recent events and failure reasons.
2. Press **`Ctrl+Alt+Esc`** if a macro or cursor state ever feels stuck.
3. Verify your profile is backed up before making large changes—real user settings live in `%LOCALAPPDATA%\CustomTouchpad\` (never inside the app folder).
