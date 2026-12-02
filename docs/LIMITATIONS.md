# Known technical limitations

* **Nothing Windows-specific has been executed yet.** Code is compile-verified on Linux only; rendering, hotkeys,
  watchdog and taskbar behaviour are UNVERIFIED on real Windows.
* **True Liquid Glass of arbitrary windows is impossible without modifying other apps.** Glass is drawn on OUR windows
  using either our own wallpaper, a GPU copy of the desktop (opt-in), or tinted translucency. The sampled desktop
  includes other apps' windows under our glass but cannot include our own overlays (excluded from capture).
* **Desktop sampling hides our overlays from screenshots/screen shares** (`WDA_EXCLUDEFROMCAPTURE`) while it is enabled.
  Protected (DRM) content and the secure desktop are never captured by design.
* **The native taskbar is never removed.** It is auto-hidden through the documented setting; at the screen edge
  hover it may still pop up (Compatibility mode leaves it untouched). The Win key/Start menu still work (Windows stays Windows).
* Re-using the macOS Tahoe look: shapes, motion and layout are original recreations; no Apple assets are used.
* Fullscreen exclusive games and some protected video surfaces cannot be overlaid; the dock hides for them.
* Update feed from a **private** repository needs a token or a public asset host (decision pending, see RELEASING.md).
* Automatic **rollback** to the previous version after a bad update is not implemented (crash-loop detection is).
* Unsigned builds trigger SmartScreen warnings (see SIGNING.md).
* Dock tiles are placeholders, not real application icons yet.
