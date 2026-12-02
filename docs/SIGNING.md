# Code signing strategy

**No code-signing certificate is assumed.** Until one exists, builds are unsigned and Windows SmartScreen will show a
warning for new downloads. DZA WinMac never tries to bypass SmartScreen or any other Windows protection.

There are two separate signatures; do not confuse them:

1. **Update manifest signature (implemented).** An ECDSA P-256 signature over `update-manifest.<channel>.json`, checked
   by the app against the public key(s) embedded in `src/DZA.Shell/Assets/update-public-keys.txt`. This is what stops
   a tampered or fake update from being installed, and it is free. The private key lives only in the GitHub Actions
   secret `DZA_UPDATE_SIGNING_KEY`. Generate it with `dotnet run --project tools/DZA.Tools -- keygen --out-dir <dir>`.
2. **Authenticode signature of the .exe/installer (not yet available).** Removes/reduces SmartScreen warnings. Options:
   * **Azure Artifact Signing (formerly Trusted Signing):** about US$10/month, cloud HSM, good SmartScreen reputation;
     availability depends on country/business eligibility. Velopack supports it (`--azureTrustedSignFile`).
   * **OV/EV certificate from a CA:** roughly US$200-600/year; EV historically gave instant SmartScreen reputation.
     Since 2023 keys must live on a hardware token/HSM, which complicates CI.
   * **SignPath Foundation:** free for qualifying open-source projects; not applicable while the repository is private.
   * **Self-signed (development only):** fine for local testing after manually trusting it on your own PC; useless for
     other users and never to be presented as a real signature.

Dev strategy now: unsigned test builds + signed manifests. Decision needed from the owners before public release.
