# Native interop (ivrtop_sip.dll)

## ABI
- Header: `src/IVRTOP.Dialer.Native/native/ivrtop_sip.h`. Bindings: `NativeMethods.cs`, `NativeStructs.cs`, `NativeCallbacks.cs`.
- Pure C, `__cdecl`, UTF-8 strings, `int` return codes (0 = PJ_SUCCESS). `ivr_strerror` gives the text.
- **ABI version:** `IVR_ABI_VERSION` = 5 = `NativeMethods.ExpectedAbiVersion`. ABI 5 (2026-12-09) added the `msg_account`
  argument to `on_mwi` (the NOTIFY body's Message-Account, "" when absent; both platforms). ABI 4 (2026-12-08) added `ivr_set_transfer_request_handler` and
  `ivr_call_answer_transfer` (a received REFER waits for the user; on both platforms since 2026-12-10: on Windows the wrapper answers
  the REFER in pjsua's `on_call_tsx_state`, before pjsua's own handling, and follows it through `pjsua_var.calls[].xfer_sub`).
  Local test builds only: `IVR_TEST_NULL_AUDIO` makes `ivr_init` use pjsua's null sound device (never defined in the product). It is checked at startup (`IsAvailable`). Any change to a struct or signature must bump both.
- Fail2Ban in the wrapper (no ABI change, 2026-12-10): `PJSIP_MAX_STALE_COUNT 1`; BLF subscriptions start only on a
  registered account; a 401/403/407 to a REGISTER or SUBSCRIBE stops all of the account's subscriptions locally
  (buddy `monitor` off and `cfg.mwi_enabled` off first, then `pjsip_evsub_terminate(sub, PJ_TRUE)` so pjsua's own
  state callbacks clear `buddy->sub` / `acc->mwi_sub` (with `PJ_FALSE` they kept pointing at the destroyed
  subscriptions and nothing subscribed again; fixed 2026-12-18, engine test [24]); pjsua's resubscribe timer is
  cancelled and the extension reported UNKNOWN) on a pjsua timer (no PJSIP lock
  held; PJSUA lock then dialog try-lock, as pjsua's `lock_buddy`), until the next successful REGISTER, which starts
  MWI and the waiting BLF subscriptions again; new SUBSCRIBEs 750 ms apart. `mod-ivr-mwi-filter` (priority APPLICATION-1) answers 481 to unsolicited MWI pjsua must not take.
  `ivr_call_set_hold` waits for queued DTMF on a pjsua timer. `ivr_audio_capture_level`: RMS dBov, -60..0 -> 0..255
  (as the Mac; pjsua's own value is a u-law byte). A recording holds what is sent (no microphone while muted, in-band
  DTMF included) and what is received. `ivr_audio_echo_test(1)` during a call: PJ_EBUSY. These use `pjsua_internal.h` (pjsua_var); recheck on a
  pjproject upgrade.
- Struct layout: `LayoutKind.Sequential`, natural alignment, identical on x64 and ARM64 (same 8-byte pointer size).

## Memory
| Object | Owner | Release |
|---|---|---|
| Strings into the native layer | managed (`Utf8Arena`, NativeMemory) | Freed after the call. Secrets are zeroed (`NativeMemory.Clear`) |
| Account config (including the password) | pjsua copies it into its own pool (`pjsua_acc_add/modify`) | `pjsua_acc_del` / `pjsua_destroy` |
| Strings inside callbacks | native (stack buffer) | Valid only during the callback. Managed code copies them immediately (`Marshal.PtrToStringUTF8`) |
| Recorder / tone generator per call | native (`call_extra`) | `reset_call_extra` on DISCONNECTED and on shutdown |

## Threads and deadlocks
- Every exported function calls `register_thread()`: a thread-local `pj_thread_desc`, so pjlib accepts any calling thread.
- Callbacks run on PJSIP threads, possibly while `PJSUA_LOCK` or a call lock is held. **Rule:** the managed sink only enqueues into a `Channel` and returns.
  Any SIP command made in response comes from the event pump through the `EngineWorker`, so a callback → command → lock inversion cannot happen.
- `[UnmanagedCallersOnly]` + `delegate* unmanaged[Cdecl]`: no delegates the GC could collect. Every trampoline wraps `try/catch`, so an exception never crosses into native frames.

## Error handling
- Native failures surface as `SipEngineException(op, status)` with the PJ error text.
- The DLL is missing, outdated or the wrong architecture: `IsAvailable` returns a reason, the app starts without an engine, and the InfoBar shows the problem.
- Shutdown: `pjsua_call_hangup_all` → clean up `call_extra` → `pjsua_destroy`. Timeout 10 s on the managed side.

## Headers on an outgoing call (`ivr_call_make`)
- `headers` is "Name: value" lines. Kept: `X-` headers and one `P-Preferred-Identity` whose value is `<sip:...>` or
  `<sips:...>` with no spaces, quotes, commas or extra angle brackets. Header names must be letters, digits and `-`;
  control characters drop the line; at most 8 headers, each name and value under 255 bytes.
- The same `header_allowed` rules are in both engines: `ivrtop_sip.c` (pjsua `msg_data.hdr_list`) and
  `ivrtop_sip_baresip.c` (the account's custom headers, set only around `ua_connect` and cleared at once, so they
  never reach a later call or a REGISTER). Engine test [23] checks both.
- The app sends `P-Preferred-Identity: <sip:NUMBER@domain>` when the user picked a caller ID from the account's
  allowed list (`CallerIdRules`). Asterisk uses it only with `trust_id_inbound=yes` on the endpoint.

## PJSIP calls in use (to verify against 2.15.x on the first build)
`pjsua_create/init/start/destroy`, `pjsua_transport_create`, `pjsua_acc_add/modify/del/set_registration`, `pjsua_call_make_call`,
`pjsua_call_answer2`, `pjsua_call_hangup`, `pjsua_call_set_hold`, `pjsua_call_reinvite`, `pjsua_call_send_dtmf`, `pjsua_call_xfer(_replaces)`,
`pjsua_conf_connect/disconnect/get_signal_level`, `pjsua_call_get_stream_info/stat`, `pjsua_call_get_med_transport_info`,
`pjsua_recorder_create/destroy`, `pjmedia_tonegen_*`, `pjmedia_aud_dev_*`, `pjsua_set_snd_dev`, `pjsua_set_ec`, `pjsua_codec_set_priority`,
`pjsua_buddy_add/del/get_info`, `pjsua_handle_ip_change`.

## Native crash diagnostics
- Release: `/guard:cf`, `/sdl`, CET (x64). PDBs are kept in the CI artifacts (not distributed) for analysing WER dumps.
- Planned: register `WerRegisterAppLocalDump` / LocalDumps under HKCU for beta-channel users.
