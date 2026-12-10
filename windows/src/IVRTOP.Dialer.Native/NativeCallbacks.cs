using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace IVRTOP.Dialer.Native;

/// <summary>Receives raw native events. Implementations MUST be non-blocking (enqueue only).</summary>
public interface INativeSipSink
{
    void RegState(int accId, int code, string reason, int expires, bool active);
    void IncomingCall(int accId, int callId, string remoteInfo, string sipCallId, string assertedIdentity, string alertInfo, string pbxCallId);
    void CallState(int callId, int state, int lastStatus, string reason, bool earlyMedia, string sipCallId, string remoteInfo);
    void CallMediaState(int callId, bool active, bool localHold, bool remoteHold);
    void Dtmf(int callId, char digit);
    void Mwi(int accId, int newMsgs, int oldMsgs, string messageAccount);
    void BuddyState(int buddyId, int state, string note);
    void TransferStatus(int callId, int code, bool final);
    /// <summary>A received REFER asks to call <paramref name="targetUri"/>; "" = the request was withdrawn.</summary>
    void TransferRequest(int callId, string targetUri);
    void Log(int level, string message);
}

/// <summary>
/// Static [UnmanagedCallersOnly] trampolines. Using function pointers (not delegates) means there is
/// no delegate that the GC could collect while native code still holds it - the classic callback
/// lifetime bug in P/Invoke code. Exceptions never propagate into native frames.
/// </summary>
public static unsafe class NativeCallbacks
{
    private static volatile INativeSipSink? _sink;

    public static void Attach(INativeSipSink sink) => _sink = sink;
    public static void Detach() => _sink = null;

    public static IvrCallbacks Create() => new()
    {
        OnRegState = &OnRegState,
        OnIncomingCall = &OnIncomingCall,
        OnCallState = &OnCallState,
        OnCallMediaState = &OnCallMediaState,
        OnDtmf = &OnDtmf,
        OnMwi = &OnMwi,
        OnBuddyState = &OnBuddyState,
        OnTransferStatus = &OnTransferStatus,
        OnLog = &OnLog,
    };

    private static string Str(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((nint)p) ?? "";

    /// <summary>For <see cref="NativeMethods.SetTransferRequestHandler"/> (ABI 4).</summary>
    public static delegate* unmanaged[Cdecl]<int, byte*, void> TransferRequestHandler => &OnTransferRequest;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTransferRequest(int call, byte* target)
    {
        try { _sink?.TransferRequest(call, Str(target)); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRegState(int acc, int code, byte* reason, int expires, int active)
    {
        try { _sink?.RegState(acc, code, Str(reason), expires, active != 0); } catch { /* never throw into native */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnIncomingCall(int acc, int call, byte* remote, byte* cid, byte* pai, byte* alert, byte* pbx)
    {
        try { _sink?.IncomingCall(acc, call, Str(remote), Str(cid), Str(pai), Str(alert), Str(pbx)); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnCallState(int call, int state, int status, byte* reason, int early, byte* cid, byte* remote)
    {
        try { _sink?.CallState(call, state, status, Str(reason), early != 0, Str(cid), Str(remote)); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnCallMediaState(int call, int active, int lhold, int rhold)
    {
        try { _sink?.CallMediaState(call, active != 0, lhold != 0, rhold != 0); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDtmf(int call, int digit)
    {
        try { _sink?.Dtmf(call, (char)digit); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnMwi(int acc, int nw, int old, byte* account)
    {
        try { _sink?.Mwi(acc, nw, old, Str(account)); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnBuddyState(int buddy, int state, byte* note)
    {
        try { _sink?.BuddyState(buddy, state, Str(note)); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTransferStatus(int call, int code, int final)
    {
        try { _sink?.TransferStatus(call, code, final != 0); } catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, byte* msg)
    {
        try { _sink?.Log(level, Str(msg)); } catch { }
    }
}
