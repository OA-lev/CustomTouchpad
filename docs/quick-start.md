# Quick Start & Hybrid Frame Guide

This guide walks through your first 3 minutes with CustomTouchpad, explains how to keep using your touchpad as a regular mouse, and lists the default starter bindings created for new profiles.

## First 3 Minutes

![CustomTouchpad Overview with compact onboarding guide](img/app-overview.png)

1. **Launch `CustomTouchpad.exe`:** On first launch, pick your **Dark / Light** theme and **English / Turkish (`EN | TR`)** language in the top-right corner. CustomTouchpad starts safely in **Diagnostic** mode—it reads touch contacts and shows visual feedback, sending zero keyboard shortcuts, clicks, or macro actions.
2. **Touch the touchpad once:** Touch the touchpad once so CustomTouchpad detects your touchpad automatically. The interactive per-tab guide introduces each workspace before stepping you through it.
3. **Try a safe starter action:** In **Full Surface**, press and hold the **Bottom-Left** area of the pad (`Test/Diagnostic`). In **Hybrid Frame**, slide along the outer left/right edge rail (the center stays your normal mouse). You should see diagnostic feedback without moving focus or altering any app.
4. **Pick your surface layout:** Decide whether you want **Hybrid Frame** (normal mouse + edge commands) or **Full Surface** (whole pad as a macro surface). See below for details.
5. **Switch to Command Mode:** Click **Switch to Command Mode** when you are ready for macros and edge sliders to execute.

You can reopen the onboarding card anytime via the **Guide** button on **Touchpad Map**.

## Using Your Touchpad Without Losing Your Mouse

![Full Surface vs. Hybrid Frame selector in CustomTouchpad](img/app-surface-choice.png)

CustomTouchpad offers two surface layouts on **Touchpad Map**. Switching between them never deletes any binding—triggers that belong to the inactive layout simply stay paused until you switch back.

### Hybrid Frame — Mouse + Edge Commands

Use this mode on a laptop without an external mouse (or whenever you still want effortless cursor control):

- **Center cursor area (`Mouse area`):** Works as a normal Windows Precision Touchpad for moving the pointer, tapping, and multi-finger scrolling. The bottom strip stays clear for thumb rests and physical left/right clicks (25% bottom gap by default).
- **5 customizable perimeter blocks (`Top Left`, `Top`, `Top Right`, `Left`, `Right`):** Supports `1×–3×` tap and hold triggers along the L-shaped top corners and outer sides where you can find them by feel without looking down.
- **Functionally separate thin outer slide rails:** Thin dashed perimeter rails control system volume, brightness, per-app audio/mic levels, or **Dynamic Bar** (an app-aware rail for browser tabs, **clutch-accelerated `1× → 6×` media seek**, and navigation). Sliding inside a thick block never accidentally triggers volume or brightness changes.
- **One-shot shape drawing:** Bind the built-in **Enter Gesture Mode** action to any active zone to draw a single gesture and return to normal cursor control automatically.
- **Built-in controls & practice:** Bind **Clipboard Mode** (persistent theme-matched, draggable & resizable 6-slot / 5-perimeter-slot Multi-Clipboard overlay with a localized **Clipboard Practice** window), **Enter Gesture Mode**, **Pause / Resume CustomTouchpad**, or **Touchpad Test** to any trigger; in **Diagnostic** mode, touching or holding an active Hybrid zone shows immediate visual feedback without running macros.

Frame sizes and individual zone modes (**Active** / **Mouse area** / **Disabled**) can be tuned in **Layout settings** or by clicking any zone on the map.

### Full Surface — Dedicated Macro & Gesture Pad

Use this mode when you work with an external mouse or want the entire surface for macros:

- Splits the pad into a **3×2 grid** (zones `1`–`6`: top row left/center/right, bottom row left/center/right) supporting taps, multi-taps, holds, and directional flicks.
- Supports **4 edge rails** (including **Dynamic Bar**), **2/3/4-finger gestures** (tap, swipe, pinch, spread, **Three-Finger Drag**, and **1+1 TipTap**), and **freehand shape drawing** anywhere on the surface.
- Individual grid zones (`1`–`6`) can be turned off from the inspector (**Disable this zone**) if you want dead zones for palm rest or accidental taps.
- Moving an external mouse always takes priority over cursor capture automatically.

![CustomTouchpad Touchpad Map — Full Surface](img/app-map-full.png)

## Default Starter Bindings (Fresh Profiles Only)

New profiles are seeded with low-risk, non-focus-stealing defaults so the map is immediately useful. Existing saved profiles are left untouched.

| Trigger | Action | Notes |
| --- | --- | --- |
| Zone 4 (Bottom-Left) Hold | Test / Diagnostic | Safe diagnostic check |
| Zone 5 (Bottom-Center) Hold | Pause / Resume | Pause or resume Command mode |
| Zone 3 (Top-Right) Hold | Play / Pause | Media toggle |
| Zone 2 (Top-Center) Hold | Mic Mute | Toggles microphone mute |
| Zone 1 (Top-Left) Hold | Now Playing | Shows current track info |
| Zone 6 (Bottom-Right) Hold | Audio Duck | Lowers background media volume |
| Right Edge Slide | Volume | Continuous system volume slider |
| Left Edge Slide | Brightness | Continuous display brightness slider |

*(In Hybrid Frame mode, Full Surface grid-zone holds pause while active top-corner and edge bindings stay active.)*

## Pausing & Emergency Stop

- **Pause / resume quickly:** Hold **Bottom-Center** (in Full Surface mode) or right-click the **system tray icon**.
- **Emergency stop (global):** Press **`Ctrl+Alt+Esc`** at any time. This immediately cancels running macros, releases cursor locks/guards, and pauses command output safely.
- **Silent startup:** In **Settings → Startup & Maintenance**, you can turn on **Start minimized to tray** and choose your **Startup mode** (**Diagnostic mode**, **Command mode on first touch**, **Paused**, or **Remember last mode**).
