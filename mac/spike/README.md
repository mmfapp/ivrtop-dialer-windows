# baresip engine spike

Prototype of the macOS SIP engine: `mac/native/ivrtop_sip_baresip.c` implements the existing flat C ABI
(`windows/src/IVRTOP.Dialer.Native/native/ivrtop_sip.h`, ABI 3) over baresip/libre 4.13.0 (BSD-3-Clause).
It is built and tested on Windows first because SIP behaviour is the same on every platform. See `docs/MACOS_PLAN.md` §3.

## Build on macOS
`bash mac/scripts/build-engine.sh` (Xcode, CMake, Ninja), then `bash mac/scripts/test-engine.sh`. On CI: Codemagic, `codemagic.yaml`.
Output: `mac/build/spike-out/ivr_spike`, `libivrtop_sip_bs.dylib` and `mac/build/dist/IVRTOPSip.xcframework.zip`.

## Build (Windows, VS 2022 Build Tools, CMake, OpenSSL in `C:\Program Files\OpenSSL-Win64`)
Run from PowerShell, at low priority with 2 jobs (build preference). Sources and outputs go in `mac/build/` (git-ignored).
```powershell
cd mac/build
git clone --depth 1 --branch v4.13.0 https://github.com/baresip/re.git
git clone --depth 1 --branch v4.13.0 https://github.com/baresip/baresip.git
cmake -S re -B re/out -G "Visual Studio 17 2022" -A x64 -DLIBRE_BUILD_SHARED=OFF -DUSE_BFCP=OFF -DUSE_PCP=OFF -DUSE_RTMP=OFF -DOPENSSL_ROOT_DIR="C:/Program Files/OpenSSL-Win64"
cmd /c 'start "" /low /wait /b cmake --build re/out --config Release --target re -- /m:2'
# Opus headers must be reachable as <opus/opus.h>
mkdir opus-inc/opus; copy ..\..\windows\build\opus\include\*.h opus-inc\opus\
cmake -S baresip -B baresip/out -G "Visual Studio 17 2022" -A x64 -DSTATIC=ON `
  -DRE_LIBRARY="<abs>/mac/build/re/out/Release/re-static.lib" -DRE_INCLUDE_DIR="<abs>/mac/build/re/include" `
  -DOPENSSL_ROOT_DIR="C:/Program Files/OpenSSL-Win64" "-DMODULES=g711;opus;srtp;presence;wasapi;stun;turn;ice;ausine;aufile" `
  -DOPUS_INCLUDE_DIR="<abs>/mac/build/opus-inc" -DOPUS_LIBRARY="<abs>/windows/build/opus/build-x64/Release/opus.lib"
cmd /c 'start "" /low /wait /b cmake --build baresip/out --config Release --target baresip_exe -- /m:2'
cmake -S ../spike -B spike-out -G "Visual Studio 17 2022" -A x64 -DOPENSSL_ROOT_DIR="C:/Program Files/OpenSSL-Win64" -DOPUS_LIBRARY="<abs>/windows/build/opus/build-x64/Release/opus.lib"
cmd /c 'start "" /low /wait /b cmake --build spike-out --config Release -- /m:2'
```
Run with the OpenSSL folder on `PATH` (`libcrypto-4-x64.dll`, `libssl-4-x64.dll`).

## Use
`ivr_spike <user> <domain> [tls|tcp|udp] [srtp|srtp-mand|none] [local_sip_port]`. The password is read from the console without echo.
**Nothing is sent to the PBX until you type `r`** (one REGISTER per `r`, Fail2Ban rule 6).
Commands: `r` register · `u` unregister · `c <num>` call · `a` answer · `h` hang up · `o` hold/resume · `m` mute ·
`d <digits>` DTMF · `t <num>` blind transfer · `s` stats · `w <ms>` wait · `q` quit ·
`l` list audio devices · `R` rescan · `v <cap> <play>` choose devices (-1/-2 = default) · `b <num>` watch BLF · `B <id>` stop.
`IVR_VERBOSE=1` shows info logs. `IVR_SIP_TRACE=1` prints raw SIP. `IVR_TEST_AUDIO=1` uses a 440 Hz tone instead of the
microphone and writes received audio to `ivr_test_rx.wav` in the current folder (all three: spike build only).
Build note: the `ausine` and `aufile` modules must be in baresip's `-DMODULES` list for `IVR_TEST_AUDIO`.

Loopback test without a PBX (two instances on the LAN IP, each in its own folder; baresip ignores 127.0.0.1):
```
set IVR_TEST_AUDIO=1
ivr_spike bob   <lan-ip> udp srtp 5092     # then: a
ivr_spike alice <lan-ip> udp srtp 5091     # then: c sip:bob@<lan-ip>:5092, d 123, o, s, h
```

Mock PBX (registrar + presence notifier, no real PBX needed): `python -I mac/spike/mock_pbx.py <lan-ip> 5070 [--auth-fail]`,
then `ivr_spike alice <lan-ip>:5070 udp none 5091` and `r`, `b 101`. It sends Asterisk-style PIDF NOTIFYs (Ready, On the phone,
Ringing, On hold, Unavailable). `--auth-fail` answers 401 to everything: the mock log must show one REGISTER pair, then nothing.

## Results so far (2026-12-06, Windows x64): see docs/MACOS_PLAN.md "Spike results"
