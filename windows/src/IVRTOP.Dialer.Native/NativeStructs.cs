using System.Runtime.InteropServices;
using System.Text;

namespace IVRTOP.Dialer.Native;

// Layouts MUST match native/ivrtop_sip.h exactly (sequential, natural alignment, x64 & ARM64).

[StructLayout(LayoutKind.Sequential)]
public struct IvrInitConfig
{
    public nint UserAgent;
    public int LogLevel;
    public nint LogFile;
    public int EnableIpv6;
    public int SipPort;
    public nint NameServers;
    public nint StunServers;
    public int AudioFlags;
    public int EcTailMs;
    public int ClockRate;
    public int MaxCalls;
}

[StructLayout(LayoutKind.Sequential)]
public struct IvrAccountConfig
{
    public nint IdUri;
    public nint RegistrarUri;
    public nint ProxyUri;
    public nint AuthUsername;
    public nint Realm;
    public nint Password;
    public int Transport;
    public int RegExpires;
    public int KeepAlive;
    public int Srtp;
    public int SrtpSecureSignaling;
    public int Ice;
    public int RtcpMux;
    public int IpVersion;
    public nint TurnServer;
    public nint TurnUsername;
    public nint TurnPassword;
    public int UseStun;
    public int RegisterOnAdd;
    public int Mwi;
    public nint RegContactParams;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct IvrCallStats
{
    public fixed byte Codec[32];
    public int ClockRate;
    public double RttMs;
    public double JitterMs;
    public uint RxPackets;
    public uint RxLost;
    public ulong TxBytes;
    public ulong RxBytes;
    public int SrtpActive;
    public int Valid;

    public string CodecName
    {
        get { fixed (byte* p = Codec) return Marshal.PtrToStringUTF8((nint)p) ?? ""; }
    }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct IvrAudioDevice
{
    public int Index;
    public fixed byte Name[128];
    public fixed byte Driver[32];
    public int InputCount;
    public int OutputCount;

    public string NameText { get { fixed (byte* p = Name) return Marshal.PtrToStringUTF8((nint)p) ?? ""; } }
    public string DriverText { get { fixed (byte* p = Driver) return Marshal.PtrToStringUTF8((nint)p) ?? ""; } }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct IvrCallbacks
{
    public delegate* unmanaged[Cdecl]<int, int, byte*, int, int, void> OnRegState;
    public delegate* unmanaged[Cdecl]<int, int, byte*, byte*, byte*, byte*, byte*, void> OnIncomingCall;
    public delegate* unmanaged[Cdecl]<int, int, int, byte*, int, byte*, byte*, void> OnCallState;
    public delegate* unmanaged[Cdecl]<int, int, int, int, void> OnCallMediaState;
    public delegate* unmanaged[Cdecl]<int, int, void> OnDtmf;
    public delegate* unmanaged[Cdecl]<int, int, int, byte*, void> OnMwi;
    public delegate* unmanaged[Cdecl]<int, int, byte*, void> OnBuddyState;
    public delegate* unmanaged[Cdecl]<int, int, int, void> OnTransferStatus;
    public delegate* unmanaged[Cdecl]<int, byte*, void> OnLog;
}

/// <summary>
/// Allocates NUL-terminated UTF-8 strings in native memory for one native call and frees them on
/// dispose. Secrets are zeroed before release so passwords do not linger in freed heap blocks.
/// </summary>
public sealed unsafe class Utf8Arena : IDisposable
{
    private readonly List<(nint Ptr, int Len, bool Secret)> _allocs = [];

    public nint Add(string? s, bool secret = false)
    {
        if (s is null) return 0;
        var len = Encoding.UTF8.GetByteCount(s);
        var p = (byte*)NativeMemory.Alloc((nuint)len + 1);
        var span = new Span<byte>(p, len + 1);
        Encoding.UTF8.GetBytes(s, span);
        span[len] = 0;
        _allocs.Add(((nint)p, len + 1, secret));
        return (nint)p;
    }

    public void Dispose()
    {
        foreach (var (ptr, len, secret) in _allocs)
        {
            if (secret) NativeMemory.Clear((void*)ptr, (nuint)len);
            NativeMemory.Free((void*)ptr);
        }
        _allocs.Clear();
    }
}
