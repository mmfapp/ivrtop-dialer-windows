<#
.SYNOPSIS
  Picks the MSVC platform toolset for an architecture (dot-sourced by build-pjsip.ps1 and build.ps1).
.DESCRIPTION
  v143 (Visual Studio 2022) when it is installed for that architecture, else the newest installed toolset.
  A toolset is installed for an architecture when MSBuild has its Platforms\<Arch>\PlatformToolsets\<toolset>
  folder; without it MSBuild stops with MSB8020 (as on the GitHub windows-2025 runner: Visual Studio 2026
  with v143 for x64 only). pjproject and ivrtop_sip.dll get the same toolset.
  Keep this file ASCII-only (Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page).
#>
function Get-VcToolset([string]$MsBuild, [string]$Arch) {
    $vsRoot = $MsBuild -replace '\\MSBuild\\.*$', ''
    $vcRoot = Join-Path $vsRoot 'MSBuild\Microsoft\VC'
    $found = @(Get-ChildItem $vcRoot -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName "Platforms\$Arch\PlatformToolsets" } |
        Where-Object { Test-Path $_ } |
        ForEach-Object { Get-ChildItem $_ -Directory } |
        Where-Object { $_.Name -match '^v\d+$' } |
        ForEach-Object { $_.Name } | Sort-Object -Unique)
    if ($found -contains 'v143') { return 'v143' }
    $newest = $found | Sort-Object { [int]$_.Substring(1) } | Select-Object -Last 1
    if (-not $newest) { throw "No MSVC toolset for $Arch under $vcRoot (install the C++ build tools for $Arch)." }
    Write-Host "MSVC toolset v143 is not installed for $Arch; using $newest."
    return $newest
}
