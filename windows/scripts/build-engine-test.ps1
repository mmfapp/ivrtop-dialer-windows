<#
.SYNOPSIS
  Builds the engine test program (mac/spike/ivr_spike.c) against the Windows engine (ivrtop_sip.c + pjproject), for
  mac/scripts/test-engine.sh against the mock PBX.

.EXAMPLE
  ./build-engine-test.ps1
  # then, in Git Bash, from the repo root:
  #   IVR_NO_TEST_AUDIO=1 TEST_IP=127.0.0.1 PYTHON=python bash mac/scripts/test-engine.sh windows/build/engine-test/win_spike.exe

.NOTES
  Built with IVR_TEST_NULL_AUDIO (test builds only, never defined in the product): never the microphone or the
  speakers. With IVR_TEST_AUDIO=1 (test-engine.sh sets it) windows/tests/engine-test/ivr_test_audio.c is the sound
  device: a tone instead of the microphone, playback into ivr_test_rx.wav, as the Mac test build; else pjsua's null
  sound device. Needs build-pjsip.ps1 -Arch x64 first. x64 only (the tests run on the build machine).
  Runs the compiler at below-normal priority. Keep this file ASCII-only (Windows PowerShell 5.1).
#>
[CmdletBinding()]
param([string]$WorkDir = '')
$ErrorActionPreference = 'Stop'
if (-not $WorkDir) { $WorkDir = Join-Path $PSScriptRoot '..\build' }
$WorkDir = [System.IO.Path]::GetFullPath($WorkDir)
$repo = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$native = Join-Path $repo 'windows\src\IVRTOP.Dialer.Native\native'
$pj = Join-Path $WorkDir 'pjproject\out\x64'
if (-not (Test-Path (Join-Path $pj 'lib\pjproject.lib'))) { throw "pjproject for x64 not found at $pj (run build-pjsip.ps1 -Arch x64)" }
$out = Join-Path $WorkDir 'engine-test'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio C++ tools not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$libs = 'pjproject.lib opus.lib ws2_32.lib iphlpapi.lib winmm.lib ole32.lib dsound.lib secur32.lib crypt32.lib ncrypt.lib bcrypt.lib avrt.lib user32.lib advapi32.lib'
$cl = "cl /nologo /O2 /MD /W3 /WX /DIVRTOP_SIP_EXPORTS /DIVR_TEST_NULL_AUDIO /D_CRT_SECURE_NO_WARNINGS /DPJ_WIN32=1 " +
      "/I`"$pj\include`" /I`"$native`" `"$repo\mac\spike\ivr_spike.c`" `"$native\ivrtop_sip.c`" `"$repo\windows\tests\engine-test\ivr_test_audio.c`" /Fe:win_spike.exe " +
      "/link /LIBPATH:`"$pj\lib`" $libs"
$bat = Join-Path $out 'build.cmd'
Set-Content -Path $bat -Encoding ascii -Value @('@echo off', "call `"$vcvars`" >nul || exit /b 1", "cd /d `"$out`"", $cl)

$p = Start-Process -FilePath $env:ComSpec -ArgumentList '/c', "`"$bat`"" -NoNewWindow -PassThru
$null = $p.Handle   # Windows PowerShell 5.1 reports ExitCode only if the handle was opened before the exit
try { $p.PriorityClass = 'BelowNormal' } catch {}
$p.WaitForExit()
$exe = Join-Path $out 'win_spike.exe'
if ($p.ExitCode -ne 0 -or -not (Test-Path $exe)) { throw "engine test build failed (exit $($p.ExitCode))" }
Write-Host "engine test program: $exe"
