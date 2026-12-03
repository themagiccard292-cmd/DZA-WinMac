# Update-signing key management

The update manifest is signed with **ECDSA P-256**. The app embeds only **public** keys
(`src/DZA.Shell/Assets/update-public-keys.txt`). This is separate from Authenticode (see `SIGNING.md`).

Rules that always apply:

* The private key is **never** committed, embedded in a binary, written to a log, put in an issue/PR, or sent by chat/e-mail.
  `.gitignore` blocks `*.PRIVATE.b64`. `dza-tools sign` reads the key only from the environment variable
  `DZA_UPDATE_SIGNING_KEY` and never prints it.
* There are two kinds of key and they are **not interchangeable**:
  * `prod` - signs **Stable** releases. Lives only in the GitHub environment `release` (with required reviewers).
  * `dev` - signs Beta/Developer builds and CI test builds. Lives in the environment `prerelease`.
  A Stable build compiles in only `prod` keys (the release workflow strips `dev` lines), and the app refuses to accept
  a Stable manifest signed by a `dev` key. A leaked dev key therefore cannot ship a Stable update.
* A key id is the first 16 hex characters of SHA-256 over the public key; `dza-tools key-id --public-key <b64>` prints it.

## 1. Generate the production key (exact steps)

Do this once, on a trusted, offline-capable PC you control (not a shared or CI machine), with disk encryption on.

```bash
dotnet run --project tools/DZA.Tools -- keygen --purpose prod --out-dir ~/dza-keys
```

The tool writes `dza-update-prod.PRIVATE.b64` (mode 600) and `dza-update-prod.public.txt` and prints **only** the public
line and key id; the private key is never printed.

1. Store the private key in the owners' password manager (secure note) **and** an offline encrypted backup
   (e.g. encrypted USB kept somewhere safe). Two people should be able to recover it.
2. GitHub -> private repo -> Settings -> Environments -> `release` -> add secret `DZA_UPDATE_SIGNING_KEY`
   with the **contents** of the file. Add required reviewers to this environment.
3. Securely delete the local file (`shred -u` / Windows: `cipher /w` after delete) and clear shell history/clipboard.
4. Commit only the public line from `dza-update-prod.public.txt` into `update-public-keys.txt` (`prod <base64>`).
5. Repeat with `--purpose dev` for the `prerelease` environment secret and a `dev <base64>` line.
6. **Verify before enabling production distribution** (see section 5).

## 2. Rotation (planned)

Trust is a list, so rotation never needs a flag day:

1. Generate a new prod key (step 1). Add its `prod` line **in addition to** the old one; release a normal update.
   Every installed app that updates now trusts both.
2. Wait until the old version is no longer in significant use (several release cycles / weeks).
3. Switch the `release` environment secret to the new private key; the next release is signed by it.
4. Remove the old public line in a later release. Destroy the old private key.

Apps that skip the transition release can only reach the new key via a fresh installer from the releases page.

## 3. Emergency revocation (suspected key compromise)

1. **Stop the pipeline:** disable the `release` workflow and delete the `DZA_UPDATE_SIGNING_KEY` secret.
2. Generate a replacement prod key on a clean machine. Because the compromised key could sign anything, the new key
   cannot be delivered through a normal update from an untrusted position - use the backup mechanism:
   * Keep a **second, never-used prod key** pre-trusted in the app (its public line is embedded from the first release, its private
     half stored offline). Sign one emergency manifest with it.
3. That emergency manifest carries `RevokedKeyIds: ["<compromised key id>"]` and ships a build that embeds the new
   key. The app honours revocation **only from a manifest verified by a Production key that is not the one being revoked**,
   and then persists the revocation locally (`revoked-keys.json`) so the compromised key is rejected from then on, even
   if an attacker replays old manifests.
4. Remove the compromised public line from `update-public-keys.txt` in that and later builds.
5. Publish a notice on the releases page asking users on very old builds to reinstall from the installer.
6. If both prod keys are lost or compromised: there is no automatic recovery by design (that would be an attack path).
   Publish a new installer with new embedded keys and tell users to reinstall.

Recommendation: create the **backup prod key** at the same time as the first one, and keep it offline.

## 4. What the app enforces on every update

Signature valid for a trusted key; key purpose matches the channel (Stable needs `prod`); channel in the manifest equals the
configured channel; version strictly newer than installed (no downgrade, no replay of the same version); version format
matches the channel (`-beta.N`, `-dev.N`, none for Stable); package names are plain file names; checksums well-formed;
manifest size bounded; release URL must be HTTPS github.com; the Velopack feed's hash for the package must equal the one in the signed
manifest; Velopack then verifies the downloaded package. Any failure means: nothing is installed.
These are covered by unit tests (`UpdateTrustTests`, `KeyPolicyTests`) that run on every CI build.

## 5. Verification checklist before production distribution is enabled

* [ ] `update-public-keys.txt` contains at least one `prod` line (and the backup prod line).
* [ ] `release` environment secret is set; required reviewers are on.
* [ ] A dry-run release workflow (repo variable `DZA_PUBLISH_ENABLED` unset) passes, including the step
      "Verify signature ... --require-purpose prod".
* [ ] Negative test: `dza-tools verify` with the wrong key, a tampered manifest and a dev-signed Stable manifest all FAIL
      (these cases are automated in the unit tests; re-run them from the checked-out release commit).
* [ ] Private key deleted from the generation machine; backup recovery tested by a second person.
* [ ] Only then set the repo variable `DZA_PUBLISH_ENABLED=true` (see `DISTRIBUTION.md`).

Until all boxes are ticked **production distribution stays disabled**: the workflow is a dry run, and a Stable build refuses to
compile without a prod key.
