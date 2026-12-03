# Testing a DZA WinMac build on Windows

**This is an unsigned prototype. It has been exercised only on GitHub-hosted Windows virtual machines (see the table below),
never on real hardware by its authors** - you are the first hardware tester. It is designed so that nothing can stay changed:
see "If something goes wrong".

## Automated tests vs real hardware tests (what each does and does NOT prove)

| Area | Linux unit tests (166) | Windows CI VM (hosted, software renderer, 1 virtual 1024x768 display) | Real PC (you) |
|---|---|---|---|
| Config, journal, update-trust, rollback *logic*, render-plan rules | yes | - | - |
| Build, warnings-as-errors, dependency scan | - | yes | - |
| HLSL compile (fxc) and runtime shader compile | - | yes | - |
| Direct3D 11 init, swap chain, glass window | - | yes (Microsoft Basic Render Driver = software) | **needed** (real GPU) |
| Glass look: refraction, dispersion, rim light | - | no (only "dock visible" pixel check) | **needed (human eye)** |
| Dock magnification feel | unit-tested physics only | no | **needed** |
| Taskbar auto-hide and exact restore, 15 enable/disable cycles | logic only | yes | recommended |
| Watchdog restores after the app is killed | - | yes (restored in ~0.3 s) | recommended |
| Emergency hotkey | - | **inconclusive** (synthetic keys) | **needed** |
| Desktop sampling (Desktop Duplication) and capture exclusion | - | yes on the VM: sampler runs, dock absent from screenshot | **needed** (real GPU, multi-GPU laptops) |
| Real Velopack install -> signed update -> commit; failed update -> rollback | logic only | see PROGRESS.md for the current result | recommended |
| Full-screen apps/games, multi-monitor, mixed DPI, sleep/wake, battery | - | **no** | **needed** |

`tests/windows/smoke.ps1` (real app, screenshots, kill test, hotkey) and `tests/windows/update-rollback.ps1` (real installer)
run in CI and produce PASS / FAIL / INCONCLUSIVE; a green CI run does **not** mean "verified on hardware".

## Rendering modes (Tray -> Settings / config.json `Glass.Mode`)

* **Compatibility (default):** no desktop pixel capture; the glass uses our own wallpaper layer; the dock **is visible** in screenshots and screen sharing.
* **Maximum Fidelity:** needs `Glass.DesktopSampling` consent; real-time desktop sampling, full refraction, dispersion, rim reflection.
  **The dock is hidden from screenshots and screen sharing while this mode samples** (Windows limitation, see CAPTURE.md).
* **Performance:** cheaper shader (no dispersion/reflection), 45 fps cap, minimal background work; for games and weak PCs.

## Get the build

GitHub (private repo) -> Actions -> the newest green **CI** run on branch `claude/amazing-knuth-49xxu5` -> Artifacts -> `DZAWinMac-test-build-N` (unzip; you need access to the private repo). It contains `*Setup.exe`
(installer), `*Portable.zip` (no install, no updates) and `BUILD-INFO.txt`.

Windows SmartScreen will say "Windows protected your PC" because the build is not code-signed. Only continue if you
trust the source. We never ask you to disable SmartScreen or antivirus.

## Quick start (recommended: Portable.zip)

1. Unzip anywhere (e.g. Downloads). Run `DZAWinMac.exe`. A small icon appears in the tray (click `^` if hidden).
2. Right-click the tray icon -> **Run self-test**. Attach the JSON report if anything says FAIL.
3. Right-click -> **Switch to macOS mode**. A glass dock should appear at the bottom centre; the Windows taskbar
   auto-hides (turn this off first via "Auto-hide Windows taskbar" for compatibility mode).
4. Move the mouse over the dock: tiles should magnify smoothly with a spring feel; the glass should show a bright rim
   light that follows the cursor.
5. Right-click -> **Switch to Windows mode**. The taskbar must return exactly as it was.

Hotkeys: `Ctrl+Alt+M` toggles modes; `Ctrl+Alt+Shift+R` is the **emergency restore** (works even if the app hangs).

## What to check and report

| # | Check | Expected |
|---|---|---|
| 1 | Self-test | all PASS (visual checks are "NOT RUN" by design) |
| 2 | Dock appears, no flicker, transparent corners | |
| 3 | Dock magnification, rim light, refraction look right? | subjective - describe/screenshot |
| 4 | Taskbar hides on enter, **returns exactly as before** on exit | |
| 5 | Switch modes 10x quickly | no leftover windows, no crash |
| 6 | Kill `DZAWinMac.exe` in Task Manager while in macOS mode | within seconds the taskbar returns (watchdog) |
| 7 | Run a full-screen video/game | dock hides, comes back afterwards |
| 8 | Optional: enable *Desktop sampling* (read the consent text) | glass shows the real desktop behind it |
| 9 | Multi-monitor / different DPI / laptop on battery / sleep-wake | report anything odd |
| 10 | Windows apps (Explorer, browser, Office) | completely unchanged |

Not implemented yet (do not report as bugs): real app icons, menu bar, Spotlight, launcher, Control Center,
Mission Control, widgets, settings app, start-with-Windows.

## If something goes wrong

* Run **`dza-recover.exe`** (next to the app; double-click). It restores whatever DZA changed from the recorded originals.
  `dza-recover.exe --status` only reports.
* Or press `Ctrl+Alt+Shift+R`, or tray -> **Emergency: restore Windows now**.
* Worst case, Windows' own setting: Settings -> Personalization -> Taskbar -> Taskbar behaviours -> "Automatically hide
  the taskbar" is the only persistent setting we ever change.
* Uninstalling (Settings -> Apps) restores everything first.

## Diagnostic logs

`%LOCALAPPDATA%\DZAWinMacData\` -> `logs\` (app.log, recovery.log, rotating JSON lines), `diagnostics\` (self-test
reports), `state\change-journal.json` (what we changed and the original values), `config.json`.
Tray -> **Open logs folder** opens it. Logs contain no screen content, no file names from your PC and are never uploaded.
Please attach `logs\` + the newest `selftest-*.json`, your Windows version, GPU, display setup.

## Privacy

No telemetry. Desktop sampling (off by default) copies pixels GPU-to-GPU only; frames are never saved, recorded, read by
the CPU or sent anywhere; protected content and the secure desktop are never captured; it pauses for full-screen apps.
While it is on, the dock is excluded from screenshots/screen sharing (a Windows limitation, see LIMITATIONS.md).

## Feature checklist for a real PC (please tick and report)

Switch macOS mode on (tray menu or Ctrl+Alt+M), then try each. Report anything that looks or behaves wrong, with a photo of the screen.

- [ ] Dock: icons are the real app icons; running apps have a dot; click launches/activates; drag reorders; right-click shows Open / Keep / Remove / Quit; magnification on hover.
- [ ] Menu bar: logo menu (About, Launchpad, Mission Control, System Settings, Lock/Sleep/Restart/Shut Down/Log Out), app name follows the front window, battery, clock. Windows aren't hidden behind it.
- [ ] Spotlight (Ctrl+Alt+Space): type an app name, press Enter; type `12*7`; Esc closes.
- [ ] Control Center (menu-bar toggle icon): Wi-Fi, Bluetooth, dark mode, volume slider, mute, media buttons.
- [ ] Launcher (Ctrl+Alt+L): grid of apps, type to filter, mouse wheel pages.
- [ ] Mission Control (Ctrl+Alt+Up): click a card to bring that window up. Show Desktop (Ctrl+Alt+D) twice.
- [ ] Widgets (click the clock): calendar and CPU/memory/disk/battery gauges.
- [ ] Settings (logo menu > System Settings...): every page; try the toggles, the glass sliders (look should change live), Reset Dock, Check now.
- [ ] Turn macOS mode off: taskbar and work area return to normal. Ctrl+Alt+Shift+R also restores Windows.
- [ ] Multi-monitor, display scaling above 100%, a full-screen game or video (overlays should hide), sleep/wake.
