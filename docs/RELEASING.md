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

## One-time setup (owners)

1. `dotnet run --project tools/DZA.Tools -- keygen --out-dir ./keys` -> put the **public** key line in
   `src/DZA.Shell/Assets/update-public-keys.txt` and commit it.
2. Create GitHub environments `release` and `prerelease`; add the private key as secret `DZA_UPDATE_SIGNING_KEY` in both.
   Add required reviewers on `release` for a manual approval gate on Stable. Delete the local private key file.
3. Protect `release`, `beta`, `develop`: pull requests only, required status checks (`CI`), no force-push, no deletion.
4. Pin third-party actions to commit SHAs once the workflow is stable (currently major tags).

## How the app updates

Check every 15 min (+ at start, + on network restored, with exponential backoff and rate-limit awareness) ->
fetch & verify signed manifest (channel, downgrade, size, signature) -> Velopack feed must match manifest hashes ->
download -> (policy) wait while a full-screen app is active -> return to Windows mode (everything restored) -> apply & restart.
Behaviour (notify only / auto-download / auto-install), channel and interval are in `config.json`.

## Private repository caveat (decision needed)

While the repository is private, anonymous clients cannot read releases. Options: (a) keep testing with a runtime-only
token in `DZA_UPDATE_TOKEN` (never embedded; developer machines only); (b) host the release assets on a public,
update-only location (e.g. a separate public repo or object storage) - costs/exposure to be decided by the owners
before wide distribution. **Not decided yet.**

## Rollback

Velopack keeps the previous version for manual rollback. Crash loops are detected (3 unhealthy starts of one version):
the environment then stays in Windows mode and offers a reset. **Automatic rollback to the previous version is not implemented yet.**
