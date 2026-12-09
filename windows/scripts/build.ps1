<#
.SYNOPSIS
  Full local/CI build: pjproject -> ivrtop_sip.dll -> .NET solution -> tests.
.EXAMPLE
  ./build.ps1 -Arch x64 -Configuration Release
  ./build.ps1 -Arch ARM64 -SkipNative     # managed only (engine DLL already built)
.NOTES
  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page).
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')][string]$Arch = 'x64',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateSet('Debug', 'Beta', 'Production')][string]$Channel = 'Debug',
    [switch]$SkipNative,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Write-Host }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1

if (-not $SkipNative) {
    $pjOut = Join-Path $root "build\pjproject\out\$Arch\lib\pjproject.lib"
    if (-not (Test-Path $pjOut)) { & (Join-Path $PSScriptRoot 'build-pjsip.ps1') -Arch $Arch }
    . (Join-Path $PSScriptRoot 'vc-toolset.ps1')
    $toolset = Get-VcToolset $msbuild $Arch
    Invoke-Native $msbuild @((Join-Path $root 'src\IVRTOP.Dialer.Native\native\ivrtop_sip.vcxproj'), '/m', '/v:minimal', "/p:Configuration=$Configuration", "/p:Platform=$Arch", "/p:PlatformToolset=$toolset", "/p:PjDir=$(Join-Path $root 'build\pjproject')")
}

# The managed projects only: the dotnet CLI cannot build ivrtop_sip.vcxproj (MSB4278); MSBuild built it above.
$managed = Join-Path $root 'IVRTOP.Dialer.Managed.slnf'
Invoke-Native dotnet @('restore', $managed, "-p:Platform=$Arch")
Invoke-Native dotnet @('build', $managed, '-c', $Configuration, "-p:Platform=$Arch", "-p:IvrChannel=$Channel", '--no-restore', '-v', 'q')

if (-not $SkipTests -and $Arch -eq 'x64') {
    Invoke-Native dotnet @('test', (Join-Path $root 'tests\IVRTOP.Dialer.Tests\IVRTOP.Dialer.Tests.csproj'), '-c', $Configuration, "-p:Platform=$Arch", '--no-build', '--logger', 'trx;LogFileName=tests.trx')
}
Write-Host "Build OK ($Arch, $Configuration, channel $Channel)"
