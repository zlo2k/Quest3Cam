param(
    [switch]$SkipInstall,
    [string]$Command = ''
)

$ErrorActionPreference = 'Stop'
$adb = "$env:ANDROID_HOME\platform-tools\adb.exe"
$package = 'com.questcam.app'
$activity = "$package/com.unity3d.player.UnityPlayerGameActivity"
$apk = 'F:\work\unity\QuestCamera\Builds\QuestCam.apk'

if ((& $adb devices | Select-String 'device$' | Measure-Object).Count -eq 0) { throw "No adb device connected" }

if (-not $SkipInstall) {
    Write-Host "Installing $apk ..."
    & $adb install -r $apk | Select-Object -Last 1
}

& $adb shell pm grant $package horizonos.permission.HEADSET_CAMERA 2>&1 | Out-Null
& $adb shell pm grant $package android.permission.RECORD_AUDIO 2>&1 | Out-Null
& $adb shell am force-stop $package | Out-Null

if ($Command) {
    & $adb shell am start -n $activity --es qc_cmd $Command
} else {
    & $adb shell am start -n $activity
}

Write-Host ""
Write-Host "QuestCam запущен. Наденьте шлем."
Write-Host "Управление: луч + курок; A — снять/старт-стоп; B — назад; X — раскладка; Y — галерея; Menu — панель перед собой."
