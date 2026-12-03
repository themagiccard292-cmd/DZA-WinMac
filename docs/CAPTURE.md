# Desktop sampling vs screenshots / screen sharing (investigation)

**Question:** can the glass sample the real desktop behind it without a feedback loop *and* still appear in screenshots and screen shares?

**Answer: not with a supported, documented Windows API. We therefore offer three modes and disclose the trade-off.**

## What Windows documents

* `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` (Windows 10 2004+) removes a window from **all** capture paths:
  Windows Graphics Capture, Desktop Duplication, GDI/BitBlt screenshots, Snipping Tool, Teams/Zoom/OBS display capture.
  It is all-or-nothing per window and cannot distinguish our own sampler from the user's screenshot tool.
* `WDA_MONITOR` shows the window as a black rectangle in captures: not suitable.
* **Windows Graphics Capture** can capture a *specific window* (HWND) or a monitor. Per-window capture of other apps' windows would
  let us build the backdrop from the windows beneath us, but it needs one capture per window, the user-consent picker/yellow border
  behaviour varies by OS version, and it still cannot capture "the wallpaper + everything composited minus ourselves" in one frame.
* **Desktop Duplication** (what we use) captures the composed monitor. Our own window is in that image unless excluded -> feedback loop.
* `WCA_EXCLUDED_FROM_DDA` (SetWindowCompositionAttribute) would exclude from Duplication only - this is **undocumented**.
  Rejected: we do not use undocumented system patches.
* No documented API excludes a window from "our" capture but includes it in "others'".

## Design decisions

| Mode | Backdrop | Screenshots / sharing |
|---|---|---|
| **Maximum Fidelity** (opt-in, consent) | live GPU copy of the desktop (Desktop Duplication, never CPU-readable), full refraction, dispersion, reflections | our overlays are **hidden** from screenshots/sharing (WDA_EXCLUDEFROMCAPTURE) **only while sampling is active**; disclosed in the consent text |
| **Compatibility** (default) | our own wallpaper layer, no desktop pixel capture | overlays **visible** in screenshots and sharing |
| **Performance** | reduced shader (no dispersion/reflection), frame cap 45 fps | like Compatibility; lowest GPU use |

`RenderPlan` (unit-tested) decides exclusion: sampling needs Maximum Fidelity *and* consent; exclusion is set only while sampling;
software rendering (no GPU) forces the tinted fallback.

## Options considered for the future (not implemented, all documented APIs)

1. **Ring-buffer sampling:** take a frame with our overlay hidden for one vsync every N seconds (static desktops) - causes visible flicker. Rejected for now.
2. **Per-window Windows Graphics Capture** of windows behind the glass, composited without our window. Complex, heavy; revisit after the dock works.
3. **Own wallpaper + live blur of known surfaces** (what Compatibility does) - closest safe approximation; extend rather than sample.

No hooks, no injection, no protected-content bypass: DRM/protected content and the secure desktop are never captured.

Note: the default glass backdrop decodes your wallpaper image file in-process (SystemParametersInfo + WinRT BitmapDecoder). That is a file read, not a screen capture, and works in every mode.
