param(
    [ValidateSet('none', 'dump', 'selftest', 'record')]
    [string]$Mode = 'selftest',
    [switch]$SkipInstall,
    [int]$LogSeconds = 45
)

$ErrorActionPreference = 'Stop'
$adb = "$env:ANDROID_HOME\platform-tools\adb.exe"
$package = 'com.questcam.app'
$apk = 'F:\work\unity\QuestCamera\Builds\QuestCam.apk'
$device = (& $adb devices | Select-String 'device$' | Select-Object -First 1)
if (-not $device) { throw "No adb device connected" }

if (-not $SkipInstall) {
    if (-not (Test-Path $apk)) { throw "APK not found: $apk" }
    Write-Host "Installing $apk ..."
    & $adb install -r $apk
}

Write-Host "Granting permissions..."
& $adb shell pm grant $package horizonos.permission.HEADSET_CAMERA 2>&1 | Out-Null
& $adb shell pm grant $package android.permission.RECORD_AUDIO 2>&1 | Out-Null

& $adb shell am force-stop $package | Out-Null
& $adb logcat -c

$activity = (& $adb shell cmd package resolve-activity --brief $package) | Select-Object -Last 1
$activity = $activity.Trim()
if (-not $activity -or $activity -notmatch '/') {
    $activity = "$package/com.unity3d.player.UnityPlayerActivity"
}
Write-Host "Launching $activity (qc_cmd=$Mode)"

if ($Mode -eq 'none') {
    & $adb shell am start -n $activity
} else {
    & $adb shell am start -n $activity --es qc_cmd $Mode
}

Write-Host "Collecting logcat for $LogSeconds s..."
$logFile = "F:\work\unity\device.log"
$job = Start-Job -ScriptBlock {
    param($adb, $logFile)
    & $adb logcat -v time Unity:V QuestCamRecorder:V AndroidRuntime:E DEBUG:V *:S > $logFile
} -ArgumentList $adb, $logFile
Start-Sleep -Seconds $LogSeconds
Stop-Job $job -ErrorAction SilentlyContinue
Remove-Job $job -Force -ErrorAction SilentlyContinue

Write-Host "=== app log ==="
if (Test-Path $logFile) {
    Select-String -Path $logFile -Pattern 'QuestCam|Unity' | Select-Object -Last 120 | ForEach-Object { $_.Line }
}

$remote = "/sdcard/Android/data/$package/files"
Write-Host "=== files on device ==="
& $adb shell "ls -la $remote 2>/dev/null"
& $adb shell "ls -la $remote/selftest 2>/dev/null"
