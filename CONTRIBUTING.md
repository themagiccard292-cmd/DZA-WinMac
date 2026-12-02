# Contributing

* The golden rule applies to every change: nothing may leave Windows modified when the app exits, crashes or is
  uninstalled. Any persistent change to Windows state **must** go through `ChangeJournal` (capture original -> record
  intent -> apply -> verify -> restore the recorded original) and have a restorer registered in `Win32Restorers`.
* Use [Conventional Commits](https://www.conventionalcommits.org): `feat:`, `fix:`, `feat!:`/`BREAKING CHANGE:`. Versions
  are computed from them automatically.
* `TreatWarningsAsErrors` and the latest analyzers are on. Keep Windows-specific code in `DZA.Platform.Win32`/`DZA.Glass`;
  keep `DZA.Core` platform-neutral so it is testable in Linux CI.
* Add tests with every change to `DZA.Core`. Never mark a feature complete unless it was verified on Windows; record
  unverified work as UNVERIFIED in docs/PROGRESS.md.
* Never commit secrets, signing keys or tokens. Never add telemetry or network calls other than update checks.
* Merge into `develop` -> `beta` -> `release` via pull requests; each merge publishes that channel automatically.
