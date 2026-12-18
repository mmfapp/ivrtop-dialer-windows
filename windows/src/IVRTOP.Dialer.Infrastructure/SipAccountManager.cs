using System.Text.Json;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Data;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Infrastructure;

/// <summary>
/// Accounts are persisted as JSON rows in SQLite (no password fields exist on the model);
/// passwords go to the DPAPI credential store. Exactly one account is the default.
/// </summary>
public sealed class SipAccountManager(Database db, ISecureCredentialStore credentials, ILogger<SipAccountManager> log) : ISipAccountManager
{
    private List<SipAccount> _accounts = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IReadOnlyList<SipAccount> Accounts => _accounts;
    public SipAccount? DefaultAccount => _accounts.FirstOrDefault(a => a.IsDefault && a.IsEnabled) ?? _accounts.FirstOrDefault(a => a.IsEnabled);
    public event EventHandler? AccountsChanged;

    public SipAccount? Find(Guid accountId) => _accounts.FirstOrDefault(a => a.Id == accountId);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var list = new List<SipAccount>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM accounts ORDER BY sort, rowid";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            try
            {
                if (JsonSerializer.Deserialize<SipAccount>(r.GetString(0), SettingsStore.Json) is { } a) list.Add(a);
            }
            catch (JsonException ex) { log.LogError(ex, "Skipping unreadable account row"); }
        }
        _accounts = list;
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<SipAccount> AddAsync(SipAccount account, string password, string? turnPassword = null)
    {
        Validate(account);
        await credentials.SetAsync(account.CredentialKey, password);
        if (!string.IsNullOrEmpty(turnPassword)) await credentials.SetAsync(account.TurnCredentialKey, turnPassword);
        await _gate.WaitAsync();
        try
        {
            if (_accounts.Count == 0) account.IsDefault = true;
            if (account.IsDefault) foreach (var a in _accounts) a.IsDefault = false;
            account.CreatedAt = account.UpdatedAt = DateTimeOffset.UtcNow;
            _accounts = [.. _accounts, account];
            await PersistAllAsync();
        }
        finally { _gate.Release(); }
        AccountsChanged?.Invoke(this, EventArgs.Empty);
        return account;
    }

    public async Task UpdateAsync(SipAccount account, string? newPassword = null, string? newTurnPassword = null)
    {
        Validate(account);
        if (!string.IsNullOrEmpty(newPassword)) await credentials.SetAsync(account.CredentialKey, newPassword);
        if (!string.IsNullOrEmpty(newTurnPassword)) await credentials.SetAsync(account.TurnCredentialKey, newTurnPassword);
        await _gate.WaitAsync();
        try
        {
            account.UpdatedAt = DateTimeOffset.UtcNow;
            _accounts = _accounts.Select(a => a.Id == account.Id ? account : a).ToList();
            if (account.IsDefault) foreach (var a in _accounts.Where(a => a.Id != account.Id)) a.IsDefault = false;
            await PersistAllAsync();
        }
        finally { _gate.Release(); }
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveAsync(Guid accountId)
    {
        var acc = Find(accountId);
        if (acc is null) return;
        await credentials.DeleteAsync(acc.CredentialKey);
        await credentials.DeleteAsync(acc.TurnCredentialKey);
        await _gate.WaitAsync();
        try
        {
            _accounts = _accounts.Where(a => a.Id != accountId).ToList();
            if (_accounts.Count > 0 && !_accounts.Any(a => a.IsDefault)) _accounts[0].IsDefault = true;
            await PersistAllAsync();
        }
        finally { _gate.Release(); }
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> FillVoicemailNumberAsync(Guid accountId, string number)
    {
        await _gate.WaitAsync();
        try
        {
            if (Find(accountId) is not { } a || !string.IsNullOrWhiteSpace(a.VoicemailNumber)) return false;
            a.VoicemailNumber = number;   // UpdatedAt stays: it is part of the registration fingerprint
            await PersistAllAsync();
        }
        finally { _gate.Release(); }
        AccountsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task SetOutgoingCallerIdAsync(Guid accountId, string? number)
    {
        await _gate.WaitAsync();
        try
        {
            if (Find(accountId) is not { } a || a.OutgoingCallerId == number) return;
            a.OutgoingCallerId = number;   // UpdatedAt stays (registration fingerprint)
            await PersistAllAsync();
        }
        finally { _gate.Release(); }
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetEnabledAsync(Guid accountId, bool enabled)
    {
        if (Find(accountId) is not { } a) return;
        a.IsEnabled = enabled;
        await UpdateAsync(a);
    }

    public async Task SetDefaultAsync(Guid accountId)
    {
        if (Find(accountId) is not { } a) return;
        a.IsDefault = true;
        await UpdateAsync(a);
    }

    private async Task PersistAllAsync()
    {
        await using var c = await db.OpenAsync();
        await using var tx = c.BeginTransaction();
        await using (var del = c.CreateCommand()) { del.Transaction = tx; del.CommandText = "DELETE FROM accounts"; await del.ExecuteNonQueryAsync(); }
        var i = 0;
        foreach (var a in _accounts)
        {
            await using var ins = c.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO accounts(id,json,sort) VALUES($id,$j,$s)";
            ins.Parameters.AddWithValue("$id", a.Id.ToString());
            ins.Parameters.AddWithValue("$j", JsonSerializer.Serialize(a, SettingsStore.Json));
            ins.Parameters.AddWithValue("$s", i++);
            await ins.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    private static void Validate(SipAccount a)
    {
        if (string.IsNullOrWhiteSpace(a.Username)) throw new ArgumentException("username-required");
        if (string.IsNullOrWhiteSpace(a.Domain)) throw new ArgumentException("domain-required");
        if (a.Domain.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or '"' or '@' or '/')) throw new ArgumentException("domain-invalid");
        if (a.Username.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '@')) throw new ArgumentException("username-invalid");
        if (a.RequireTls && a.Transport is not (SipTransport.Tls or SipTransport.Wss)) throw new ArgumentException("tls-required");
    }
}
