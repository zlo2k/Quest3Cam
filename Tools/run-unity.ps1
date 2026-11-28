param(
    [string]$LogFile = "",
    [string]$ExtraArgs = "",
    [int]$TimeoutSec = 2400,
    [string]$UnityExe = "F:\Unity\hub\6000.3.19f1\Editor\Unity.exe",
    [string[]]$DonePatterns = @('Exiting batchmode successfully', 'Aborting batchmode', 'Exiting without the bug reporter', 'BUILD result=')
)

# Project root = parent of this script's folder (Tools/..)
$project = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
if (-not $LogFile) { $LogFile = Join-Path $project "unity-batch.log" }

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $UnityExe)) { throw "Unity not found: $UnityExe (pass -UnityExe <path>)" }

# Kill stale instances that hold this project open (never touch other projects).
Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | ForEach-Object {
    if ($_.CommandLine -like "*$project*") {
        Write-Host "Killing stale Unity PID $($_.ProcessId)"
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
    }
}
Start-Sleep -Seconds 2
Remove-Item (Join-Path $project 'Temp\UnityLockfile') -Force -ErrorAction SilentlyContinue
Remove-Item $LogFile -Force -ErrorAction SilentlyContinue

$arguments = @('-batchmode', '-quit', '-projectPath', $project, '-buildTarget', 'Android', '-logFile', $LogFile)
if ($ExtraArgs) {
    $arguments += $ExtraArgs.Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)
}
Write-Host "Starting Unity: $($arguments -join ' ')"
$p = Start-Process -FilePath $UnityExe -ArgumentList $arguments -PassThru -WindowStyle Hidden

$deadline = (Get-Date).AddSeconds($TimeoutSec)
$done = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 3
    if (Test-Path $LogFile) {
        $text = Get-Content $LogFile -Raw -ErrorAction SilentlyContinue
        if ($text) {
            foreach ($pattern in $DonePatterns) {
                if ($text -match [regex]::Escape($pattern)) { $done = $true; break }
            }
        }
    }
    if ($done) { break }
    $alive = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
        Where-Object { $_.CommandLine -like "*$project*" }
    if (-not $alive -and (Test-Path $LogFile)) {
        Start-Sleep -Seconds 2
        $done = $true
        break
    }
}

if (-not $done) { Write-Host "TIMEOUT after $TimeoutSec s" }

if (Test-Path $LogFile) {
    $errors = Select-String -Path $LogFile -Pattern 'error CS|Exception:|Fatal|Aborting batchmode|BUILD result=' |
        Select-Object -Unique -First 40
    if ($errors) { Write-Host "=== key lines ==="; $errors | ForEach-Object { Write-Host $_.Line } }
    Write-Host "=== log tail ==="
    Get-Content $LogFile -Tail 8
} else {
    Write-Host "No log written"
}
