# Progress

_Last updated: 2026-12-03. Rule: nothing is marked verified unless it was actually run as stated. "CI VM" = a GitHub-hosted
Windows virtual machine (software renderer, one virtual 1024x768 display, no physical GPU). It is real Windows, but it is **not**
real hardware._

## Build and test status

| Item | Status |
|---|---|
| Linux build + 208 unit tests (config, journal, update trust, key policy, rollback and guard logic, render plan) | **pass** (CI, every push) |
| Windows build, warnings-as-errors, dependency vulnerability scan | **pass** on CI VM |
| HLSL compile with `fxc` + runtime shader compile + Direct3D 11 init | **pass** on CI VM (software renderer) |
| App start, tray, glass dock window visible, frames rendered | **pass** on CI VM; dock detected in a screenshot |
| Taskbar auto-hide applied and restored exactly; 15 enable/disable cycles | **pass** on CI VM |
| Watchdog restores Windows after the app is force-killed | **pass** on CI VM (~0.3 s) |
| Emergency hotkey | restore path **pass**; real key delivery **INCONCLUSIVE** (synthetic keystrokes) - needs a human |
| Desktop sampling (Maximum Fidelity) + capture exclusion | **pass** on CI VM (sampler running; dock absent from screenshot, present in Compatibility). Real GPU not tested |
| Velopack install -> signed auto-update -> commit (known-good = new version) | **pass** on CI VM |
| Failing update (crashes at start-up) -> independent guard rolls back, settings kept, bad version remembered, Windows clean | **pass** on CI VM |
| Real Dock (icons, running dots, pinning, drag-reorder, launch/activate/quit, context menu) | **written, compiles, 12 model tests pass on Linux**; on Windows only the smoke checks (icon extraction, entries, icons loaded) run in CI - behaviour with a real mouse is **NOT TESTED** |
| Menu bar (logo menu with lock/sleep/restart/shut down, active app + Window menu, battery, search, Control Center, clock) with space reserved via the appbar API | **written and compiles**; CI smoke checks text rendering, bar visibility, work-area reservation and its restoration; looks and behaviour with a real mouse **NOT TESTED** |
| Spotlight (Ctrl+Alt+Space or menu-bar magnifier): app/recent-file search, calculator, web row | search ranking and calculator **pass** unit tests (26 on Linux); window, typing and icons only smoke-tested on the CI VM; real typing/hotkey **NOT TESTED** |
| Control Center (Wi-Fi/Bluetooth radios, dark mode, volume + mute, now playing, Settings shortcuts) | **written and compiles**; CI only opens it and reads state (a VM has no radios/speaker); toggles and slider **NOT TESTED** on real hardware |
| Real-wallpaper glass backdrop (your own wallpaper file is decoded in-process; no screen capture) | decode path smoke-tested on the CI VM with a generated picture; appearance on your wallpaper **NOT TESTED** |
| Launcher (Launchpad grid), Mission Control (window cards, Show Desktop), Widgets (calendar + system gauges, from the clock) | calendar maths unit-tested; each opens/closes in the CI smoke test; layout, input feel and Show Desktop **NOT TESTED** by a human; Mission Control has no live window pictures yet |
| Settings window (General, Appearance, Glass, Dock, Shortcuts, Updates, About; open-at-login, theme, glass quality + sliders, restore Windows) | **written and compiles**; CI opens it, draws all 7 pages and closes it; clicking, sliders, open-at-login and live glass tuning **NOT TESTED** on real hardware |
| Glass tuned toward the macOS Tahoe reference (clearer tint, thin soft edge, no glow, reduced colour fringing), airier Dock proportions, name label above the hovered icon | shader compiles in CI; the label window opens in the smoke test; whether it actually **looks like Tahoe on your display is NOT TESTED** (a CI VM has no GPU) |
| Round 2 polish: fallback app icons (no bare colour tiles), traffic-light close/minimise/zoom buttons for the front window in the menu bar (and red dots in Mission Control), supersampled menu-bar text, stronger liquid-glass lensing/specular | compiles, 208 unit tests pass, shader compiles in CI; **how any of it looks and feels on a real display is NOT TESTED** |
| Visual fidelity of the glass, dock feel | **NOT TESTED** (needs a human on a real display) |
| Real GPU, multi-monitor, mixed DPI, full-screen games, sleep/wake, battery | **NOT TESTED** |
| Update from the public releases repo | **NOT TESTED** - repo not created (awaiting approval) |
| Commercial code signing | **not available** (decision pending); builds are unsigned test builds |

## Bugs found by running on real Windows (and fixed)

* Desktop-duplication COM object was released from another thread while in use (crash 0xC0000005, then a hang) - found when the
  sampler path was first exercised; fixed by single-thread ownership and frame/texture synchronisation.
* A Setup-installed Velopack app keeps no package of its own version, so package-based rollback could never be armed for the first update;
  replaced by a hard-linked snapshot of the healthy installed folder.
* Velopack re-applied a still-downloaded broken package when the rolled-back version started (rolling the install forward again);
  auto-apply at start-up disabled, downloaded packages dropped on rollback.
* The smoke test accepted a crashed app as "exit PASS"; now it fails and dumps the log.

## Completed

* Menu bar (2026-12-03, unverified on hardware): glass strip, real foreground app name, native drop-down menus, battery, clock, glyphs; the CPU text canvas
  (`TextCanvas`) and the GPU overlay path are shared by every later surface (Spotlight, Control Center, settings).

* Real Dock (2026-12-03, unverified on hardware): pinned + running apps, real shell icons in a GPU atlas, running indicators, active-app state,
  click to launch/activate, right-click menu (Open/Keep/Remove/Quit), drag to reorder, persisted in `dock.json`.

* Platform-neutral core: config, logging, atomic IO, change journal, recovery, lifecycle, taskbar change, spring/dock physics.
* Update trust: ECDSA-signed manifests, typed production/development keys, rotation, revocation, channel and downgrade rules,
  tamper rejection (tests), key tool (`dza-tools`); docs `KEY-MANAGEMENT.md`.
* Automatic rollback: transaction, known-good snapshot, config snapshot, new-version check (layer A), independent guard (layer B), safe mode.
* Three rendering modes (Maximum Fidelity / Compatibility / Performance) with a unit-tested `RenderPlan`; capture investigation in `CAPTURE.md`.
* Distribution architecture and dry-run release workflow for the separate public repo (`DISTRIBUTION.md`); **nothing created or published**.
* CI: Linux tests, Windows build/tests/smoke/e2e, downloadable test bundle.

## In progress / next (only after the owners validate the first Windows build on a real PC)

 wallpaper layer,
Liquid Glass settings app, Spotlight, Control Center, launcher, Mission Control, widgets. Visual fidelity work to Tahoe level
(needs real-display feedback).

## Known risks

* Everything visual and everything GPU-specific is unverified on hardware. Highest risks: real GPU driver behaviour of the
  swap chain / DirectComposition / Desktop Duplication, hybrid-GPU laptops, multi-monitor/DPI changes, hotkey conflicts.
* Test builds are unsigned (SmartScreen warning).

## Decisions needed from the owners

1. **Approve creating the public repo `DZAWinMac-Releases`** (and the scoped publishing credential) - `DISTRIBUTION.md`.
2. **Generate the production (and backup) signing key** and set the `release` environment secret - `KEY-MANAGEMENT.md` (production distribution stays off until verified).
3. Code-signing route and budget - `SIGNING.md` (nothing purchased).
4. Report results of the real-hardware checklist in `TESTING.md`.

## Decisions made

* C# on .NET 10, self-contained x64; Direct3D 11 + DirectComposition (Vortice); CsWin32.
* Taskbar auto-hide ON by default, journalled, restorable; Compatibility rendering by default; sampling opt-in with consent.
* Velopack + GitHub Releases (public releases repo) with our own ECDSA-signed manifest on top; branch-per-channel releases; dry-run by default.
* No license applied; source repository stays private.
