#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Dev,
    [switch]$NoRestore,
    [switch]$Clean,
    [switch]$NoPackage,
    [switch]$Test,
    [switch]$Help
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$project = Join-Path $root 'LargeScreenClockRevived.csproj'
$testProject = Join-Path $root 'tests\LargeScreenClockRevived.Tests\LargeScreenClockRevived.Tests.csproj'

function Write-Step([string]$Text) {
    Write-Host "`n==> $Text" -ForegroundColor Cyan
}

function Stop-Build([string]$Text, [int]$Code = 1) {
    Write-Host "ERROR: $Text" -ForegroundColor Red
    exit $Code
}

function Resolve-DotNet {
    $candidates = @()
    if ($env:DOTNET_ROOT) { $candidates += Join-Path $env:DOTNET_ROOT 'dotnet.exe' }
    $userRoot = [Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'User')
    if ($userRoot) { $candidates += Join-Path $userRoot 'dotnet.exe' }
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($command) { $candidates += $command.Source }
    $scoop = Get-Command scoop -ErrorAction SilentlyContinue
    if ($scoop) {
        $scoopRoot = Split-Path (Split-Path $scoop.Source -Parent) -Parent
        $candidates += Get-ChildItem (Join-Path $scoopRoot 'apps\dotnet-sdk*\current\dotnet.exe') -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty FullName
    }

    $best = $null
    foreach ($candidate in $candidates | Select-Object -Unique) {
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -ne 0) { continue }
        foreach ($line in $sdks) {
            if ($line -notmatch '^(\d+\.\d+\.\d+)\s+\[(.+)\]$') { continue }
            $version = [version]$Matches[1]
            if ($version.Major -lt 8) { continue }
            $sdkPath = Join-Path $Matches[2] $Matches[1]
            if (-not (Test-Path (Join-Path $sdkPath 'Sdks\Microsoft.NET.Sdk'))) { continue }
            if (-not $best -or $version -gt $best.Version) {
                $best = [pscustomobject]@{ Exe = $candidate; SdkPath = $sdkPath; Version = $version }
            }
        }
    }

    if ($best) { return $best }
    Stop-Build '.NET SDK 8.0+ not found. Set DOTNET_ROOT or install the SDK.'
}

function Resolve-SevenZip {
    foreach ($name in @('7z', '7za')) {
        $command = Get-Command $name -ErrorAction SilentlyContinue
        if ($command) { return $command.Source }
    }
    return $null
}

function Test-DotNetRuntime([string]$DotNetRoot, [int]$MajorVersion) {
    $runtimeDir = Join-Path $DotNetRoot 'shared\Microsoft.NETCore.App'
    if (-not (Test-Path -LiteralPath $runtimeDir)) { return $false }
    return [bool](Get-ChildItem -LiteralPath $runtimeDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "^$MajorVersion\." })
}

function Read-ProjectValue([string]$Tag, [string]$Fallback) {
    $text = Get-Content -Raw -LiteralPath $project
    $match = [regex]::Match($text, "<$Tag>\s*([^<]+)\s*</$Tag>")
    if ($match.Success) { return $match.Groups[1].Value.Trim() }
    return $Fallback
}

function Read-ManifestVersion([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    foreach ($line in Get-Content -LiteralPath $Path) {
        if ($line -match '^\s*version\s*:\s*(.+?)\s*$') { return $Matches[1].Trim('"', "'") }
    }
    return $null
}

if ($Help) {
    @'
Usage: powershell -File ./build.ps1 [options]

  -Configuration <Debug|Release>  Build configuration. Default: Release.
  -Dev                            Use the incremental five-part development version.
  -NoRestore                      Skip restore and build with existing assets.
  -Clean                          Clean the selected configuration first.
  -NoPackage                      Build the DLL only; skip CIPX packaging.
  -Test                           Run the test suite after building.
  -Help                           Show this help.
'@ | Write-Host
    exit 0
}

if (-not (Test-Path -LiteralPath $project)) { Stop-Build "Project not found: $project" }
if ($Test -and -not (Test-Path -LiteralPath $testProject)) {
    Stop-Build "Test project not found: $testProject"
}

$sdk = Resolve-DotNet
$dotnet = $sdk.Exe
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:MSBuildSDKsPath = Join-Path $sdk.SdkPath 'Sdks'
$assembly = Read-ProjectValue 'AssemblyName' 'LargeScreenClockRevived'
$tfm = Read-ProjectValue 'TargetFramework' 'net8.0-windows'
if (-not $env:DOTNET_CLI_HOME) {
    $env:DOTNET_CLI_HOME = Join-Path ([IO.Path]::GetTempPath()) 'LargeScreenClockRevived-dotnet'
    New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null
}
if (-not $env:NUGET_PACKAGES) {
    $userHome = $env:USERPROFILE
    if (-not $userHome) { $userHome = [Environment]::GetFolderPath('UserProfile') }
    if ($userHome) { $env:NUGET_PACKAGES = Join-Path $userHome '.nuget\packages' }
}
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

function New-CipxPackage([string]$OutputDir) {
    $packageDir = Join-Path $root 'cipx'
    $package = Join-Path $packageDir "$assembly.cipx"
    $stage = Join-Path $packageDir '.stage'

    if (Test-Path -LiteralPath $packageDir) {
        Remove-Item -LiteralPath $packageDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    try {
        Get-ChildItem -LiteralPath $OutputDir -Filter '*.dll' -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $stage
        }
        Copy-Item -LiteralPath (Join-Path $OutputDir 'manifest.yml') -Destination $stage
        Copy-Item -LiteralPath (Join-Path $root 'docs/USER_README.md') -Destination (Join-Path $stage 'README.md')
        Copy-Item -LiteralPath (Join-Path $root 'icon.png') -Destination $stage

        # 当前版本的发布说明随包分发，缺失时只警告不阻断打包。
        $packageVersion = Read-ManifestVersion (Join-Path $OutputDir 'manifest.yml')
        $releaseNotes = Join-Path $root "docs/release-notes/$packageVersion.md"
        if (Test-Path -LiteralPath $releaseNotes) {
            Copy-Item -LiteralPath $releaseNotes -Destination (Join-Path $stage 'RELEASE_NOTES.md')
        }
        else {
            Write-Warning "缺少 $releaseNotes，CIPX 将不包含 RELEASE_NOTES.md。"
        }

        $sevenZip = Resolve-SevenZip
        if ($sevenZip) {
            Push-Location $stage
            try {
                & $sevenZip a -tzip -mx=9 -mfb=258 -mpass=15 -bd -y $package '.' *> $null
                if ($LASTEXITCODE -ne 0) { Stop-Build '7-Zip packaging failed.' $LASTEXITCODE }
            }
            finally { Pop-Location }
        }
        else {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::CreateFromDirectory(
                $stage, $package, [IO.Compression.CompressionLevel]::Optimal, $false)
        }
    }
    finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }

    $md5 = [Security.Cryptography.MD5]::Create()
    try {
        $hash = -join ($md5.ComputeHash([IO.File]::ReadAllBytes($package)) |
            ForEach-Object { $_.ToString('X2') })
    }
    finally {
        $md5.Dispose()
    }
    $json = '{"' + [IO.Path]::GetFileName($package) + '":"' + $hash + '"}'
    $summary = "`n<!-- CLASSISLAND_PKG_MD5 $json -->`r`n"
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllText((Join-Path $packageDir 'checksums.md'), $summary, $utf8)
    return $package
}

$mutex = [Threading.Mutex]::new($false, 'Local\LargeScreenClockRevived-build')
$mutexHeld = $false
try {
    $mutexHeld = $mutex.WaitOne([TimeSpan]::FromMinutes(10))
    if (-not $mutexHeld) { Stop-Build 'Timed out waiting for another build to finish.' }

    if ($Clean) {
        Write-Step "Clean $Configuration"
        & $dotnet clean $project -c $Configuration -v:minimal
        if ($LASTEXITCODE -ne 0) { Stop-Build 'dotnet clean failed.' $LASTEXITCODE }
    }

    if (-not $NoRestore) {
        Write-Step 'Restore'
        $restoreProject = if ($Test) { $testProject } else { $project }
        & $dotnet restore $restoreProject -v:minimal
        if ($LASTEXITCODE -ne 0) { Stop-Build 'dotnet restore failed.' $LASTEXITCODE }
    }

    Write-Step "Build $Configuration"
    $buildArgs = @('build', $project, '-c', $Configuration, '--no-restore', '-v:minimal',
        '-p:UsedAvaloniaProducts=', '-p:CreateCipx=false')
    if (-not $Dev) { $buildArgs += '-p:DevBuild=0' }
    & $dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { Stop-Build 'dotnet build failed.' $LASTEXITCODE }

   if ($Test) {
       Write-Step "Test $Configuration"
       $testArgs = @('test', $testProject, '-c', $Configuration, '--no-restore', '-v:minimal',
           '-p:UsedAvaloniaProducts=', '-p:CreateCipx=false')
       if (-not $Dev) { $testArgs += '-p:DevBuild=0' }
        # 火绒等按进程路径信任的安全软件会拦截 testhost 写 %TEMP%，
        # 把 TEMP/TMP 指向仓库内目录绕过，避免 27 项测试批量 UnauthorizedAccessException。
        $testTemp = Join-Path $root '.testtmp'
        New-Item -ItemType Directory -Force -Path $testTemp | Out-Null
        $testRunSettings = Join-Path $testTemp 'dotnet-test.runsettings'
        Set-Content -LiteralPath $testRunSettings -Encoding UTF8 -Value @"
<?xml version="1.0" encoding="utf-8"?>
<RunSettings>
  <RunConfiguration>
    <EnvironmentVariables>
      <TEMP>$testTemp</TEMP>
      <TMP>$testTemp</TMP>
    </EnvironmentVariables>
  </RunConfiguration>
</RunSettings>
"@
        $testArgs += @('--settings', $testRunSettings)
       $sdkRoot = Split-Path -Parent $dotnet
        $rollForwardApplied = -not (Test-DotNetRuntime $sdkRoot 8)
        $previousRollForward = $env:DOTNET_ROLL_FORWARD
        try {
            if ($rollForwardApplied) { $env:DOTNET_ROLL_FORWARD = 'Major' }
            & $dotnet @testArgs
            $testExitCode = $LASTEXITCODE
        }
        finally {
            if ($rollForwardApplied) {
                if ($null -eq $previousRollForward) {
                    Remove-Item Env:DOTNET_ROLL_FORWARD -ErrorAction SilentlyContinue
                }
                else {
                    $env:DOTNET_ROLL_FORWARD = $previousRollForward
                }
            }
        }
        if ($testExitCode -ne 0) { Stop-Build 'dotnet test failed.' $testExitCode }
    }
}
finally {
    if ($mutexHeld) { try { $mutex.ReleaseMutex() } catch { } }
    $mutex.Dispose()
}

$outDir = Join-Path $root "bin/$Configuration/$tfm"
$dll = Join-Path $outDir "$assembly.dll"
$manifest = Join-Path $outDir 'manifest.yml'
$version = Read-ManifestVersion $manifest
$package = $null
if (-not $NoPackage) {
    Write-Step 'Package'
    $package = New-CipxPackage $outDir
}

Write-Host "`nBuild succeeded." -ForegroundColor Green
Write-Host "  DLL      : $dll"
Write-Host "  Manifest : $manifest"
if ($version) { Write-Host "  Version  : $version" }
if ($package) {
    $bytes = (Get-Item -LiteralPath $package).Length
    Write-Host ("  Package  : {0} ({1:N0} bytes, {2:N1} KB)" -f $package, $bytes, ($bytes / 1KB))
}
