param(
    [Parameter(Mandatory=$true)][string]$AndroidSdkDirectory,
    [Parameter(Mandatory=$true)][string]$JavaSdkDirectory,
    [string]$DotnetPath = 'dotnet',
    [string]$AppVersion,
    [int]$VersionCode = 0,
    [switch]$DisableBackupBatching
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path -LiteralPath (Join-Path $AndroidSdkDirectory 'platform-tools/adb.exe'))) {
    throw 'Android SDK 缺少 platform-tools/adb.exe'
}
if (-not (Test-Path -LiteralPath (Join-Path $JavaSdkDirectory 'bin/javac.exe'))) {
    throw 'JDK 缺少 bin/javac.exe'
}
# Use an ASCII path for Android resource packaging, without moving the project.
$substExe = Join-Path $env:SystemRoot 'System32/subst.exe'
$drive = $null
foreach ($letter in [char[]]'ZYXWVUTSRQPONMLKJIHGF') {
    if (-not (Test-Path ("${letter}:\"))) { $drive = "${letter}:"; break }
}
if (-not $drive) { throw '没有可用临时盘符' }
& $substExe $drive $projectRoot
if ($LASTEXITCODE -ne 0) { throw '创建临时构建盘符失败' }
Push-Location "$drive\"
try {
    $buildArgs = @('build', 'src/PhotoTime.App/PhotoTime.App.csproj', '-f', 'net10.0-android', '-c', 'Debug',
        "-p:AndroidSdkDirectory=$AndroidSdkDirectory", "-p:JavaSdkDirectory=$JavaSdkDirectory",
        '-p:AndroidUseSharedRuntime=false', '-p:EmbedAssembliesIntoApk=true',
        "-p:PhotoTimeBackupBatching=$((!$DisableBackupBatching).ToString().ToLowerInvariant())")
    if ($AppVersion) { $buildArgs += "-p:ApplicationDisplayVersion=$AppVersion" }
    if ($VersionCode -gt 0) { $buildArgs += "-p:ApplicationVersion=$VersionCode" }
    & $DotnetPath @buildArgs
    if ($LASTEXITCODE -ne 0) { throw 'Android 构建失败' }
    $apk = Join-Path $projectRoot 'src/PhotoTime.App/bin/Debug/net10.0-android/com.phototime.app-Signed.apk'
    if (-not (Test-Path -LiteralPath $apk)) { throw '未找到签名 APK' }
    $output = Join-Path $projectRoot 'artifacts/android'
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item -LiteralPath $apk -Destination (Join-Path $output 'PhotoTime-debug.apk') -Force
    Get-Item -LiteralPath (Join-Path $output 'PhotoTime-debug.apk') | Select-Object FullName, Length
} finally { Pop-Location; & $substExe $drive /D }
