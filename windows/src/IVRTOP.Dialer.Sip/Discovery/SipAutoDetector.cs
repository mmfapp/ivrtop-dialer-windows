using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Sip.Discovery;

public enum DetectionStage { LocatingServer, CheckingConnection, SigningIn, Connected, ServerNotFound, Unreachable, BadCredentials, TlsRequiredButUnavailable, Failed }

public sealed record DetectionProgress(DetectionStage Stage, string? Detail = null);

public sealed record DetectionCandidate(SipTransport Transport, string Host, int Port, string Source);

public sealed record DetectionResult(bool Success, DetectionStage Stage, DetectionCandidate? Working, int StatusCode, IReadOnlyList<string> Diagnostics);

/// <summary>
/// "Just domain + user + password" onboarding:
///   1. DNS (A/AAAA) + SRV (_sips._tcp, _sip._tcp, _sip._udp)
///   2. Network reachability per candidate (TCP connect / TLS handshake with full certificate
///      validation / UDP OPTIONS ping)
///   3. Controlled REGISTER through the real engine, best transport first (TLS → TCP → UDP)
///   4. Returns the configuration that actually worked.
/// Safety:
///   - At most <see cref="MaxRegisterAttempts"/> REGISTERs per detection run (Fail2Ban-friendly);
///     a 401/403 stops immediately - wrong credentials don't get better on another transport.
///   - When <c>requireTls</c> is set, non-TLS candidates are never tried (no silent downgrade).
///   - Certificate errors are reported, never bypassed.
/// </summary>
public sealed class SipAutoDetector(ISipEngine engine, IDeviceIdentity device, ILogger<SipAutoDetector> log)
{
    public const int MaxRegisterAttempts = 2;

    public async Task<DetectionResult> DetectAsync(string domainInput, string username, string password, string? authUsername,
        bool requireTls, IProgress<DetectionProgress>? progress, CancellationToken ct)
    {
        var diag = new List<string>();
        void D(string s) { diag.Add($"{DateTime.Now:HH:mm:ss} {s}"); log.LogInformation("[autodetect] {Line}", s); }

        var (domain, explicitPort) = SplitHostPort(domainInput.Trim());
        if (domain.Length == 0) return new(false, DetectionStage.ServerNotFound, null, 0, diag);

        // ---- 1. DNS ----
        progress?.Report(new(DetectionStage.LocatingServer, domain));
        var candidates = new List<DetectionCandidate>();
        try
        {
            if (explicitPort is null)
            {
                foreach (var (svc, tp) in new[] { ("_sips._tcp.", SipTransport.Tls), ("_sip._tcp.", SipTransport.Tcp), ("_sip._udp.", SipTransport.Udp) })
                {
                    var srv = await DnsSrvResolver.QueryAsync(svc + domain, ct);
                    D($"SRV {svc}{domain}: {(srv.Count == 0 ? "none" : string.Join(", ", srv.Select(s => $"{s.Target}:{s.Port}")))}");
                    candidates.AddRange(srv.Select(s => new DetectionCandidate(tp, s.Target, s.Port, "srv")));
                }
            }
            var addrs = await Dns.GetHostAddressesAsync(domain, ct);
            D($"A/AAAA {domain}: {string.Join(", ", addrs.Select(a => a.ToString()))}");
        }
        catch (SocketException ex)
        {
            D($"DNS failed: {ex.SocketErrorCode}");
            if (candidates.Count == 0) return new(false, DetectionStage.ServerNotFound, null, 0, diag);
        }

        if (explicitPort is int p)
        {
            candidates.Add(new(SipTransport.Tls, domain, p, "explicit"));
            candidates.Add(new(SipTransport.Tcp, domain, p, "explicit"));
            candidates.Add(new(SipTransport.Udp, domain, p, "explicit"));
        }
        if (!candidates.Any(c => c.Transport == SipTransport.Tls)) candidates.Add(new(SipTransport.Tls, domain, 5061, "default"));
        if (!candidates.Any(c => c.Transport == SipTransport.Tcp)) candidates.Add(new(SipTransport.Tcp, domain, 5060, "default"));
        if (!candidates.Any(c => c.Transport == SipTransport.Udp)) candidates.Add(new(SipTransport.Udp, domain, 5060, "default"));
        if (requireTls) candidates.RemoveAll(c => c.Transport != SipTransport.Tls);

        // ---- 2. reachability ----
        progress?.Report(new(DetectionStage.CheckingConnection));
        var reachable = new List<DetectionCandidate>();
        foreach (var c in candidates.OrderBy(c => c.Transport switch { SipTransport.Tls => 0, SipTransport.Tcp => 1, _ => 2 }))
        {
            ct.ThrowIfCancellationRequested();
            var ok = c.Transport switch
            {
                SipTransport.Tls => await ProbeTlsAsync(c, D, ct),
                SipTransport.Tcp => await ProbeTcpAsync(c, D, ct),
                _ => await ProbeUdpOptionsAsync(c, D, ct),
            };
            if (ok) reachable.Add(c);
        }
        if (reachable.Count == 0)
            return new(false, requireTls ? DetectionStage.TlsRequiredButUnavailable : DetectionStage.Unreachable, null, 0, diag);

        // ---- 3. controlled REGISTER ----
        progress?.Report(new(DetectionStage.SigningIn));
        var attempts = 0;
        foreach (var c in reachable.DistinctBy(x => x.Transport))
        {
            if (attempts++ >= MaxRegisterAttempts) break;
            var (code, ok) = await TryRegisterAsync(c, domain, username, password, authUsername, D, ct);
            if (ok)
            {
                progress?.Report(new(DetectionStage.Connected));
                return new(true, DetectionStage.Connected, c, code, diag);
            }
            if (code is 401 or 403 or 407)
                return new(false, DetectionStage.BadCredentials, c, code, diag);
        }
        return new(false, DetectionStage.Failed, null, 0, diag);
    }

    private async Task<(int Code, bool Ok)> TryRegisterAsync(DetectionCandidate c, string domain, string user, string password, string? authUser,
        Action<string> D, CancellationToken ct)
    {
        if (!engine.IsRunning) { D("engine not running"); return (0, false); }
        var probe = new SipAccount
        {
            DisplayName = user,
            Username = user,
            AuthUsername = authUser,
            Domain = domain,
            Registrar = c.Source == "srv" || c.Port is not (5060 or 5061) ? $"{c.Host}:{c.Port}" : null,
            Transport = c.Transport,
            RegistrationExpirySeconds = 120,
            Srtp = c.Transport == SipTransport.Tls ? SrtpMode.Optional : SrtpMode.Disabled,
        };
        var cfg = SipUriUtil.BuildConfig(probe, password, null, device.InstanceId);
        var tcs = new TaskCompletionSource<RegistrationChangedEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = -1;
        void OnEvent(object? s, SipEngineEvent e)
        {
            if (e is RegistrationChangedEvent r && r.AccountHandle == Volatile.Read(ref handle) && r.StatusCode >= 200) tcs.TrySetResult(r);
        }

        engine.EventRaised += OnEvent;
        try
        {
            handle = await engine.AddAccountAsync(cfg);
            await engine.SetRegistrationAsync(handle, true);
            var r = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            D($"REGISTER via {c.Transport} {c.Host}:{c.Port} → {r.StatusCode} {r.Reason}");
            return (r.StatusCode, r.IsActive);
        }
        catch (TimeoutException) { D($"REGISTER via {c.Transport} timed out"); return (408, false); }
        catch (Exception ex) { D($"REGISTER via {c.Transport} failed: {ex.Message}"); return (0, false); }
        finally
        {
            engine.EventRaised -= OnEvent;
            if (handle >= 0)
            {
                try { await engine.SetRegistrationAsync(handle, false); } catch { }
                try { await engine.RemoveAccountAsync(handle); } catch { }
            }
        }
    }

    private static async Task<bool> ProbeTcpAsync(DetectionCandidate c, Action<string> D, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            await tcp.ConnectAsync(c.Host, c.Port, cts.Token);
            D($"TCP {c.Host}:{c.Port} reachable");
            return true;
        }
        catch (Exception ex) { D($"TCP {c.Host}:{c.Port} unreachable ({ex.GetType().Name})"); return false; }
    }

    private static async Task<bool> ProbeTlsAsync(DetectionCandidate c, Action<string> D, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            await tcp.ConnectAsync(c.Host, c.Port, cts.Token);
            await using var ssl = new SslStream(tcp.GetStream(), false); // default validation - never trust-all
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = c.Host }, cts.Token);
            D($"TLS {c.Host}:{c.Port} OK ({ssl.SslProtocol}, cert {ssl.RemoteCertificate?.Subject})");
            return true;
        }
        catch (System.Security.Authentication.AuthenticationException ex) { D($"TLS {c.Host}:{c.Port} certificate rejected: {ex.Message}"); return false; }
        catch (Exception ex) { D($"TLS {c.Host}:{c.Port} unreachable ({ex.GetType().Name})"); return false; }
    }

    private static async Task<bool> ProbeUdpOptionsAsync(DetectionCandidate c, Action<string> D, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(c.Host, c.Port);
            var local = (IPEndPoint)udp.Client.LocalEndPoint!;
            var branch = "z9hG4bK" + Guid.NewGuid().ToString("N")[..16];
            var callId = Guid.NewGuid().ToString("N");
            var msg = $"OPTIONS sip:{c.Host} SIP/2.0\r\nVia: SIP/2.0/UDP {local.Address}:{local.Port};branch={branch};rport\r\n" +
                      $"Max-Forwards: 70\r\nFrom: <sip:probe@{c.Host}>;tag={callId[..8]}\r\nTo: <sip:{c.Host}>\r\nCall-ID: {callId}\r\n" +
                      "CSeq: 1 OPTIONS\r\nUser-Agent: IVRTOP-Dialer\r\nContent-Length: 0\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(msg);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            await udp.SendAsync(bytes, cts.Token);
            var res = await udp.ReceiveAsync(cts.Token);
            var ok = Encoding.ASCII.GetString(res.Buffer).StartsWith("SIP/2.0", StringComparison.Ordinal);
            D($"UDP OPTIONS {c.Host}:{c.Port} → {(ok ? "response" : "garbage")}");
            return ok;
        }
        catch (Exception ex) { D($"UDP {c.Host}:{c.Port} no response ({ex.GetType().Name})"); return false; }
    }

    internal static (string Host, int? Port) SplitHostPort(string s)
    {
        s = s.Replace("sip:", "", StringComparison.OrdinalIgnoreCase).Replace("sips:", "", StringComparison.OrdinalIgnoreCase).Trim('/');
        if (s.StartsWith('['))
        {
            var end = s.IndexOf(']');
            if (end < 0) return (s, null);
            var host = s[1..end];
            return s.Length > end + 2 && int.TryParse(s[(end + 2)..], out var p6) ? (host, p6) : (host, null);
        }
        var colon = s.LastIndexOf(':');
        if (colon > 0 && s.IndexOf(':') == colon && int.TryParse(s[(colon + 1)..], out var port) && port is > 0 and < 65536)
            return (s[..colon], port);
        return (s, null);
    }
}
