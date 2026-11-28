param(
    [ValidateSet('dump', 'selftest', 'record', 'none')]
    [string]$Mode = 'selftest',
    [switch]$SkipInstall,
    [int]$WaitSeconds = 75
)

$ErrorActionPreference = 'Continue'
$adb = "$env:ANDROID_HOME\platform-tools\adb.exe"
$package = 'com.questcam.app'
$activity = "$package/com.unity3d.player.UnityPlayerGameActivity"
$apk = 'F:\work\unity\QuestCamera\Builds\QuestCam.apk'
$dest = 'F:\work\unity\_device'

if ((& $adb devices | Select-String 'device$' | Measure-Object).Count -eq 0) { throw "No adb device" }

if (-not $SkipInstall) {
    Write-Host "Installing $apk ..."
    & $adb install -r $apk | Select-Object -Last 2
}

& $adb shell pm grant $package horizonos.permission.HEADSET_CAMERA 2>&1 | Out-Null
& $adb shell pm grant $package android.permission.RECORD_AUDIO 2>&1 | Out-Null
& $adb shell am force-stop $package | Out-Null
& $adb shell rm -rf "/sdcard/Android/data/$package/files/selftest" | Out-Null
& $adb logcat -c
& $adb shell svc power stayon true | Out-Null
& $adb shell input keyevent KEYCODE_WAKEUP | Out-Null
Start-Sleep -Seconds 2

Write-Host "Launching with qc_cmd=$Mode"
& $adb shell am start -n $activity --es qc_cmd $Mode | Out-Null

$deadline = (Get-Date).AddSeconds($WaitSeconds)
$sawFile = $false
while ((Get-Date) -lt $deadline) {
    & $adb shell input keyevent KEYCODE_WAKEUP 2>&1 | Out-Null
    if (-not $sawFile) {
        $listing = (& $adb shell "ls /sdcard/Android/data/$package/files/selftest/ 2>/dev/null") -join ' '
        if ($listing -match 'selftest\.txt') {
            $sawFile = $true
            Write-Host "selftest.txt appeared"
            Start-Sleep -Seconds 12   # let the recording part finish
            break
        }
    }
    Start-Sleep -Seconds 3
}

Write-Host "=== pulling artifacts ==="
New-Item -ItemType Directory -Force -Path $dest | Out-Null
& $adb pull "/sdcard/Android/data/$package/files/selftest" $dest 2>&1 | Select-Object -Last 2
& $adb shell "ls -la /sdcard/Android/data/$package/files/selftest 2>&1"

Write-Host "=== selftest.txt ==="
if (Test-Path "$dest\selftest\selftest.txt") { Get-Content "$dest\selftest\selftest.txt" }

Write-Host "=== logcat (QuestCam) ==="
& $adb logcat -d -v time | Select-String -Pattern 'QuestCam|QuestCamRecorder|Exception|FATAL' |
    Select-Object -Last 70 | ForEach-Object { $_.Line }
