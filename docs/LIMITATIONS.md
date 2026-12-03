# Known technical limitations

* **Real hardware is untested.** Windows behaviour is exercised only on GitHub-hosted Windows VMs (software renderer, one
  1024x768 display, no physical GPU, no multi-monitor/DPI changes). Visual quality on a real GPU, multi-monitor, mixed DPI,
  full-screen games and sleep/wake are UNVERIFIED. Linux unit tests prove logic only, not Windows behaviour.
* **True Liquid Glass of arbitrary windows is impossible without modifying other apps.** Glass is drawn on OUR windows
  using either our own wallpaper, a GPU copy of the desktop (opt-in), or tinted translucency. The sampled desktop
  includes other apps' windows under our glass but cannot include our own overlays (excluded from capture).
* **Desktop sampling (Maximum Fidelity) hides our overlays from screenshots/screen shares** (`WDA_EXCLUDEFROMCAPTURE`) while it is on;
  there is no supported way to avoid both the feedback loop and this (`CAPTURE.md`). Compatibility and Performance modes do not.
  Protected (DRM) content and the secure desktop are never captured by design.
* **The native taskbar is never removed.** It is auto-hidden through the documented setting; at the screen edge
  hover it may still pop up (Compatibility mode leaves it untouched). The Win key/Start menu still work (Windows stays Windows).
* Re-using the macOS Tahoe look: shapes, motion and layout are original recreations; no Apple assets are used.
* Fullscreen exclusive games and some protected video surfaces cannot be overlaid; the dock hides for them.
* Updates are served from a separate public releases repo (`DISTRIBUTION.md`) that has **not been created yet**; no stable release exists.
* Automatic rollback is implemented and unit-tested; its end-to-end behaviour with the real installer is verified only on a CI VM, and the
  exact `Update.exe` command-line behaviour is confirmed there, not on user machines.
* Unsigned builds trigger SmartScreen warnings (see SIGNING.md).
* Dock tiles are placeholders, not real application icons yet.
