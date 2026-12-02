# Testing a DZA WinMac build on Windows

**This is an unsigned prototype. It has not yet been run on real Windows hardware by its authors** - you are the first
tester. It is designed so that nothing can stay changed: see "If something goes wrong".

## Get the build

GitHub -> Actions -> pick a green run -> Artifacts -> `DZAWinMac-test-build-N` (unzip). It contains `*Setup.exe`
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
