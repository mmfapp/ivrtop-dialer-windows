<#
.SYNOPSIS
  Produces distributables for one architecture:
    IVRTOP-Dialer-Setup-<arch>.exe   (Velopack: per-user install, no admin, delta auto-updates)
    IVRTOP-Dialer-<arch>.msix        (MSIX: enterprise deployment / App Installer / Store)
    SHA256SUMS.txt + Velopack feed in artifacts/feed/<channel>
.NOTES
  Signing: provide either
    - Azure Trusted Signing:  $env:AZURE_TRUSTED_SIGNING_METADATA (path to metadata.json) + $env:AZURE_TRUSTED_SIGNING_DLIB, or
    - PFX:                    $env:SIGN_PFX_PATH + $env:SIGN_PFX_PASSWORD
  Without signing material the script builds UNSIGNED artifacts (never for Production).
  Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
  The Hebrew installer title is read from installer/pack-title.txt (UTF-8).
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')][string]$Arch = 'x64',
    [Parameter(Mandatory)][string]$Version,          # e.g. 1.2.0 or 1.3.0-beta.2
    [ValidateSet('stable', 'beta')][string]$Channel = 'stable',
    [string]$OutDir = '',
    [switch]$SkipMsix
)
$ErrorActionPreference = 'Stop'
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot '..\artifacts' }   # $PSScriptRoot is empty in param defaults on PS 5.1 -File
$env:DOTNET_ROLL_FORWARD = 'Major'   # vpk 0.0.1298 targets .NET 9; let it run on the installed .NET 10

function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Write-Host }
    finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$archLower = $Arch.ToLower()
$rid = "win-$archLower"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$publish = Join-Path $root "publish\$rid"
$app = Join-Path $root 'src\IVRTOP.Dialer.App\IVRTOP.Dialer.App.csproj'
$ivrChannel = if ($Channel -eq 'beta') { 'Beta' } else { 'Production' }
$title = (Get-Content (Join-Path $root 'installer\pack-title.txt') -Encoding UTF8 -Raw).Trim()

$signTool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
$canSign = ($env:AZURE_TRUSTED_SIGNING_METADATA -or $env:SIGN_PFX_PATH) -and $signTool
if (-not $canSign) {
    if ($ivrChannel -eq 'Production') { throw 'Refusing to build an unsigned Production release.' }
    Write-Warning 'No signing material: artifacts will be UNSIGNED (test only).'
}

function Invoke-Sign([string[]]$files) {
    if (-not $canSign) { return }
    foreach ($f in $files) {
        if ($env:AZURE_TRUSTED_SIGNING_METADATA) {
            Invoke-Native $signTool.FullName @('sign', '/v', '/fd', 'SHA256', '/tr', 'http://timestamp.acs.microsoft.com', '/td', 'SHA256', '/dlib', $env:AZURE_TRUSTED_SIGNING_DLIB, '/dmdf', $env:AZURE_TRUSTED_SIGNING_METADATA, $f)
        } else {
            Invoke-Native $signTool.FullName @('sign', '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256', '/f', $env:SIGN_PFX_PATH, '/p', $env:SIGN_PFX_PASSWORD, $f)
        }
    }
}

# ---- 1. native engine (Release) ----
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$msbuild = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
Invoke-Native $msbuild @((Join-Path $root 'src\IVRTOP.Dialer.Native\native\ivrtop_sip.vcxproj'), '/m', '/v:minimal', '/p:Configuration=Release', "/p:Platform=$Arch", "/p:PjDir=$(Join-Path $root 'build\pjproject')")

# ---- 2. publish (self-contained .NET + Windows App SDK) ----
Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
Invoke-Native dotnet @('publish', $app, '-c', 'Release', '-r', $rid, "-p:Platform=$Arch", "-p:IvrChannel=$ivrChannel", "-p:Version=$Version", '-o', $publish, '-v', 'q')
if (-not (Test-Path (Join-Path $publish 'ivrtop_sip.dll'))) { throw 'ivrtop_sip.dll missing from publish output' }
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $publish -Force
# The app is GPL-3.0-or-later: the license text must ship with every binary distribution.
Copy-Item (Join-Path $root '..\LICENSE') (Join-Path $publish 'LICENSE.txt') -Force

# VC++ runtime app-local (pjproject / ivrtop_sip are built /MD). Redistributable per the Visual Studio license.
$crt = Get-ChildItem "$vsInstall\VC\Redist\MSVC\*\$archLower\Microsoft.VC143.CRT" -Directory | Sort-Object FullName | Select-Object -Last 1
if (-not $crt) { throw 'VC++ redist folder not found' }
Copy-Item "$($crt.FullName)\*.dll" $publish -Force
Invoke-Sign @((Join-Path $publish 'IVRTOP.Dialer.exe'), (Join-Path $publish 'ivrtop_sip.dll'))

# ---- 3. Velopack EXE installer + update feed ----
Invoke-Native dotnet @('tool', 'update', '-g', 'vpk', '--version', '0.0.1298')   # keep in sync with the Velopack NuGet version
$vpk = Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe'
$vpkChannel = "win-$archLower-$Channel"
$feedDir = Join-Path $OutDir "feed\$Channel"
$packArgs = @('pack', '--packId', 'IVRTOP.Dialer', '--packVersion', $Version, '--packDir', $publish, '--mainExe', 'IVRTOP.Dialer.exe',
    '--packTitle', $title, '--packAuthors', 'Ahavat Israel', '--icon', (Join-Path $root 'src\IVRTOP.Dialer.App\Assets\AppIcon.ico'),
    '--channel', $vpkChannel, '--outputDir', $feedDir)
if ($canSign -and $env:SIGN_PFX_PATH) { $packArgs += @('--signParams', "/fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f `"$env:SIGN_PFX_PATH`" /p $env:SIGN_PFX_PASSWORD") }
if ($canSign -and $env:AZURE_TRUSTED_SIGNING_METADATA) { $packArgs += @('--azureTrustedSignFile', $env:AZURE_TRUSTED_SIGNING_METADATA) }
Invoke-Native $vpk $packArgs
$setup = Get-ChildItem $feedDir -Filter "*$vpkChannel*Setup.exe" | Select-Object -First 1
if (-not $setup) { throw 'Velopack Setup.exe not produced' }
Copy-Item $setup.FullName (Join-Path $OutDir "IVRTOP-Dialer-Setup-$archLower.exe") -Force

# ---- 4. MSIX (optional) ----
if (-not $SkipMsix) {
    try {
        Invoke-Native dotnet @('publish', $app, '-c', 'Release', '-r', $rid, "-p:Platform=$Arch", '-p:IvrPackaged=true', '-p:GenerateAppxPackageOnBuild=true',
            "-p:AppxPackageDir=$(Join-Path $OutDir 'msix')\", "-p:Version=$Version", "-p:IvrChannel=$ivrChannel", '-v', 'q')
        $msix = Get-ChildItem (Join-Path $OutDir 'msix') -Recurse -Filter '*.msix' | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($msix) {
            $dest = Join-Path $OutDir "IVRTOP-Dialer-$archLower.msix"
            Copy-Item $msix.FullName $dest -Force
            Invoke-Sign @($dest)
        }
    }
    catch { Write-Warning "MSIX packaging failed (EXE installer is still valid): $($_.Exception.Message)" }
}

# ---- 5. checksums ----
$sums = Join-Path $OutDir 'SHA256SUMS.txt'
Remove-Item $sums -ErrorAction SilentlyContinue
Get-ChildItem $OutDir -File | Where-Object { $_.Extension -in '.exe', '.msix' } |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } |
    Set-Content $sums -Encoding ascii
Write-Host "Release artifacts in $OutDir"
