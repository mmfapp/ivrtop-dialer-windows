<#
.SYNOPSIS
  Builds the Microsoft Store package: artifacts\store\IVRTOP-Dialer-Store-<version>-<arch>.msix (UNSIGNED - the Store signs it).
.DESCRIPTION
  Uses the normal Package.appxmanifest, but with the Store identity from installer\store-identity.json
  (Partner Center > Product Identity), a Store-compatible version (Major.Minor.Build.0) and a dependency on the
  VC++ runtime framework package (the Store installs it automatically; pjproject / ivrtop_sip are built /MD).
  The sideload / App Installer manifest is not changed.
.EXAMPLE
  .\store-package.ps1 -Version 1.0.0 -Arch x64
.NOTES
  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page).
  Requires build-pjsip.ps1 to have run for the same architecture.
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')][string]$Arch = 'x64',
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version   # Store: no pre-release suffix
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_ROLL_FORWARD = 'Major'
# Keep the PC usable while building: below-normal priority (inherited by child processes) and at most 2 parallel nodes.
try { (Get-Process -Id $PID).PriorityClass = 'BelowNormal' } catch { }

function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Write-Host }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$archLower = $Arch.ToLower()
$rid = "win-$archLower"
$app = Join-Path $root 'src\IVRTOP.Dialer.App\IVRTOP.Dialer.App.csproj'
$outDir = Join-Path $root 'artifacts\store'
$work = Join-Path $root "artifacts\store\obj-$archLower"
New-Item -ItemType Directory -Force $outDir, $work | Out-Null

# ---- 1. Store manifest ----
$identity = Get-Content (Join-Path $root 'installer\store-identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($k in 'name', 'publisher', 'publisherDisplayName') { if (-not $identity.$k) { throw "store-identity.json: '$k' is missing" } }

$xml = New-Object System.Xml.XmlDocument
$xml.PreserveWhitespace = $true
$xml.Load((Join-Path $root 'src\IVRTOP.Dialer.App\Package.appxmanifest'))
$ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
$f = 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'
$ns.AddNamespace('f', $f)

$id = $xml.SelectSingleNode('/f:Package/f:Identity', $ns)
$id.SetAttribute('Name', $identity.name)
$id.SetAttribute('Publisher', $identity.publisher)
$id.SetAttribute('Version', "$Version.0")
$xml.SelectSingleNode('/f:Package/f:Properties/f:PublisherDisplayName', $ns).InnerText = $identity.publisherDisplayName

$deps = $xml.SelectSingleNode('/f:Package/f:Dependencies', $ns)
if (-not $deps.SelectSingleNode("f:PackageDependency[@Name='Microsoft.VCLibs.140.00.UWPDesktop']", $ns)) {
    $vc = $xml.CreateElement('PackageDependency', $f)
    $vc.SetAttribute('Name', 'Microsoft.VCLibs.140.00.UWPDesktop')
    $vc.SetAttribute('MinVersion', '14.0.33519.0')
    $vc.SetAttribute('Publisher', 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US')
    [void]$deps.AppendChild($vc)
}
$manifest = Join-Path $work 'Package.appxmanifest'
$settings = New-Object System.Xml.XmlWriterSettings
$settings.Encoding = New-Object System.Text.UTF8Encoding($false)
$w = [System.Xml.XmlWriter]::Create($manifest, $settings)
try { $xml.Save($w) } finally { $w.Dispose() }
Write-Host "Store manifest: $manifest ($($identity.name) $Version.0)"

# ---- 2. native engine (Release) ----
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
Invoke-Native $msbuild @((Join-Path $root 'src\IVRTOP.Dialer.Native\native\ivrtop_sip.vcxproj'), '/m:1', '/nr:false', '/v:minimal', '/p:Configuration=Release', "/p:Platform=$Arch", "/p:PjDir=$(Join-Path $root 'build\pjproject')")

# ---- 3. MSIX (unsigned; the Store re-signs it) ----
$pkgDir = Join-Path $work 'AppPackages'
Remove-Item $pkgDir -Recurse -Force -ErrorAction SilentlyContinue
Invoke-Native dotnet @('publish', $app, '-c', 'Release', '-r', $rid, "-p:Platform=$Arch", '-p:IvrPackaged=true',
    "-p:IvrAppxManifest=$manifest", '-p:AppxPackageSigningEnabled=false', "-p:AppxPackageDir=$pkgDir/", "-p:Version=$Version",
    '-p:IvrChannel=Production', '-m:2', '-nodeReuse:false', '-v', 'q')
$msix = Get-ChildItem $pkgDir -Recurse -Filter '*.msix' | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $msix) { throw 'No .msix produced' }
$dest = Join-Path $outDir "IVRTOP-Dialer-Store-$Version-$archLower.msix"
Copy-Item $msix.FullName $dest -Force
Write-Host "Store package: $dest"
Write-Host 'Upload it in Partner Center > Packages. Do NOT sign it.'
