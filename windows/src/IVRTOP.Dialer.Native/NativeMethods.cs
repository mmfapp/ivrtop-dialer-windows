using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace IVRTOP.Dialer.Native;

/// <summary>
/// P/Invoke surface of ivrtop_sip.dll (see native/ivrtop_sip.h). Source-generated marshalling
/// (LibraryImport) - no runtime IL stubs, AOT/trim friendly.
/// IMPORTANT: keep in sync with IVR_ABI_VERSION; <see cref="ExpectedAbiVersion"/> is checked at startup.
/// </summary>
internal static unsafe partial class NativeMethods
{
    public const string Dll = "ivrtop_sip";
    public const int ExpectedAbiVersion = 5;

    [LibraryImport(Dll, EntryPoint = "ivr_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AbiVersion();

    [LibraryImport(Dll, EntryPoint = "ivr_engine_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint EngineVersionPtr();

    [LibraryImport(Dll, EntryPoint = "ivr_init")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int Init(IvrInitConfig* cfg, IvrCallbacks* cb);

    [LibraryImport(Dll, EntryPoint = "ivr_shutdown")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int Shutdown();

    [LibraryImport(Dll, EntryPoint = "ivr_strerror")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int StrError(int status, byte* buf, int bufLen);

    [LibraryImport(Dll, EntryPoint = "ivr_handle_ip_change")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int HandleIpChange();

    [LibraryImport(Dll, EntryPoint = "ivr_account_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AccountAdd(IvrAccountConfig* cfg, out int accId);

    [LibraryImport(Dll, EntryPoint = "ivr_account_modify")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AccountModify(int accId, IvrAccountConfig* cfg);

    [LibraryImport(Dll, EntryPoint = "ivr_account_remove")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AccountRemove(int accId);

    [LibraryImport(Dll, EntryPoint = "ivr_account_set_registration")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AccountSetRegistration(int accId, int renew);

    [LibraryImport(Dll, EntryPoint = "ivr_call_make", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallMake(int accId, string destUri, string? headers, out int callId);

    [LibraryImport(Dll, EntryPoint = "ivr_call_answer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallAnswer(int callId, int code);

    [LibraryImport(Dll, EntryPoint = "ivr_call_hangup", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallHangup(int callId, int code, string? reason);

    [LibraryImport(Dll, EntryPoint = "ivr_call_redirect", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallRedirect(int callId, string targetUri);

    [LibraryImport(Dll, EntryPoint = "ivr_call_set_hold")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallSetHold(int callId, int hold);

    [LibraryImport(Dll, EntryPoint = "ivr_call_send_dtmf", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallSendDtmf(int callId, string digits, int method);

    [LibraryImport(Dll, EntryPoint = "ivr_call_transfer", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallTransfer(int callId, string destUri);

    /// <summary>ABI 4: a received REFER waits for the user; the handler only enqueues (see NativeCallbacks).</summary>
    [LibraryImport(Dll, EntryPoint = "ivr_set_transfer_request_handler")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int SetTransferRequestHandler(delegate* unmanaged[Cdecl]<int, byte*, void> handler);

    [LibraryImport(Dll, EntryPoint = "ivr_call_answer_transfer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallAnswerTransfer(int callId, int accept, out int newCallId);

    [LibraryImport(Dll, EntryPoint = "ivr_call_transfer_replaces")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallTransferReplaces(int callId, int destCallId);

    [LibraryImport(Dll, EntryPoint = "ivr_call_set_mute")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallSetMute(int callId, int mute);

    [LibraryImport(Dll, EntryPoint = "ivr_call_conference")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallConference(int* callIds, int count, int join);

    [LibraryImport(Dll, EntryPoint = "ivr_call_get_stats")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallGetStats(int callId, IvrCallStats* stats);

    [LibraryImport(Dll, EntryPoint = "ivr_call_record_start", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallRecordStart(int callId, string wavPath);

    [LibraryImport(Dll, EntryPoint = "ivr_call_record_stop")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CallRecordStop(int callId);

    [LibraryImport(Dll, EntryPoint = "ivr_audio_refresh")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioRefresh();

    [LibraryImport(Dll, EntryPoint = "ivr_audio_dev_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioDevCount();

    [LibraryImport(Dll, EntryPoint = "ivr_audio_dev_info")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioDevInfo(int index, IvrAudioDevice* info);

    [LibraryImport(Dll, EntryPoint = "ivr_audio_set_devices")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioSetDevices(int captureIndex, int playbackIndex);

    [LibraryImport(Dll, EntryPoint = "ivr_audio_set_processing")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioSetProcessing(int flags, int ecTailMs);

    [LibraryImport(Dll, EntryPoint = "ivr_audio_capture_level")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioCaptureLevel();

    [LibraryImport(Dll, EntryPoint = "ivr_audio_echo_test")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int AudioEchoTest(int enable);

    [LibraryImport(Dll, EntryPoint = "ivr_codec_set_priority", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CodecSetPriority(string codecId, int priority);

    [LibraryImport(Dll, EntryPoint = "ivr_buddy_add", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int BuddyAdd(string uri, out int buddyId);

    [LibraryImport(Dll, EntryPoint = "ivr_buddy_remove")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int BuddyRemove(int buddyId);

    public static string ErrorText(int status)
    {
        if (status == 0) return "OK";
        var buf = stackalloc byte[256];
        try
        {
            if (StrError(status, buf, 256) != 0) return $"error {status}";
            return Marshal.PtrToStringUTF8((nint)buf) ?? $"error {status}";
        }
        catch (DllNotFoundException) { return $"error {status}"; }
    }

    public static string EngineVersion()
    {
        try { return Marshal.PtrToStringUTF8(EngineVersionPtr()) ?? "?"; }
        catch (DllNotFoundException) { return "not-installed"; }
    }

    /// <summary>True when ivrtop_sip.dll is present and ABI-compatible.</summary>
    public static bool IsAvailable(out string? problem)
    {
        try
        {
            var abi = AbiVersion();
            problem = abi == ExpectedAbiVersion ? null : $"ABI mismatch: native {abi}, managed {ExpectedAbiVersion}";
            return problem is null;
        }
        catch (DllNotFoundException) { problem = "ivrtop_sip.dll not found"; return false; }
        catch (EntryPointNotFoundException) { problem = "ivrtop_sip.dll is outdated"; return false; }
        catch (BadImageFormatException) { problem = "ivrtop_sip.dll architecture mismatch"; return false; }
    }
}
