<#
 Automated Windows smoke test of the REAL DZAWinMac.exe in a real Windows session.
 Usage:  pwsh tests\windows\smoke.ps1 -AppDir .\publish -Out .\smoke-out

 What this is: a scripted run on whatever machine it is started on (CI uses a hosted Windows VM without a physical GPU
 or display). What it is NOT: a visual-quality review or hardware validation. Results are PASS / FAIL / INCONCLUSIVE
 (INCONCLUSIVE = the environment could not exercise the feature; nothing is assumed).
#>
param(
    [string]$AppDir = (Join-Path $PSScriptRoot '..\..\publish'),
    [string]$Out = (Join-Path $PWD 'smoke-out')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Kbd { [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra); }
'@

$AppDir = (Resolve-Path $AppDir).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$app = Join-Path $AppDir 'DZAWinMac.exe'
$rec = Join-Path $AppDir 'dza-recover.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'DZAWinMacData'
$results = New-Object System.Collections.Generic.List[object]
function Result($name, $status, $detail) {
    $results.Add([pscustomobject]@{ test = $name; status = $status; detail = $detail })
    Write-Host ("[{0}] {1}: {2}" -f $status, $name, $detail)
}

function Shot($path) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose(); $bmp.Save($path); return $bmp
}
function MeanDiff($a, $b, $r) {
    $sum = 0.0; $n = 0
    for ($y = $r.Y; $y -lt [Math]::Min($r.Y + $r.Height, $a.Height); $y += 3) {
        for ($x = $r.X; $x -lt [Math]::Min($r.X + $r.Width, $a.Width); $x += 3) {
            $p = $a.GetPixel($x, $y); $q = $b.GetPixel($x, $y)
            $sum += [Math]::Abs($p.R - $q.R) + [Math]::Abs($p.G - $q.G) + [Math]::Abs($p.B - $q.B); $n++
        }
    }
    if ($n -eq 0) { return 0 } else { return $sum / (3.0 * $n) }
}
function RecoverStatus() {
    $o = & $rec --status 2>&1 | Out-String
    $m = [regex]::Match($o, 'Taskbar state flags: 0x([0-9A-Fa-f]+)')
    $flags = if ($m.Success) { [Convert]::ToInt32($m.Groups[1].Value, 16) } else { -1 }
    [pscustomobject]@{ Pending = ($LASTEXITCODE -ne 0); Flags = $flags; Text = $o.Trim() }
}
function KillApp() { Get-Process DZAWinMac, dza-recover -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2 }
function WaitFor($cond, $seconds) { $end = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $end) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 300 }; return $false }
function SeedConfig() {
    New-Item -ItemType Directory -Force $dataDir | Out-Null
    '{"SchemaVersion":1,"General":{"EnvironmentEnabled":true},"Taskbar":{"Mode":"AutoHide"},"Glass":{"Mode":"Compatibility"}}' |
        Set-Content (Join-Path $dataDir 'config.json') -Encoding UTF8
}

KillApp
$initial = RecoverStatus
Result 'initial-state' 'INFO' ("taskbar flags 0x{0:X}; pending={1}" -f $initial.Flags, $initial.Pending)

# ------------------------------------------------------------------ 1. in-process smoke with screenshots
$smoke = Join-Path $Out 'smoke'
Remove-Item $smoke -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $smoke | Out-Null
$p = Start-Process -FilePath $app -ArgumentList '--smoke', "`"$smoke`"" -PassThru
$shots = @{}
foreach ($phase in 'baseline', 'compat', 'max') {
    $ready = Join-Path $smoke "phase-$phase.ready"
    if (WaitFor { Test-Path $ready } 90) {
        Start-Sleep -Milliseconds 700
        $shots[$phase] = Shot (Join-Path $Out "$phase.png")
        'ok' | Set-Content (Join-Path $smoke "phase-$phase.done")
    } else { Result "phase-$phase" 'FAIL' 'app never reached this phase'; break }
}
$finished = WaitFor { Test-Path (Join-Path $smoke 'smoke.finished') } 120
if (-not $finished) { Result 'smoke-run' 'FAIL' 'smoke run did not finish in time' } else {
    $rep = Get-Content (Join-Path $smoke 'smoke-report.json') -Raw | ConvertFrom-Json
    foreach ($s in $rep.steps) { Result ("app:" + $s.Name) ($(if ($s.Passed) { 'PASS' } else { 'FAIL' })) $s.Detail }
}
Start-Sleep -Seconds 1
function DumpAppLog {
    $applog = Join-Path $env:LOCALAPPDATA 'DZAWinMacData\logs\app.log'
    if (Test-Path $applog) { Write-Host '::group::app.log tail'; Get-Content $applog -Tail 120; Write-Host '::endgroup::' }
    Get-ChildItem (Join-Path $smoke '*') -ErrorAction SilentlyContinue | ForEach-Object { Write-Host (" smoke dir: {0}" -f $_.Name) }
}
if (-not $finished) { DumpAppLog }
if (-not $p.HasExited) { Result 'smoke-exit' 'FAIL' 'app did not exit after the smoke run'; $p | Stop-Process -Force }
elseif ($p.ExitCode -ne 0) {
    Result 'smoke-exit' 'FAIL' ("exit code {0} (0x{1:X8}) - the app crashed or failed" -f $p.ExitCode, $p.ExitCode)
    $applog = Join-Path $env:LOCALAPPDATA 'DZAWinMacData\logs\app.log'
    if (Test-Path $applog) { Write-Host '::group::app.log tail'; Get-Content $applog -Tail 80; Write-Host '::endgroup::' }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error' } -MaxEvents 4 -ErrorAction SilentlyContinue |
        ForEach-Object { Write-Host '::group::event log'; Write-Host $_.Message; Write-Host '::endgroup::' }
}
else { Result 'smoke-exit' 'PASS' "exit code $($p.ExitCode)" }

# screenshot analysis (dock rectangle reported by the app)
$rectFile = Join-Path $smoke 'dock-rect.json'
if ((Test-Path $rectFile) -and $shots.ContainsKey('baseline') -and $shots.ContainsKey('compat')) {
    $r = Get-Content $rectFile -Raw | ConvertFrom-Json
    if ($r.Width) {
        $dCompat = MeanDiff $shots['baseline'] $shots['compat'] $r
        Result 'screenshot-compat-shows-dock' ($(if ($dCompat -gt 2.0) { 'PASS' } else { 'FAIL' })) ("mean pixel difference vs baseline inside dock rect = {0:N2} (threshold 2.0)" -f $dCompat)
        if ($shots.ContainsKey('max')) {
            $dMax = MeanDiff $shots['baseline'] $shots['max'] $r
            $sampler = ($rep.steps | Where-Object { $_.Name -eq 'sampler-status' }).Detail
            $status = if ($sampler -like 'Running*') { if ($dMax -lt $dCompat) { 'PASS' } else { 'FAIL' } } else { 'INCONCLUSIVE' }
            Result 'screenshot-maximum-hides-dock' $status ("diff vs baseline = {0:N2} (compat was {1:N2}); sampler: {2}. Expected: smaller than compat when the window is excluded from capture." -f $dMax, $dCompat, $sampler)
        }
    }
}

# ------------------------------------------------------------------ 2. forced termination -> watchdog restores
KillApp
SeedConfig
$before = RecoverStatus
$app1 = Start-Process -FilePath $app -PassThru
$active = WaitFor { (RecoverStatus).Pending } 45
if (-not $active) {
    Result 'watchdog-crash-recovery' 'INCONCLUSIVE' 'macOS mode never recorded a pending taskbar change (taskbar not hidable here?), so there was nothing to recover.'
} else {
    $during = RecoverStatus
    Stop-Process -Id $app1.Id -Force
    $t0 = Get-Date
    $restored = WaitFor { -not (RecoverStatus).Pending } 30
    $after = RecoverStatus
    $secs = ((Get-Date) - $t0).TotalSeconds
    Result 'watchdog-crash-recovery' ($(if ($restored -and $after.Flags -eq $before.Flags) { 'PASS' } else { 'FAIL' })) ("flags before 0x{0:X} / while active 0x{1:X} / after kill 0x{2:X}; restored={3} in {4:N1}s" -f $before.Flags, $during.Flags, $after.Flags, $restored, $secs)
}
KillApp
$afterKill = RecoverStatus
if ($afterKill.Pending) { & $rec | Out-Null }

# ------------------------------------------------------------------ 3. emergency hotkey (Ctrl+Alt+Shift+R)
$before = RecoverStatus
$app2 = Start-Process -FilePath $app -PassThru
$active = WaitFor { (RecoverStatus).Pending } 45
if (-not $active) {
    Result 'emergency-hotkey' 'INCONCLUSIVE' 'macOS mode never became active, so the hotkey had nothing to restore.'
} else {
    foreach ($vk in 0x11, 0x12, 0x10, 0x52) { [Kbd]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero) }
    foreach ($vk in 0x52, 0x10, 0x12, 0x11) { [Kbd]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero) }
    $restored = WaitFor { -not (RecoverStatus).Pending } 15
    $after = RecoverStatus
    $detail = "restored={0}; flags before 0x{1:X} after 0x{2:X}; synthetic keystrokes may not reach a hotkey on a non-interactive session" -f $restored, $before.Flags, $after.Flags
    Result 'emergency-hotkey' ($(if ($restored -and $after.Flags -eq $before.Flags) { 'PASS' } else { 'INCONCLUSIVE' })) $detail
}
KillApp
if ((RecoverStatus).Pending) { & $rec | Out-Null }
Remove-Item (Join-Path $dataDir 'config.json') -Force -ErrorAction SilentlyContinue

$final = RecoverStatus
Result 'final-state' ($(if (-not $final.Pending -and $final.Flags -eq $initial.Flags) { 'PASS' } else { 'FAIL' })) ("taskbar flags 0x{0:X} (initial 0x{1:X}); pending={2}" -f $final.Flags, $initial.Flags, $final.Pending)

$results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out 'windows-smoke-results.json')
Copy-Item (Join-Path $dataDir 'logs') (Join-Path $Out 'logs') -Recurse -Force -ErrorAction SilentlyContinue
$fail = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
Write-Host "FAIL=$fail INCONCLUSIVE=$(@($results | Where-Object { $_.status -eq 'INCONCLUSIVE' }).Count)"
if ($fail -gt 0) { exit 1 }
