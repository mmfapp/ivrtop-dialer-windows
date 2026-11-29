using System.Security.Cryptography;
using System.Text;
using IVRTOP.Dialer.Core.Abstractions;

namespace IVRTOP.Dialer.Security;

/// <summary>
/// Secrets (SIP / TURN passwords, device tokens, webhook secrets) encrypted with Windows DPAPI in
/// CurrentUser scope + an application-specific entropy. Only the same Windows user on the same machine
/// can decrypt; copying the files elsewhere is useless. Each secret is one file named by SHA-256 of
/// its key, so keys (which contain account ids) are not visible on disk either.
/// Writes are atomic (temp + replace). Plaintext buffers are zeroed after use.
/// </summary>
public sealed class DpapiCredentialStore : ISecureCredentialStore
{
    private static readonly byte[] Entropy = "IVRTOP.Dialer.Windows/credentials/v1"u8.ToArray();
    private readonly string _dir;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DpapiCredentialStore() : this(AppPaths.Secrets) { }

    public DpapiCredentialStore(string directory)
    {
        _dir = directory;
        Directory.CreateDirectory(_dir);
    }

    public async Task SetAsync(string key, string secret)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            var blob = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            await _gate.WaitAsync();
            try
            {
                var path = PathFor(key);
                var tmp = path + ".tmp";
                await File.WriteAllBytesAsync(tmp, blob);
                File.Move(tmp, path, overwrite: true);
            }
            finally { _gate.Release(); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public async Task<string?> GetAsync(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        byte[] blob;
        await _gate.WaitAsync();
        try { blob = await File.ReadAllBytesAsync(path); }
        finally { _gate.Release(); }

        byte[]? plain = null;
        try
        {
            plain = ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException) { return null; } // profile moved / corrupted: treat as missing
        finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
    }

    public Task DeleteAsync(string key)
    {
        var path = PathFor(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public Task DeleteAllAsync()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*.bin")) File.Delete(f);
        return Task.CompletedTask;
    }

    private string PathFor(string key) =>
        Path.Combine(_dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + ".bin");
}
