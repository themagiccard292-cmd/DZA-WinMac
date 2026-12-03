<#
 End-to-end test of automatic update and automatic rollback with the REAL installer (Velopack) on a real Windows
 session. Needs: dotnet SDK, `vpk` (dotnet tool), a clean user profile (CI hosted runner). It DELETES
 %LOCALAPPDATA%\DZAWinMac and %LOCALAPPDATA%\DZAWinMacData - never run it on a machine you use.

 Scenario A: install v1 -> signed auto-update to a healthy v2 -> update commits, known-good = v2.
 Scenario B: install v1 -> signed auto-update to a v2 that CRASHES AT START-UP (before any app code runs) -> the
             independent guard must restore Windows, reinstall v1, keep the settings, and mark v2 as bad.
 The update manifests are really signed (throw-away dev key) and really verified; only the transport is a local folder.
#>
param(
    [string]$Repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [string]$Work = (Join-Path $PWD 'e2e-work'),
    [string]$Out = (Join-Path $PWD 'e2e-out')
)
$ErrorActionPreference = 'Stop'
$results = New-Object System.Collections.Generic.List[object]
function Result($name, $status, $detail) { $results.Add([pscustomobject]@{ test = $name; status = $status; detail = $detail }); Write-Host ("[{0}] {1}: {2}" -f $status, $name, $detail) }
function WaitFor($cond, $seconds) { $end = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $end) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 500 }; return $false }

$install = Join-Path $env:LOCALAPPDATA 'DZAWinMac'
$data = Join-Path $env:LOCALAPPDATA 'DZAWinMacData'
$appExe = Join-Path $install 'current\DZAWinMac.exe'
New-Item -ItemType Directory -Force $Work, $Out | Out-Null
$tools = Join-Path $Work 'tools'
$v1 = '0.9.0-dev.1'; $v2 = '0.9.0-dev.2'

function KillAll { Get-Process DZAWinMac, dza-recover, Update, DZAWinMac-developer-Setup -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2 }
function Wipe { KillAll; Remove-Item $install, $data -Recurse -Force -ErrorAction SilentlyContinue }
function AppLog { $f = Join-Path $data 'logs\app.log'; if (Test-Path $f) { Get-Content $f -Raw } else { '' } }
$txNames = @('Staged', 'Applying', 'Committed', 'RollingBack', 'RolledBack', 'RollbackFailed')
function Tx {
    $f = Join-Path $data 'state\update-transaction.json'
    if (-not (Test-Path $f)) { return $null }
    $t = Get-Content $f -Raw | ConvertFrom-Json
    $t.State = $txNames[[int]$t.State]
    $t
}
function Dump($label) {
    Write-Host "::group::DIAG $label"
    Write-Host "--- install dir"; Get-ChildItem $install -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" {0}  {1}" -f $_.Name, $_.Length) }
    Write-Host "--- packages"; Get-ChildItem (Join-Path $install 'packages') -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" {0}" -f $_.Name) }
    Write-Host "--- state"; Get-ChildItem (Join-Path $data 'state') -Recurse -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" {0}" -f $_.FullName.Substring($data.Length)) }
    Write-Host "--- processes"; Get-Process DZAWinMac, dza-recover, Update -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" {0} {1}" -f $_.Name, $_.Id) }
    Get-ChildItem (Join-Path $data 'logs') -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "--- log $($_.Name)"; Get-Content $_.FullName -Tail 60 }
    Get-ChildItem (Join-Path $data 'state\*.json') -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Raw }
    Write-Host "--- install root (with times) and installer logs"
    Get-ChildItem $install -Force -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" {0}  {1:HH:mm:ss}" -f $_.Name, $_.LastWriteTime) }
    Get-ChildItem $install -Filter '*.log' -Recurse -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "--- $($_.FullName)"; Get-Content $_.FullName -Tail 60 }
    Write-Host ("fault file in current: {0}; DZAWinMac.dll time: {1:HH:mm:ss}" -f (Test-Path (Join-Path $install 'current\fault-crash-on-start.txt')), (Get-Item (Join-Path $install 'current\DZAWinMac.dll') -ErrorAction SilentlyContinue).LastWriteTime)
    Write-Host "--- current folder: $((Get-ChildItem (Join-Path $install 'current') -ErrorAction SilentlyContinue | Measure-Object).Count) entries; sq.version:"
    Get-Content (Join-Path $install 'current\sq.version') -TotalCount 6 -ErrorAction SilentlyContinue
    Write-Host '--- try starting the installed app by hand'
    $env:DZA_ALLOW_TEST_HOOKS = '1'
    $pp = Start-Process (Join-Path $install 'current\DZAWinMac.exe') -PassThru -ErrorAction SilentlyContinue
    if ($pp) { Start-Sleep 5; Write-Host ("exited={0} code={1}" -f $pp.HasExited, $(if ($pp.HasExited) { $pp.ExitCode } else { '-' })) }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error' } -MaxEvents 3 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_.Message }
    Write-Host '::endgroup::'
}
function X { param($exe, [string[]]$a) & $exe @a; if ($LASTEXITCODE -ne 0) { throw "$exe $($a -join ' ') failed ($LASTEXITCODE)" } }

# ---- build tools, test key, packages --------------------------------------------------------------------------
X dotnet @('build', "$Repo\tools\DZA.Tools", '-c', 'Release', '-o', $tools, '-v', 'q')
$keys = Join-Path $Work 'keys'
X dotnet @("$tools\dza-tools.dll", 'keygen', '--purpose', 'dev', '--out-dir', $keys) | Out-Null
$env:DZA_UPDATE_SIGNING_KEY = (Get-Content "$keys\dza-update-dev.PRIVATE.b64" -Raw).Trim()
Get-Content "$keys\dza-update-dev.public.txt" | Set-Content "$Repo\src\DZA.Shell\Assets\update-public-keys.txt"   # workspace-only change for this test build

function Publish($version, $dir, [switch]$Broken) {
    X dotnet @('publish', "$Repo\src\DZA.Shell", '-c', 'Release', '-r', 'win-x64', '--self-contained', "-p:DzaVersion=$version", '-o', $dir, '-v', 'q')
    if ($Broken) { 'crash' | Set-Content (Join-Path $dir 'fault-crash-on-start.txt') }
}
function Pack($version, $dir, $feed) {
    X vpk @('pack', '--packId', 'DZAWinMac', '--packVersion', $version, '--packDir', $dir, '--mainExe', 'DZAWinMac.exe', '--runtime', 'win-x64', '--outputDir', $feed, '--channel', 'developer', '--icon', "$Repo\src\DZA.Shell\Assets\dza.ico")
}
function Manifest($version, $feed) {
    $m = Join-Path $feed 'update-manifest.developer.json'
    X dotnet @("$tools\dza-tools.dll", 'make-manifest', '--channel', 'developer', '--version', $version, '--packages', $feed, '--out', $m)
    X dotnet @("$tools\dza-tools.dll", 'sign', '--manifest', $m, '--out', "$m.sig")
}

$pub1 = Join-Path $Work 'pub1'; $pub2 = Join-Path $Work 'pub2'; $pub2bad = Join-Path $Work 'pub2bad'
Publish $v1 $pub1; Publish $v2 $pub2; Publish $v2 $pub2bad -Broken
$feedA = Join-Path $Work 'feedA'; $feedB = Join-Path $Work 'feedB'
Pack $v1 $pub1 $feedA; Copy-Item "$feedA\*Setup.exe" (Join-Path $Work 'setup-v1.exe'); Pack $v2 $pub2 $feedA; Manifest $v2 $feedA
Pack $v1 $pub1 $feedB; Pack $v2 $pub2bad $feedB; Manifest $v2 $feedB
Result 'build-and-sign-packages' 'PASS' "v1=$v1, v2=$v2 (healthy and crash-on-start variants), manifests signed with a throw-away development key"

function InstallV1AndStart($feed) {
    Wipe
    New-Item -ItemType Directory -Force $data | Out-Null
    '{"SchemaVersion":1,"General":{"EnvironmentEnabled":false},"Appearance":{"AccentColor":"#123456"},"Update":{"CheckAutomatically":true,"Behavior":"AutoDownloadAndInstall","Channel":"Developer","CheckIntervalMinutes":15}}' |
        Set-Content (Join-Path $data 'config.json') -Encoding UTF8
    & (Join-Path $Work 'setup-v1.exe') --silent | Out-Null
    $ok = WaitFor { Test-Path $appExe } 120
    KillAll
    if (-not $ok) { throw 'installation did not produce current\DZAWinMac.exe' }
    $env:DZA_ALLOW_TEST_HOOKS = '1'; $env:DZA_TEST_FEED_DIR = $feed
    $env:DZA_TEST_HEALTHY_SECONDS = '8'; $env:DZA_TEST_GUARD_GRACE_SECONDS = '8'
    Start-Process -FilePath $appExe
}

try {
    # ---------------- Scenario A: healthy update commits -------------------------------------------------------------
    InstallV1AndStart $feedA
    Result 'A-installed-v1' 'PASS' 'Velopack Setup installed v1 and the installed app started'
    $updated = WaitFor { (AppLog) -match [regex]::Escape("$v2 starting") } 150
    if (-not $updated) { Dump 'A (no update seen)' }
    Result 'A-auto-update-to-v2' ($(if ($updated) { 'PASS' } else { 'FAIL' })) "log shows v2 running: $updated"
    if ($updated) {
        $committed = WaitFor { (Tx).State -eq 'Committed' } 60
        Result 'A-update-committed' ($(if ($committed) { 'PASS' } else { 'FAIL' })) ("transaction state: " + (Tx).State)
        $kgIndex = Join-Path $data 'state\known-good\known-good.json'
        $kgText = if (Test-Path $kgIndex) { Get-Content $kgIndex -Raw } else { '' }
        Result 'A-known-good-is-v2' ($(if ($kgText -match [regex]::Escape($v2)) { 'PASS' } else { 'FAIL' })) ($kgText -replace '\s+', ' ')
    }
    New-Item -ItemType Directory -Force "$Out\A" | Out-Null; Copy-Item "$data\logs" "$Out\A\logs" -Recurse -ErrorAction SilentlyContinue
    KillAll

    # ---------------- Scenario B: v2 crashes at start-up -> guard rolls back -----------------------------------------
    InstallV1AndStart $feedB
    $logV1 = WaitFor { (AppLog) -match [regex]::Escape("$v1 starting") } 60
    Result 'B-installed-v1' ($(if ($logV1) { 'PASS' } else { 'FAIL' })) 'v1 running before the update'
    $began = WaitFor { (Tx).State -in @('Applying','RollingBack','RolledBack') } 90
    Result 'B-update-began' ($(if ($began) { 'PASS' } else { 'FAIL' })) ("transaction recorded before apply: $began")
    if (-not $began) { Dump 'B (update never began)' }
    $rolled = WaitFor { (Tx).State -eq 'RolledBack' } 240
    if (-not $rolled) { Dump 'B (no rollback)' }
    Result 'B-rolled-back' ($(if ($rolled) { 'PASS' } else { 'FAIL' })) ("transaction state: " + (Tx).State + " / " + (Tx).Reason)
    $backOnV1 = WaitFor { ([regex]::Matches((AppLog), [regex]::Escape("$v1 starting"))).Count -ge 2 } 60
    Result 'B-previous-version-running-again' ($(if ($backOnV1) { 'PASS' } else { 'FAIL' })) "v1 started again after the failed update: $backOnV1"
    $cfg = Get-Content (Join-Path $data 'config.json') -Raw
    Result 'B-settings-preserved' ($(if ($cfg -match '#123456') { 'PASS' } else { 'FAIL' })) 'accent colour setting survived update + rollback'
    $health = Get-Content (Join-Path $data 'state\startup-health.json') -Raw -ErrorAction SilentlyContinue
    Result 'B-bad-version-remembered' ($(if ($health -match [regex]::Escape($v2)) { 'PASS' } else { 'FAIL' })) 'failed version will not be offered again'
    $pending = (& "$install\current\dza-recover.exe" --status | Out-String)
    Result 'B-windows-desktop-clean' ($(if ($LASTEXITCODE -eq 0) { 'PASS' } else { 'FAIL' })) ($pending.Trim())
    New-Item -ItemType Directory -Force "$Out\B" | Out-Null; Copy-Item "$data\logs" "$Out\B\logs" -Recurse -ErrorAction SilentlyContinue
    Copy-Item "$data\state" "$Out\B\state" -Recurse -ErrorAction SilentlyContinue
}
catch { Result 'e2e-exception' 'FAIL' ($_ | Out-String) }
finally { KillAll }

$results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out 'update-rollback-results.json')
$fail = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
Write-Host "FAIL=$fail"
if ($fail -gt 0) { exit 1 }
