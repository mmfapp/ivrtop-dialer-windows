using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace IVRTOP.Dialer.Security;

/// <summary>
/// Verifies Authenticode signatures with WinVerifyTrust (full chain + revocation) and pins the signer
/// subject, so an update package signed by any other publisher is rejected even if its chain is valid.
/// </summary>
public static partial class AuthenticodeVerifier
{
    /// <summary>Expected publisher (CN of the code-signing certificate). Configure before release.</summary>
    public const string ExpectedPublisherCn = "Ahavat Israel";

    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public nint pcwszFilePath;
        public nint hFile;
        public nint pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public nint pPolicyCallbackData;
        public nint pSIPClientData;
        public uint dwUIChoice;          // WTD_UI_NONE = 2
        public uint fdwRevocationChecks; // WTD_REVOKE_WHOLECHAIN = 1
        public uint dwUnionChoice;       // WTD_CHOICE_FILE = 1
        public nint pFile;
        public uint dwStateAction;       // WTD_STATEACTION_VERIFY = 1, CLOSE = 2
        public nint hWVTStateData;
        public nint pwszURLReference;
        public uint dwProvFlags;         // WTD_REVOCATION_CHECK_CHAIN = 0x40
        public uint dwUIContext;
        public nint pSignatureSettings;
    }

    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust")]
    private static partial int WinVerifyTrust(nint hwnd, ref Guid action, ref WinTrustData data);

    public static bool IsTrusted(string filePath, out string? reason)
    {
        reason = null;
        var pathPtr = Marshal.StringToHGlobalUni(filePath);
        var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = pathPtr };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,
                fdwRevocationChecks = 1,
                dwUnionChoice = 1,
                pFile = filePtr,
                dwStateAction = 1,
                dwProvFlags = 0x40,
            };
            var action = WintrustActionGenericVerifyV2;
            var result = WinVerifyTrust(-1, ref action, ref data);
            data.dwStateAction = 2;
            WinVerifyTrust(-1, ref action, ref data);
            if (result != 0) { reason = $"WinVerifyTrust=0x{result:X8}"; return false; }

#pragma warning disable SYSLIB0057 // CreateFromSignedFile: acceptable here, chain already validated above
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath));
#pragma warning restore SYSLIB0057
            var cn = cert.GetNameInfo(X509NameType.SimpleName, false);
            if (!string.Equals(cn, ExpectedPublisherCn, StringComparison.Ordinal)) { reason = $"unexpected-publisher:{cn}"; return false; }
            return true;
        }
        catch (Exception ex) { reason = ex.Message; return false; }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(pathPtr);
        }
    }
}
