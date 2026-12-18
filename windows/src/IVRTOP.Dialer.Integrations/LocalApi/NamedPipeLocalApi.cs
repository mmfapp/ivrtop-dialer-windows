using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Data;
using IVRTOP.Dialer.Security;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Integrations.LocalApi;

/// <summary>
/// Local integration API over a Windows Named Pipe: \\.\pipe\ivrtop-dialer-&lt;user SID&gt;
/// Why a pipe and not HTTP: no TCP port → not reachable from browsers (no CSRF / DNS-rebinding
/// surface) or from the network; the ACL grants access to the current user only.
///
/// Protocol: UTF-8 JSON, one message per line (see docs/LOCAL_API.md).
///   → {"id":1,"method":"hello","params":{"clientId":"acme-crm","name":"Acme CRM","token":"..."}}
///   ← {"id":1,"result":{"token":"..."}}      (token returned ONCE, after the user approves the client)
/// Every other method requires a successful hello. Auto-dial needs the explicit "allow auto-dial"
/// permission granted by the user; otherwise call.make only pre-fills the dialer.
/// SIP passwords / tokens are never exposed by any method.
/// </summary>
public sealed class NamedPipeLocalApi(
    ICallManager calls,
    IRegistrationManager registration,
    ISipAccountManager accounts,
    IAppEventHub events,
    LocalApiClientRepository clients,
    IIntegrationHost host,
    ILogger<NamedPipeLocalApi> log) : ILocalIntegrationService
{
    private const int MaxMessageBytes = 64 * 1024;
    private const int MaxConnections = 8;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<Guid, Session> _sessions = new();

    public bool IsRunning => _cts is { IsCancellationRequested: false };
    public static string PipeName => $"ivrtop-dialer-{WindowsIdentity.GetCurrent().User!.Value}";

    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        events.Published += OnAppEvent;
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);   // the loop watches _cts itself
        log.LogInformation("Local API listening on \\\\.\\pipe\\{Pipe}", PipeName);
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        events.Published -= OnAppEvent;
        _cts?.Cancel();
        foreach (var s in _sessions.Values) s.Dispose();
        _sessions.Clear();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(ct);
                if (_sessions.Count >= MaxConnections) { pipe.Dispose(); continue; }
                var session = new Session(pipe, ClientProcessPath(pipe));
                _sessions[session.Id] = session;
                _ = Task.Run(() => ServeAsync(session, ct), CancellationToken.None);   // ServeAsync watches ct itself
            }
            catch (OperationCanceledException) { pipe?.Dispose(); break; }
            catch (Exception ex)
            {
                pipe?.Dispose();
                log.LogWarning(ex, "Local API accept failed");
                await Task.Delay(1000, ct).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var sec = new PipeSecurity();
        var me = WindowsIdentity.GetCurrent().User!;
        sec.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        // Explicitly deny network logons (defense in depth against remote pipe access over SMB).
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, MaxConnections, PipeTransmissionMode.Byte,
            // CurrentUserOnly also verifies the client's user on connect; the NETWORK deny ACE blocks SMB access.
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            4096, 4096, sec);
    }

    private async Task ServeAsync(Session s, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(s.Pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            while (!ct.IsCancellationRequested && s.Pipe.IsConnected)
            {
                var line = await ReadLineLimitedAsync(reader, ct);
                if (line is null) break;
                if (!s.RateOk()) { await s.SendAsync(Error(null, "rate_limited")); continue; }
                JsonObject? msg;
                try { msg = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { await s.SendAsync(Error(null, "bad_json")); continue; }
                if (msg is null) continue;
                var id = msg["id"]?.DeepClone();
                var method = msg["method"]?.GetValue<string>() ?? "";
                var p = msg["params"] as JsonObject ?? new JsonObject();
                try
                {
                    var result = await DispatchAsync(s, method, p);
                    await s.SendAsync(new JsonObject { ["id"] = id, ["result"] = result });
                }
                catch (ApiException ex) { await s.SendAsync(Error(id, ex.Code)); }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "Local API method {Method} failed", method);
                    await s.SendAsync(Error(id, "internal_error"));
                }
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        finally
        {
            _sessions.TryRemove(s.Id, out _);
            s.Dispose();
        }
    }

    private async Task<JsonNode?> DispatchAsync(Session s, string method, JsonObject p)
    {
        if (method == "hello") return await HelloAsync(s, p);
        if (s.Client is null) throw new ApiException("unauthorized");
        var c = s.Client;

        switch (method)
        {
            case "dialer.open":
                await host.ShowDialerAsync(null, null);
                return new JsonObject { ["ok"] = true };

            case "dialer.prefill":
            {
                var number = Number(p);
                await host.ShowDialerAsync(number, AccountId(p));
                return new JsonObject { ["ok"] = true };
            }

            case "call.make":
            {
                var number = Number(p);
                if (!c.AllowAutoDial)
                {
                    // Not authorized to dial silently: pre-fill and let the user press "Call".
                    await host.ShowDialerAsync(number, AccountId(p));
                    return new JsonObject { ["placed"] = false, ["reason"] = "user_confirmation_required" };
                }
                var session = await calls.DialAsync(number, AccountId(p));
                return new JsonObject { ["placed"] = true, ["callId"] = session.Id.ToString() };
            }

            case "call.hangup":
            {
                if (!c.AllowAutoDial) throw new ApiException("forbidden");
                var id = Guid.TryParse(p["callId"]?.GetValue<string>(), out var g) ? g : throw new ApiException("bad_call_id");
                await calls.HangupAsync(id);
                return new JsonObject { ["ok"] = true };
            }

            case "accounts.status":
            {
                var arr = new JsonArray();
                foreach (var a in accounts.Accounts)
                {
                    var st = registration.GetStatus(a.Id);
                    arr.Add(new JsonObject
                    {
                        ["accountId"] = a.Id.ToString(), ["name"] = a.DisplayName, ["number"] = a.PhoneNumber,
                        ["state"] = st.State.ToString(), ["isDefault"] = a.IsDefault,
                    });
                }
                return arr;
            }

            case "calls.list":
            {
                var arr = new JsonArray();
                foreach (var x in calls.Calls)
                    arr.Add(new JsonObject
                    {
                        ["callId"] = x.Id.ToString(), ["direction"] = x.Direction == CallDirection.Incoming ? "in" : "out",
                        ["remote"] = x.RemoteNumber, ["name"] = x.RemoteDisplayName, ["state"] = x.State.ToString(),
                        ["accountId"] = x.AccountId.ToString(), ["durationSec"] = (int)x.Elapsed.TotalSeconds,
                    });
                return arr;
            }

            case "contact.show":
                await host.ShowContactAsync(Number(p));
                return new JsonObject { ["ok"] = true };

            case "events.subscribe":
                if (!c.AllowEvents) throw new ApiException("forbidden");
                s.Subscribed = true;
                return new JsonObject { ["ok"] = true, ["events"] = new JsonArray(EventNames.Select(e => (JsonNode)e).ToArray()) };

            default:
                throw new ApiException("unknown_method");
        }
    }

    private async Task<JsonNode?> HelloAsync(Session s, JsonObject p)
    {
        var clientId = p["clientId"]?.GetValue<string>() ?? "";
        var name = p["name"]?.GetValue<string>() ?? clientId;
        var token = p["token"]?.GetValue<string>();
        if (clientId.Length is < 3 or > 64 || !clientId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            throw new ApiException("bad_client_id");
        if (name.Length > 80) name = name[..80];

        var known = (await clients.GetAllAsync()).FirstOrDefault(x => x.ClientId == clientId);
        if (known is not null && token is not null && TokenHash.FixedTimeEqualsHex(known.TokenHash, TokenHash.Sha256Hex(token)))
        {
            known.LastSeenAt = DateTimeOffset.UtcNow;
            await clients.UpsertAsync(known);
            s.Client = known;
            return new JsonObject { ["authenticated"] = true, ["allowAutoDial"] = known.AllowAutoDial };
        }
        if (s.PairingAttempts++ >= 1) throw new ApiException("pairing_limit"); // one approval prompt per connection

        // New / unknown client (or wrong token): ask the user. Prompts are user-visible, so a hostile
        // local process cannot silently obtain access.
        var (approved, autoDial) = await host.RequestClientApprovalAsync(clientId, name, s.ProcessPath);
        if (!approved) throw new ApiException("denied");
        var newToken = TokenHash.NewToken();
        var client = new LocalApiClient
        {
            ClientId = clientId, DisplayName = name, TokenHash = TokenHash.Sha256Hex(newToken),
            AllowAutoDial = autoDial, AllowEvents = true, ApprovedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow,
        };
        await clients.UpsertAsync(client);
        s.Client = client;
        return new JsonObject { ["authenticated"] = true, ["token"] = newToken, ["allowAutoDial"] = autoDial };
    }

    private static readonly string[] EventNames =
    [
        AppEventNames.CallIncoming, AppEventNames.CallRinging, AppEventNames.CallAnswered, AppEventNames.CallEnded,
        AppEventNames.CallMissed, AppEventNames.CallFailed, AppEventNames.AccountRegistered, AppEventNames.AccountDisconnected, AppEventNames.DndChanged,
    ];

    private void OnAppEvent(object? sender, AppEvent e)
    {
        var data = new JsonObject();
        foreach (var (k, v) in e.Data) data[k] = v;
        var msg = new JsonObject { ["event"] = e.Name, ["at"] = e.At.ToString("O"), ["data"] = data };
        foreach (var s in _sessions.Values.Where(x => x.Subscribed && x.Client?.AllowEvents == true))
            _ = s.SendAsync(msg);
    }

    private static string Number(JsonObject p)
    {
        var t = PhoneNumberNormalizer.Parse(p["number"]?.GetValue<string>());
        if (t.Kind is DialTargetKind.Empty or DialTargetKind.Invalid) throw new ApiException("bad_number");
        return t.Value;
    }

    private static Guid? AccountId(JsonObject p) => Guid.TryParse(p["accountId"]?.GetValue<string>(), out var g) ? g : null;

    private static JsonObject Error(JsonNode? id, string code) => new() { ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code } };

    private static async Task<string?> ReadLineLimitedAsync(StreamReader r, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[1];
        while (true)
        {
            var n = await r.ReadAsync(buf.AsMemory(), ct);
            if (n == 0) return sb.Length > 0 ? sb.ToString() : null;
            if (buf[0] == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append(buf[0]);
            if (sb.Length > MaxMessageBytes) throw new IOException("message too large");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(nint pipe, out uint processId);

    private static string? ClientProcessPath(NamedPipeServerStream pipe)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) return null;
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            return proc.MainModule?.FileName;
        }
        catch { return null; }
    }

    private sealed class ApiException(string code) : Exception(code) { public string Code { get; } = code; }

    private sealed class Session(NamedPipeServerStream pipe, string? processPath) : IDisposable
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private readonly Queue<DateTime> _requests = new();
        public Guid Id { get; } = Guid.NewGuid();
        public NamedPipeServerStream Pipe { get; } = pipe;
        public string? ProcessPath { get; } = processPath;
        public LocalApiClient? Client { get; set; }
        public bool Subscribed { get; set; }
        public int PairingAttempts { get; set; }

        public bool RateOk()
        {
            var now = DateTime.UtcNow;
            while (_requests.Count > 0 && now - _requests.Peek() > TimeSpan.FromSeconds(1)) _requests.Dequeue();
            if (_requests.Count >= 20) return false;
            _requests.Enqueue(now);
            return true;
        }

        public async Task SendAsync(JsonNode msg)
        {
            var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString() + "\n");
            await _write.WaitAsync();
            try { if (Pipe.IsConnected) await Pipe.WriteAsync(bytes); await Pipe.FlushAsync(); }
            catch (IOException) { }
            finally { _write.Release(); }
        }

        public void Dispose()
        {
            try { Pipe.Dispose(); } catch { }
            _write.Dispose();
        }
    }
}
