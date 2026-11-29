# Audio management

## Split responsibilities
| Path | Engine | Device |
|---|---|---|
| Microphone + call audio | PJMEDIA (WMME by default) through `pjsua_set_snd_dev` | User selection by **name** (indexes change after a refresh); null = Windows default |
| Ringer | WinRT `MediaPlayer` (`AudioCategory.Alerts`) | `RingerDeviceId` (DeviceInformation.Id); option to also ring on the headset (`RingOnBothDevices`) |
| Keypad tones | `PlaySound(SND_MEMORY|SND_ASYNC)` | Windows default, low latency |

Example: ring on the PC speakers, talk on a USB/Bluetooth headset.

## Ringtones
`ToneSynth` generates 16-bit 44.1 kHz WAV files in code (Classic, Soft Chime, Business Pulse, Call waiting) with an envelope to prevent clicks.
No third-party sound files, so no licensing issue. While another call is live, a soft "call waiting" tone plays instead of the full ringtone.

## Device changes
`DeviceWatcher` (AudioRender + AudioCapture) + `MediaDevice.Default*Changed` → debounce 700 ms → `pjmedia_aud_dev_refresh` → re-select by name.
If the selected device disappeared (headset unplugged, Bluetooth disconnected) and `FallbackOnDeviceLoss` is set → switch to the Windows default + `DeviceLost` event.
Switching devices mid-call: `pjsua_set_snd_dev` works with an active conference bridge.

## Audio processing
| Feature | Implementation |
|---|---|
| Echo cancellation | `pjsua_set_ec` with WebRTC AEC (AEC3 when `PJMEDIA_HAS_WEBRTC_AEC3=1`); tail 200 ms |
| Noise suppression | `PJMEDIA_ECHO_USE_NOISE_SUPPRESSOR` |
| AGC | `PJMEDIA_ECHO_USE_GAIN_CONTROLLER` (PJSIP ≥ 2.13) |
| Jitter buffer | pjmedia adaptive JB (default) |
| PLC | Built in for Opus / G.711 (pjmedia PLC) |
| VAD | Optional (`no_vad`), off by default so silence is not chopped |
| Mic level | `pjsua_conf_get_signal_level(0)` rx level, sampled every 100 ms on the settings page |
| Mic + speaker test | "Echo test": `pjsua_conf_connect(0,0)` for 5 s |
| Ringer test | Plays for 3 s on the selected device |

## Call quality metrics
`ivr_call_get_stats` → codec, clock rate, RTT, jitter, loss (RTCP), tx/rx bytes (bitrate computed from the deltas), SRTP active.
MOS estimate with a simplified E-model (`CallQuality.EstimateMosX10`) → 1–4 bars. Indicative only.

## WASAPI
PJMEDIA's WASAPI backend (`PJMEDIA_AUDIO_DEV_HAS_WASAPI`) was originally built for UWP. Evaluating it on desktop is in TODO (lower latency).
WMME is the stable default.
