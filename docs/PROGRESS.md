# Progress

_Last updated: 2026-12-02. Rule: nothing is marked done unless it was verified as stated._

## Build and test status

| Item | Status |
|---|---|
| Solution builds (Linux, Release, warnings-as-errors) | verified locally |
| `DZA.Core` unit tests (116) | **pass** on Linux |
| Windows build in CI (`ci.yml`) | **UNVERIFIED** - workflows written, never run (not pushed) |
| HLSL compile with `fxc` | **UNVERIFIED** - CI hard gate; only a glslang pre-flight was done locally |
| App run on real Windows (tray, dock, taskbar, watchdog) | **NOT TESTED** |
| Visual fidelity of the glass | **NOT TESTED** (needs a human on a display) |
| Velopack installer/update end-to-end | **NOT TESTED** |
| Release tool (keygen/sign/verify/tamper) | smoke-tested locally on Linux |

## Completed (code exists, compiles; behaviour on Windows unverified unless stated)

* Platform-neutral core: config (validation, migrations, backups), logging, atomic IO, transactional change journal,
  recovery coordinator, shell lifecycle controller, taskbar auto-hide change, spring + dock physics (unit tested).
* Update trust: semantic versions, signed manifests, verifier, channel/downgrade rules, version calculator, backoff,
  crash-loop tracker (unit tested).
* Win32 layer, Liquid Glass renderer + shader, desktop sampler (opt-in), dock demo, recovery watchdog exe,
  update service, tray shell app, self-test, release tool, CI + release workflows, docs.

## In progress

* First runnable Windows test build (needs a push + CI run, awaiting approval).

## Remaining (not started)

Real Dock (app icons, running indicators, drag/drop, folders), menu bar, desktop icons layer, Spotlight, launcher,
Control Center, Mission Control, notifications, widgets, settings app, start-with-Windows, wallpaper layer,
multi-monitor/DPI/sleep-wake hardening, localisation, accessibility, installer polish, uninstall verification,
acceptance tests A-L, automatic update rollback.

## Known bugs / risks

* Unknown until first Windows run. Highest risks: shader compile errors, swapchain/DirectComposition setup,
  desktop-duplication behaviour, tray/hotkey edge cases, GPU compatibility.
* Test builds are unsigned (SmartScreen warning).

## Technical limitations

See [LIMITATIONS.md](LIMITATIONS.md).

## Decisions made

* C# on .NET 10, self-contained, x64; Direct3D 11 + DirectComposition via Vortice; CsWin32 for Win32.
* Taskbar auto-hide ON by default, journalled, restorable; Compatibility mode as fallback.
* Desktop sampling is opt-in with a consent prompt; GPU-only; excluded from capture of our overlays.
* Velopack + GitHub Releases for updates, with our own ECDSA-signed manifest on top.
* Branch-per-channel releases (`release`/`beta`/`develop`); other branches produce artifacts only.
* No license applied; repository stays private; nothing pushed without the owners' approval.
* Fonts: Segoe UI Variable / Inter (OFL) acceptable.

## Decisions needed from the owners

1. How updates are served while the repository is private (token vs public asset host) - see RELEASING.md.
2. Code-signing route (Azure Artifact Signing vs certificate) - see SIGNING.md.
3. Approval to push the branch so CI can build the first test artifact.

## Upcoming milestones

1. First Windows test build: confirm tray, glass dock, taskbar hide/restore, watchdog.
2. Fix whatever the first real run reveals; verify acceptance tests A-F on hardware.
3. Real Dock + menu bar. 4. Spotlight + launcher. 5. Control Center, Mission Control, notifications.
6. Settings app, polish, signing, public release.
