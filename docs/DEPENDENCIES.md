# Dependencies

| Package | Purpose | Notes |
|---|---|---|
| .NET 10 SDK/runtime | Language/runtime (self-contained, bundled in the installer) | LTS |
| Microsoft.Windows.CsWin32 | Compile-time Win32 P/Invoke generator | build-time only, no runtime dependency |
| Vortice.Direct3D11 / DXGI / DirectComposition / D3DCompiler | Direct3D 11 + DirectComposition bindings for the glass renderer | MIT |
| Velopack 1.2.161 | Installer, delta updates, rollback-capable update framework | MIT |
| xunit.v3 | Tests | test-only |

CI runs `dotnet list package --vulnerable --include-transitive` and fails on any known vulnerability.
Fonts: Segoe UI Variable (system) or Inter (OFL) are acceptable; no font is bundled yet.
