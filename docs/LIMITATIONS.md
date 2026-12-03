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
* Automatic rollback is implemented, unit-tested, and exercised end-to-end with the real Velopack installer on a CI VM (healthy update commits;
  an update that crashes at start-up is rolled back, settings kept, version remembered as bad). Not yet seen on real user PCs, with
  antivirus products that lock files, on non-NTFS volumes, or with a rollback that itself fails on real hardware (safe mode is unit-tested only).
* Rollback uses a hard-linked snapshot of the installed folder rather than the installer's `apply --package`, which is therefore not used (and
  its syntax remains unverified). Velopack's auto-apply-at-start-up is switched off because it re-applied a downloaded broken package.
* Unsigned builds trigger SmartScreen warnings (see SIGNING.md).
* Dock, menu bar, Spotlight, Launcher, Mission Control, Widgets, Control Center and Settings are implemented but have only been smoke-tested on a
  CI VM (software renderer, no GPU, no real input). Treat every one of them as unverified on real hardware until you have tried it.
* Mission Control shows a card per window (app icon, name, title) - there are no live window pictures yet.
* Notifications from other apps cannot be read by a desktop app, so they stay in the Windows notification centre; Widgets does not mirror them.
* The glass backdrop in the default mode is your wallpaper file, not the windows behind the Dock/panels.
* Drop-down menus (logo menu, Window menu, Dock right-click) are native Windows popup menus, not glass.
* The menu bar reserves its space with the documented appbar API; some full-screen-style apps may ignore it.
* "Show Desktop" minimises windows and restores them again with the same shortcut; it does not use Windows' own Show Desktop.
* Spotlight searches app names and recent files; it does not search file contents.
