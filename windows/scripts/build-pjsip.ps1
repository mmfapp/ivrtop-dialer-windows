<#
.SYNOPSIS
  Fetches and builds pjproject (+ libopus) for x64 / ARM64 and lays out headers + libraries
  per architecture for ivrtop_sip.vcxproj.

.EXAMPLE
  ./build-pjsip.ps1 -Arch x64
  ./build-pjsip.ps1 -Arch ARM64 -PjVersion 2.15.1

.NOTES
  Requires: Visual Studio 2022 / Build Tools (C++ workload; ARM64 build tools for ARM64), git, CMake, Windows SDK.
  pjproject license: GPLv2 or commercial (Teluu). See windows/docs/LICENSING.md before distributing.
  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page).
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')][string]$Arch = 'x64',
    [string]$PjVersion = '2.15.1',
    [string]$OpusVersion = 'v1.5.2',
    [string]$WorkDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $WorkDir) { $WorkDir = Join-Path $PSScriptRoot '..\build' }   # $PSScriptRoot is empty in param defaults on PS 5.1 -File
$WorkDir = [System.IO.Path]::GetFullPath($WorkDir)
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null

# Native tools (git, cmake, msbuild) write progress to stderr. Under Windows PowerShell 5.1 with
# ErrorActionPreference=Stop that would abort the script, so run them here and judge by exit code only.
function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Write-Host }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'MSBuild with C++ tools not found (install VS 2022 / Build Tools with the C++ workload).' }
. (Join-Path $PSScriptRoot 'vc-toolset.ps1')
$toolset = Get-VcToolset $msbuild $Arch

# ---- libopus (BSD-3) ----
$opusDir = Join-Path $WorkDir 'opus'
if (-not (Test-Path (Join-Path $opusDir 'CMakeLists.txt'))) {
    Remove-Item $opusDir -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Native git @('clone', '--depth', '1', '--branch', $OpusVersion, 'https://github.com/xiph/opus.git', $opusDir)
}
$opusBuild = Join-Path $opusDir "build-$Arch"
Invoke-Native cmake @('-S', $opusDir, '-B', $opusBuild, '-A', $Arch, '-DOPUS_BUILD_SHARED_LIBRARY=OFF', '-DOPUS_BUILD_TESTING=OFF', '-DOPUS_BUILD_PROGRAMS=OFF', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded', '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW')
Invoke-Native cmake @('--build', $opusBuild, '--config', 'Release')
$opusLib = Get-ChildItem $opusBuild -Recurse -Filter 'opus.lib' | Select-Object -First 1
if (-not $opusLib) { throw 'opus.lib not produced' }

# ---- pjproject ----
$pjDir = Join-Path $WorkDir 'pjproject'
if (-not (Test-Path (Join-Path $pjDir 'pjproject-vs14.sln'))) {
    Remove-Item $pjDir -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Native git @('clone', '--depth', '1', '--branch', $PjVersion, 'https://github.com/pjsip/pjproject.git', $pjDir)
}
Copy-Item (Join-Path $PSScriptRoot '..\src\IVRTOP.Dialer.Native\native\config_site.h') (Join-Path $pjDir 'pjlib\include\pj\config_site.h') -Force

# pjmedia's opus codec does #include <opus/opus.h>. VC projects ignore %INCLUDE%, so place the
# headers inside pjmedia's own include directory (which every pjmedia project already uses).
$opusInc = Join-Path $pjDir 'pjmedia\include\opus'
New-Item -ItemType Directory -Force $opusInc | Out-Null
Copy-Item (Join-Path $opusDir 'include\*.h') $opusInc -Force

# Build only the aggregate library target (all pj* libs + bundled third-party). The sample/test
# executables are skipped: pjmedia's opus.c requests "libopus.a" via #pragma comment(lib), which only
# our own DLL link resolves (see the copy below).
$sln = Join-Path $pjDir 'pjproject-vs14.sln'
Invoke-Native $msbuild @($sln, '/m', '/v:minimal', '/t:libpjproject', '/p:Configuration=Release', "/p:Platform=$Arch", "/p:PlatformToolset=$toolset", '/p:WindowsTargetPlatformVersion=10.0')

# ---- layout: out/<Arch>/include + lib ----
$out = Join-Path $pjDir "out\$Arch"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path "$out\include", "$out\lib" | Out-Null
foreach ($m in 'pjlib', 'pjlib-util', 'pjnath', 'pjmedia', 'pjsip') {
    Copy-Item "$pjDir\$m\include\*" "$out\include" -Recurse -Force
}
$aggregate = Get-ChildItem (Join-Path $pjDir 'lib') -Filter 'libpjproject-*-Release.lib' | Select-Object -First 1
if (-not $aggregate) { throw 'libpjproject release library not found' }
Copy-Item $aggregate.FullName "$out\lib\pjproject.lib" -Force
Copy-Item $opusLib.FullName "$out\lib\opus.lib" -Force
Copy-Item $opusLib.FullName "$out\lib\libopus.a" -Force   # name requested by pjmedia's #pragma comment(lib)
Write-Host "pjproject $PjVersion for $Arch ready at $out"
