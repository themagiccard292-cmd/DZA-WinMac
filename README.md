# DZA WinMac

A reversible, native **macOS Tahoe-style desktop layer for Windows 10/11**, by Dean and Aiden.

> **Golden rule: Windows must always remain Windows underneath.** DZA WinMac never replaces Explorer, never patches
> system files, never modifies other applications, and can always be switched off - returning your PC to exactly the
> state it was in. Existing Windows apps are not touched.

**Status: early prototype (Phase 0). Not yet verified on real Windows hardware.** See [docs/PROGRESS.md](docs/PROGRESS.md)
for exactly what exists, what is untested and what is missing.

## What works in this build

* Tray app that switches between **Windows mode** and **macOS mode** (and back), with an independent recovery watchdog.
* A GPU-rendered **Liquid Glass Dock** demo (refraction, dispersion, rim light, nested glass tiles, magnification physics).
* Optional, opt-in **desktop sampling** so glass can refract what is really behind it (GPU only; never saved or uploaded).
* Journalled, reversible **taskbar auto-hide**, with a standalone `dza-recover.exe` and an emergency hotkey.
* Automatic update plumbing (signed manifests, channels) - dormant until a signing key is configured.

Everything else (real Dock, menu bar, Spotlight, launcher, Control Center, Mission Control, widgets, settings app) is
planned, not built. See the roadmap in docs/PROGRESS.md.

## Try it

Download a test build from the GitHub Actions run (artifact `DZAWinMac-test-build-N`) and follow
[docs/TESTING.md](docs/TESTING.md). Test builds are unsigned, so Windows SmartScreen will warn; that is expected and is
never bypassed.

## Build from source

Requires the .NET 10 SDK (see `global.json`). Windows projects compile on Linux/macOS too.

```bash
dotnet build DZAWinMac.slnx
dotnet test --solution DZAWinMac.slnx
dotnet publish src/DZA.Shell -c Release -r win-x64 --self-contained -o publish
```

## Documentation

* [Architecture](docs/ARCHITECTURE.md) · [Progress](docs/PROGRESS.md) · [Known limitations](docs/LIMITATIONS.md)
* [Testing guide](docs/TESTING.md) · [Releasing & updates](docs/RELEASING.md) · [Code signing](docs/SIGNING.md)
* [Dependencies](docs/DEPENDENCIES.md) · [Contributing](CONTRIBUTING.md)

## License

Copyright (c) Dean and Aiden. **All rights reserved.** No open-source license has been granted, and the repository is
private. Do not redistribute. A license will be chosen by the authors later.
