# Update distribution architecture (design - nothing created yet)

**Status: designed and configured; the public repository has NOT been created.** Creating it and publishing anything
needs the owners' explicit approval. Until then `release.yml` is a dry run.

```
 private repo  themagiccard292-cmd/DZA-WinMac          public repo  themagiccard292-cmd/DZAWinMac-Releases
 (source, docs, CI, signing secrets)                   (installers, update packages, signed manifests,
        |  push to release|beta|develop                 checksums, release notes, version metadata - ONLY)
        v                                                       ^
 Actions: build -> test -> package -> sign -> verify  ---- publish with a narrowly scoped token ---+
                                                                |
 user's app  <-- anonymous HTTPS reads --------------------------+   (no token in the app, ever)
```

## What may go into the public repo (allowlist)

| Allowed | Notes |
|---|---|
| `DZAWinMac-<channel>-Setup.exe` | Velopack installer |
| `*-full.nupkg`, `*-delta.nupkg` | Velopack update packages |
| `*Portable.zip` | no-install build |
| `update-manifest.<channel>.json` + `.sig` | signed update manifest |
| `SHA256SUMS.txt` | checksums of the above |
| release notes | only `feat:`/`fix:`/`perf:` commit subjects, sanitised |
| version metadata | the release tag and Velopack `RELEASES`/`releases.<channel>.json` |

**Never:** source code, private docs, logs, `.pdb` symbols, test reports, credentials, signing keys, screenshots of private machines.
The workflow enforces this: an asset allowlist step fails the run on any other file name, scans the packages for
`.pdb/.cs/.csproj/.pem/.pfx/.key/.b64/.log/.env`, publishes with `-p:DebugType=None`, and builds release notes only from
conventional-commit subjects. **Review commit subjects: they become public.** The public repo has no Issues, Wiki, Pages or
Actions and contains no branches except an empty default branch with a README.

## Credentials (narrow scope, none in the app)

* The app reads the public repo anonymously; **no token is embedded**. (`UpdateServiceOptions.TokenProvider` stays null in
  distributed builds.)
* The private repo's pipeline publishes with **one** of:
  1. **GitHub App** (preferred): installed **only** on `DZAWinMac-Releases` with `Contents: read & write` and nothing else; the workflow
     mints a short-lived installation token (`actions/create-github-app-token`) - secrets: app id + private key.
  2. **Fine-grained personal access token**: resource owner = the account, **repository access = only `DZAWinMac-Releases`**,
     permission `Contents: read & write`, shortest practical expiry, stored as the environment secret `DZA_RELEASES_TOKEN`
     (currently what `release.yml` uses; swap to the App when convenient).
* Secrets live in the GitHub environments `release` / `prerelease` (reviewer-gated for Stable) and are used only by the publish steps.
* Separate from all that: the manifest **signing** key (`KEY-MANAGEMENT.md`). Publishing rights alone cannot make a client install anything,
  because the client requires a valid signature from a trusted key.

## Pipeline behaviour

Dry run by default: with `vars.DZA_PUBLISH_ENABLED != 'true'` the workflow does everything up to a verified, signed set of assets and uploads them as a
private workflow artifact (`release-<version>-DRYRUN`). When enabled, order is: draft release in the public repo -> upload packages + checksums ->
upload the signed manifest **last** -> re-download and re-verify signature, purpose and hashes -> create the version tag in the private repo ->
un-draft. A failure at any step leaves at most an invisible draft.

## Steps after the owners approve (not done yet)

1. Create the **public** repo `themagiccard292-cmd/DZAWinMac-Releases` (empty README only; disable Issues, Wiki, Projects; Actions off).
2. Create the GitHub App (or fine-grained token) scoped **only** to that repo; add its secret to the `prerelease` environment of the private repo first.
3. Set repo variable `DZA_RELEASES_REPO` (only if the name differs) and run a Developer release with `DZA_PUBLISH_ENABLED=true`.
4. Install the published Developer build on a test PC and confirm it updates from the public repo.
5. Only after `KEY-MANAGEMENT.md` section 5 is ticked: add the prod secret to `release`, then enable Stable.

## Why not the alternatives

* *Public source repo*: owners want the source private.
* *Private repo + token in the app*: any token in a distributed binary is public; rejected by the standing rule.
* *Object storage / CDN*: workable later (the client already verifies everything it downloads); GitHub releases are free and need no new vendor now.
