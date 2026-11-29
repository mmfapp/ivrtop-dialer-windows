using System.Runtime.InteropServices;

namespace IVRTOP.Dialer.Sip.Discovery;

public sealed record SrvRecord(string Target, int Port, int Priority, int Weight);

/// <summary>
/// DNS SRV lookups through the Windows DNS client (DnsQuery_W) - honours the system resolver,
/// VPN split-DNS and the DNS cache. .NET has no built-in SRV API.
/// NAPTR: Windows' DnsQuery does not decode NAPTR records; PJSIP's own resolver performs
/// NAPTR/SRV when name servers are configured (see SIP_CONFIGURATION.md).
/// </summary>
public static partial class DnsSrvResolver
{
    private const ushort DnsTypeSrv = 0x0021;
    private const uint DnsQueryStandard = 0x0;
    private const int DnsFreeRecordList = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecordHeader
    {
        public nint Next;
        public nint Name;
        public ushort Type;
        public ushort DataLength;
        public uint Flags;
        public uint Ttl;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsSrvData
    {
        public nint NameTarget;
        public ushort Priority;
        public ushort Weight;
        public ushort Port;
        public ushort Pad;
    }

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsQuery_W", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DnsQuery(string name, ushort type, uint options, nint extra, out nint results, nint reserved);

    [LibraryImport("dnsapi.dll", EntryPoint = "DnsRecordListFree")]
    private static partial void DnsRecordListFree(nint list, int freeType);

    public static Task<IReadOnlyList<SrvRecord>> QueryAsync(string name, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<SrvRecord>>(() => Query(name), ct);

    public static IReadOnlyList<SrvRecord> Query(string name)
    {
        var list = new List<SrvRecord>();
        if (DnsQuery(name, DnsTypeSrv, DnsQueryStandard, 0, out var results, 0) != 0 || results == 0) return list;
        try
        {
            var dataOffset = (Marshal.SizeOf<DnsRecordHeader>() + 7) & ~7; // union is pointer-aligned
            for (var p = results; p != 0;)
            {
                var h = Marshal.PtrToStructure<DnsRecordHeader>(p);
                if (h.Type == DnsTypeSrv)
                {
                    var d = Marshal.PtrToStructure<DnsSrvData>(p + dataOffset);
                    var target = Marshal.PtrToStringUni(d.NameTarget) ?? "";
                    if (target.Length > 0 && target != ".") list.Add(new SrvRecord(target.TrimEnd('.'), d.Port, d.Priority, d.Weight));
                }
                p = h.Next;
            }
        }
        finally { DnsRecordListFree(results, DnsFreeRecordList); }
        return list.OrderBy(r => r.Priority).ThenByDescending(r => r.Weight).ToArray();
    }
}
