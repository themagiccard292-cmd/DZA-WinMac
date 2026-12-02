# Architecture

```
DZA.Core            platform-neutral (tested on Linux): config, journal, shell lifecycle, spring/dock physics, update trust
DZA.Platform.Win32  CsWin32 wrappers: UI thread, host window/tray/hotkeys, taskbar state, monitors, fullscreen detection
DZA.Glass           Direct3D 11 + DirectComposition Liquid Glass renderer, desktop sampler, dock demo content
DZA.Updater         signed-manifest gate + Velopack, scheduling/backoff, GitHub client (host allow-list)
DZA.Recovery        dza-recover.exe: standalone restore tool + watchdog + emergency hotkey (shares only Core/Win32)
DZA.Shell           DZAWinMac.exe: composition root, tray UI, self-test
tools/DZA.Tools     CI tool: keygen, next-version, make-manifest, sign, verify
```

## Reversibility

* `ChangeJournal`: capture original -> persist `Applying` -> apply -> verify -> restore the recorded original. Entries are
  tied to a PID + process start time so orphans (crash/power loss) are detected on next start.
* Persistent mutations are limited to taskbar auto-hide. All other effects are our own windows and vanish with the process.
* Three independent restorers: graceful disable, watchdog process, `dza-recover.exe` (+ Velopack uninstall/update hooks).
* Precondition: the taskbar is only hidden while the watchdog reports "armed".
* `ShellController` enables components in order (watchdog, dock, taskbar) and disables in reverse; a critical failure
  rolls everything back; non-critical failures degrade (e.g. Compatibility mode).

## Rendering

Every glass window is `WS_EX_NOREDIRECTIONBITMAP` with a premultiplied-alpha flip-model swapchain on a DirectComposition
visual. One event-driven render thread (idle = zero cost; animation paced by `DwmFlush`). `Glass.hlsl` computes a
rounded-rect SDF, bezel lens refraction, chromatic dispersion, mip-blur backdrop, cursor-steered specular rim lights and
independently composited nested glass tiles. Backdrop = own wallpaper | desktop sample | reduced tint.

## Update trust chain

ECDSA-signed manifest -> vouches for Velopack feed asset hashes -> Velopack verifies the package. Channel/version rules,
downgrade guard, safe filenames, https github.com only, redirect allow-list.
