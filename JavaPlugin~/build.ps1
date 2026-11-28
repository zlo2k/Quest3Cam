#Requires -Version 5.1
<#
.SYNOPSIS
    Compiles the QuestCam Android Java plugin and packages it as questcam.jar.

.DESCRIPTION
    Compiles every .java file under JavaPlugin~\src against the Android SDK platform jar
    at Java 8 language/bytecode level, then creates
        QuestCamera\Assets\Plugins\Android\questcam.jar
    containing only compiled classes (never sources).

    Exits with code 0 on success, non-zero on failure.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build.ps1 -SkipClean
#>
[CmdletBinding()]
param(
    # Keep the existing build\classes directory instead of recreating it.
    [switch]$SkipClean
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------------------
# Toolchain (Unity's bundled OpenJDK + Android SDK platform 34)
# ---------------------------------------------------------------------------------------
$JdkBin     = 'F:\Unity\hub\6000.3.19f1\Editor\Data\PlaybackEngines\AndroidPlayer\OpenJDK\bin'
$JavacExe   = Join-Path $JdkBin 'javac.exe'
$JarExe     = Join-Path $JdkBin 'jar.exe'
$AndroidJar = 'C:\Users\79282\AppData\Local\Android\Sdk\platforms\android-34\android.jar'

# ---------------------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------------------
$ScriptDir  = $PSScriptRoot
if ([string]::IsNullOrEmpty($ScriptDir)) {
    $ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
}
$SrcDir     = Join-Path $ScriptDir 'src'
$BuildDir   = Join-Path $ScriptDir 'build'
$ClassesDir = Join-Path $BuildDir 'classes'
$PluginDir  = Join-Path (Split-Path -Parent $ScriptDir) 'Assets\Plugins\Android'
$JarPath    = Join-Path $PluginDir 'questcam.jar'

function Stop-Build {
    param([string]$Message)
    Write-Host ''
    Write-Host "BUILD FAILED: $Message" -ForegroundColor Red
    exit 1
}

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

<#
    Runs a native tool and captures stdout and stderr losslessly into files, then replays
    them as normal build output. Start-Process is used (instead of "& tool 2> file")
    because PowerShell converts native stderr into ErrorRecords, which under
    $ErrorActionPreference = 'Stop' would abort the build for a mere javac "Note:".
    Success is decided only by the process exit code.
#>
function Invoke-Tool {
    param(
        [Parameter(Mandatory = $true)][string]$Exe,
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [Parameter(Mandatory = $true)][string]$OutLog,
        [Parameter(Mandatory = $true)][string]$ErrLog
    )
    foreach ($log in @($OutLog, $ErrLog)) {
        if (Test-Path -LiteralPath $log) {
            Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue
        }
    }
    $quoted = @($Arguments | ForEach-Object {
        if ($_ -match '\s') { '"{0}"' -f $_ } else { $_ }
    })
    $process = Start-Process -FilePath $Exe -ArgumentList $quoted -Wait -NoNewWindow -PassThru `
        -RedirectStandardOutput $OutLog -RedirectStandardError $ErrLog
    $lines = @()
    foreach ($log in @($OutLog, $ErrLog)) {
        if (Test-Path -LiteralPath $log) {
            $lines += @(Get-Content -LiteralPath $log)
        }
    }
    $lines = @($lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    foreach ($line in $lines) {
        Write-Host "    $line" -ForegroundColor DarkGray
    }
    return [pscustomobject]@{ ExitCode = $process.ExitCode; Lines = $lines }
}

Write-Host 'QuestCam Java plugin build' -ForegroundColor White
Write-Host "    javac      : $JavacExe"
Write-Host "    android.jar: $AndroidJar"
Write-Host "    sources    : $SrcDir"
Write-Host "    output jar : $JarPath"
Write-Host ''

# ---------------------------------------------------------------------------------------
# Preflight
# ---------------------------------------------------------------------------------------
Write-Step 'Checking toolchain'
if (-not (Test-Path -LiteralPath $JavacExe))   { Stop-Build "javac not found: $JavacExe" }
if (-not (Test-Path -LiteralPath $JarExe))     { Stop-Build "jar not found: $JarExe" }
if (-not (Test-Path -LiteralPath $AndroidJar)) { Stop-Build "android.jar not found: $AndroidJar" }
if (-not (Test-Path -LiteralPath $SrcDir))     { Stop-Build "source directory not found: $SrcDir" }

$tempDir = [System.IO.Path]::GetTempPath()
$versionCheck = Invoke-Tool -Exe $JavacExe -Arguments @('-version') `
    -OutLog (Join-Path $tempDir 'questcam-javac-version.out') `
    -ErrLog (Join-Path $tempDir 'questcam-javac-version.err')
if ($versionCheck.ExitCode -ne 0) {
    Stop-Build "javac -version failed with code $($versionCheck.ExitCode)"
}

# ---------------------------------------------------------------------------------------
# Gather sources
# ---------------------------------------------------------------------------------------
Write-Step 'Collecting sources'
$sources = @(Get-ChildItem -LiteralPath $SrcDir -Recurse -Filter '*.java' -File |
    Sort-Object FullName |
    ForEach-Object { $_.FullName })
if ($sources.Count -eq 0) {
    Stop-Build "no .java files under $SrcDir"
}
foreach ($source in $sources) {
    Write-Host "    $source"
}

# ---------------------------------------------------------------------------------------
# Clean
# ---------------------------------------------------------------------------------------
if (-not $SkipClean) {
    Write-Step 'Cleaning build directory'
    if (Test-Path -LiteralPath $ClassesDir) {
        Remove-Item -LiteralPath $ClassesDir -Recurse -Force
    }
}
New-Item -ItemType Directory -Force -Path $ClassesDir | Out-Null
New-Item -ItemType Directory -Force -Path $PluginDir  | Out-Null
if (Test-Path -LiteralPath $JarPath) {
    Remove-Item -LiteralPath $JarPath -Force
}

# ---------------------------------------------------------------------------------------
# Compile (Java 8 language level against android.jar)
# ---------------------------------------------------------------------------------------
Write-Step 'Compiling'
$javacArgs = @(
    '-source', '8',
    '-target', '8',
    '-encoding', 'UTF-8',
    '-Xlint:-options',
    '-nowarn',
    '-d', $ClassesDir,
    '-classpath', $AndroidJar
) + $sources

$compile = Invoke-Tool -Exe $JavacExe -Arguments $javacArgs `
    -OutLog (Join-Path $BuildDir 'javac.out.log') `
    -ErrLog (Join-Path $BuildDir 'javac.err.log')
if ($compile.ExitCode -ne 0) {
    Stop-Build "javac exited with code $($compile.ExitCode)"
}

$classFiles = @(Get-ChildItem -LiteralPath $ClassesDir -Recurse -Filter '*.class' -File)
if ($classFiles.Count -eq 0) {
    Stop-Build 'javac produced no class files'
}
Write-Host "    $($classFiles.Count) class file(s) compiled"

# ---------------------------------------------------------------------------------------
# Package
# ---------------------------------------------------------------------------------------
Write-Step 'Packaging jar'
$pack = Invoke-Tool -Exe $JarExe -Arguments @('cf', $JarPath, '-C', $ClassesDir, '.') `
    -OutLog (Join-Path $BuildDir 'jar-cf.out.log') `
    -ErrLog (Join-Path $BuildDir 'jar-cf.err.log')
if ($pack.ExitCode -ne 0) {
    Stop-Build "jar exited with code $($pack.ExitCode)"
}
if (-not (Test-Path -LiteralPath $JarPath)) {
    Stop-Build "jar was not created: $JarPath"
}

# ---------------------------------------------------------------------------------------
# Verify jar contents (classes only, no sources)
# ---------------------------------------------------------------------------------------
Write-Step 'Verifying jar'
$list = Invoke-Tool -Exe $JarExe -Arguments @('tf', $JarPath) `
    -OutLog (Join-Path $BuildDir 'jar-tf.out.log') `
    -ErrLog (Join-Path $BuildDir 'jar-tf.err.log')
if ($list.ExitCode -ne 0) {
    Stop-Build "could not list jar contents (jar tf exited $($list.ExitCode))"
}

$entries       = @($list.Lines)
$classEntries  = @($entries | Where-Object { $_ -like '*.class' })
$javaEntries   = @($entries | Where-Object { $_ -like '*.java' })
if ($classEntries.Count -eq 0) {
    Stop-Build 'jar contains no .class entries'
}
if ($javaEntries.Count -gt 0) {
    Stop-Build ("jar contains .java sources: " + ($javaEntries -join ', '))
}
foreach ($expected in @('com/questcam/Mp4Recorder.class', 'com/questcam/MediaStoreHelper.class')) {
    if ($classEntries -notcontains $expected) {
        Stop-Build "jar is missing $expected"
    }
}

$sizeBytes = (Get-Item -LiteralPath $JarPath).Length
if ($sizeBytes -lt 2048) {
    Stop-Build "jar looks too small ($sizeBytes bytes)"
}

# ---------------------------------------------------------------------------------------
# Done
# ---------------------------------------------------------------------------------------
Write-Host ''
Write-Host 'BUILD SUCCEEDED' -ForegroundColor Green
Write-Host ("  {0}" -f $JarPath) -ForegroundColor Green
Write-Host ("  size: {0} bytes ({1:N1} KB)" -f $sizeBytes, ($sizeBytes / 1KB)) -ForegroundColor Green
Write-Host ("  class entries: {0}" -f $classEntries.Count) -ForegroundColor Green
exit 0
