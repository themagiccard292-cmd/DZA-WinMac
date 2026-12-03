# Releasing and automatic updates

## Branches and channels

| Branch | Channel | GitHub release | Version example |
|---|---|---|---|
| `release` | Stable | normal release | `1.4.0` |
| `beta` | Beta | pre-release | `1.5.0-beta.3` |
| `develop` | Developer | pre-release | `1.5.0-dev.12` |
| anything else | - | **none** (workflow artifact only) | `0.1.0-ci.N` |

Versions are computed from Git tags and Conventional Commits (`feat:` = minor, `fix:` = patch, `!`/`BREAKING CHANGE:` = major;
pre-1.0 rules are in `VersionCalculator`). Merging into a channel branch runs `.github/workflows/release.yml`.

## Pipeline order (nothing is published until the last step)

version -> build (warnings are errors) -> unit tests -> dependency vulnerability scan -> fxc shader compile ->
publish self-contained -> Velopack package (installer, full + delta packages, portable zip) -> release notes ->
**signed manifest created** -> signature verified with the key embedded in the app -> **draft** GitHub release with all
packages -> manifest + signature uploaded **last** -> everything re-downloaded and re-verified -> release un-drafted.

A failure anywhere leaves at most an invisible draft; no client is offered anything. The workflow refuses to run
without `DZA_UPDATE_SIGNING_KEY` (never publishes unsigned update metadata).

**Releases are published to the separate PUBLIC repository `DZAWinMac-Releases`, never from the private source repo**
(`DISTRIBUTION.md`). The workflow is a **dry run** until the repo variable `DZA_PUBLISH_ENABLED` is `true`; a dry run
does everything except publishing and keeps the verified assets as a workflow artifact. Stable builds compile in only
production keys; Beta/Developer builds are signed with the development key (`KEY-MANAGEMENT.md`).

## One-time setup (owners)

1. Generate **separate** production and development keys exactly as in `KEY-MANAGEMENT.md` (`keygen --purpose prod|dev`) and
   commit only the **public** lines to `src/DZA.Shell/Assets/update-public-keys.txt`.
2. Create GitHub environments `release` (prod key) and `prerelease` (dev key) with secret `DZA_UPDATE_SIGNING_KEY`;
   add required reviewers on `release`. Delete the local private key files.
   After the owners approve creating `DZAWinMac-Releases`, add the scoped publishing credential (`DISTRIBUTION.md`).
3. Protect `release`, `beta`, `develop`: pull requests only, required status checks (`CI`), no force-push, no deletion.
4. Pin third-party actions to commit SHAs once the workflow is stable (currently major tags).

## How the app updates

Check every 15 min (+ at start, + on network restored, with exponential backoff and rate-limit awareness) ->
fetch & verify signed manifest (channel, downgrade, size, signature) -> Velopack feed must match manifest hashes ->
download -> (policy) wait while a full-screen app is active -> return to Windows mode (everything restored) -> apply & restart.
Behaviour (notify only / auto-download / auto-install), channel and interval are in `config.json`.

## Rollback (automatic)

Before an update is applied the app records a transaction, keeps the **last verified-good package** (`state\known-good`) and
snapshots `config.json`. Two independent layers watch the result:

* **Layer A - the new version itself:** at start-up it checks the transaction; if it stays healthy for the grace period the update is
  *committed* (and becomes the new known-good). If it detects a failed start it restores Windows and rolls back.
* **Layer B - an independent guard process** started by the *old* version from a hard-linked copy of itself (so it works even if
  the new version cannot start at all). If the new version never commits within the deadline or crash-loops, the guard restores
  the Windows desktop first (taskbar, hotkeys, overlays), reinstalls the known-good package, restores the compatible config snapshot,
  records the failed version as **bad** (never offered again) and restarts the old version.
* **If rollback itself fails:** safe mode - Windows is restored and all overlays stay disabled; the user gets a message and
  `dza-recover.exe` remains available. The user is never left inside a broken environment.

Logic is unit-tested on Linux (`RollbackTests`, `GuardPolicyTests`); the real installer/update/rollback flow is exercised on a
Windows runner by `tests/windows/update-rollback.ps1` (CI job "Update + rollback end-to-end"). **Not yet tested on real user hardware.**
