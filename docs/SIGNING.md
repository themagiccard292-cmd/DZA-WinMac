# Code signing strategy

**No code-signing certificate exists and none is assumed.** Until the owners decide otherwise, builds are unsigned,
clearly labelled test builds, and Windows SmartScreen shows its normal "Windows protected your PC" warning for new
downloads. DZA WinMac never tries to bypass SmartScreen, never disables Windows security features, and the updater never
auto-trusts an unsigned installer (updates are installed only after the manifest signature *and* package hashes verify).

There are two separate mechanisms; neither replaces the other:

| | Update-manifest signature | Authenticode signature |
|---|---|---|
| What | ECDSA P-256 over `update-manifest.<channel>.json` | Microsoft code signing of `.exe`/installer |
| Protects | the app against fake/tampered/downgraded updates | the user's first download against SmartScreen/"unknown publisher" |
| Checked by | our app (embedded public keys) | Windows (SmartScreen, UAC publisher name) |
| Status | **implemented and tested** (`KEY-MANAGEMENT.md`) | **not available** (needs a purchase) |
| Cost | free | see below |

## Options for Authenticode (decision for the owners - nothing is purchased)

Prices are approximate, change often, and must be re-checked with the vendor before buying.

| Option | Approx. cost | Notes |
|---|---|---|
| **Azure Artifact Signing** (formerly Trusted Signing) | ~US$10/month | Cloud HSM, short-lived certs, works from GitHub Actions; reputation builds quickly. Eligibility depends on country and identity validation (organisations, and individuals in some regions); a new individual/two-person project may not qualify. Velopack supports it. |
| **OV certificate** (DigiCert, Sectigo, SSL.com, ...) | ~US$200-450/year | Private key must be on a hardware token/HSM (CA/B Forum rule since 2023) - CI needs a cloud-HSM service (e.g. the CA's own, Azure Key Vault HSM) or a self-hosted runner with the token. SmartScreen reputation accrues gradually with downloads. |
| **EV certificate** | ~US$300-600/year | Stricter vetting (needs a registered organisation); EV no longer gives guaranteed instant SmartScreen reputation. Same HSM requirement. |
| **SignPath Foundation** | free | Only for qualifying open-source projects; not applicable while the source is private and unlicensed. |
| **Self-signed** | free | Test PCs only, after manually trusting it on your own machine. Worthless for other users; never presented as a real signature. |

Practical recommendation (not an action): first try Azure Artifact Signing's eligibility check (no commitment before
validation); if you do not qualify, the lowest-friction commercial route is an OV certificate with a cloud-HSM signing service.
Until then ship test builds exactly as now. When a certificate exists, add `--signParams`/`--azureTrustedSignFile` to the `vpk pack`
step in both workflows; no application change is needed.
