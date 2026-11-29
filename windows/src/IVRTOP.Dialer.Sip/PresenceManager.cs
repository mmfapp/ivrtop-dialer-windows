using System.Collections.Concurrent;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Sip;

/// <summary>
/// BLF / presence board. Subscribes (SUBSCRIBE presence, PIDF) to each extension on the account's
/// PBX. Asterisk maps device state → PIDF notes (Ready / On the phone / Ringing / On hold / Unavailable),
/// which the native layer converts to <see cref="BlfState"/>. Only active when FeatureFlags.Blf is true.
/// </summary>
public sealed class PresenceManager(ISipEngine engine, ISipAccountManager accounts, IRegistrationManager registration, ILogger<PresenceManager> log) : IDisposable
{
    private readonly ConcurrentDictionary<int, ExtensionEntry> _byBuddy = new();
    private bool _attached;

    public event EventHandler<ExtensionEntry>? Changed;
    public IReadOnlyList<ExtensionEntry> Entries => _byBuddy.Values.OrderBy(e => e.Extension, StringComparer.Ordinal).ToArray();

    public async Task SubscribeAsync(Guid accountId, IEnumerable<ExtensionEntry> extensions)
    {
        if (!_attached) { engine.EventRaised += OnEvent; _attached = true; }
        var acc = accounts.Find(accountId);
        if (acc is null || !registration.TryGetEngineHandle(accountId, out var accHandle)) return;
        if (acc.Managed is { } m && !m.Features.Blf) return;

        await UnsubscribeAsync(accountId);
        foreach (var ext in extensions.Take(200))
        {
            if (!ext.Extension.All(c => char.IsAsciiLetterOrDigit(c) || c is '*' or '#' or '-' or '_' or '.')) continue;
            try
            {
                var uri = $"sip:{ext.Extension}@{SipUriUtil.HostPort(acc)}{SipUriUtil.TransportParam(acc.Transport)}";
                var id = await engine.SubscribePresenceAsync(accHandle, uri);
                ext.AccountId = accountId;
                _byBuddy[id] = ext;
            }
            catch (Exception ex) { log.LogWarning("BLF subscribe {Ext} failed: {Error}", ext.Extension, ex.Message); }
        }
    }

    public async Task UnsubscribeAsync(Guid accountId)
    {
        foreach (var (id, e) in _byBuddy.Where(kv => kv.Value.AccountId == accountId).ToArray())
        {
            _byBuddy.TryRemove(id, out _);
            try { await engine.UnsubscribePresenceAsync(id); } catch { }
        }
    }

    private void OnEvent(object? sender, SipEngineEvent e)
    {
        if (e is PresenceEvent p && _byBuddy.TryGetValue(p.BuddyHandle, out var entry))
        {
            entry.State = p.State;
            Changed?.Invoke(this, entry);
        }
    }

    public void Dispose()
    {
        if (_attached) engine.EventRaised -= OnEvent;
    }
}
