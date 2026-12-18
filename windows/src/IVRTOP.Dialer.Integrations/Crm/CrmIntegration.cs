using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Integrations;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Integrations.Crm;

/// <summary>
/// CRM hooks driven by call events:
///  - open a templated https URL (screen-pop) on ringing / answer, only to allow-listed hosts
///  - signed webhooks (HMAC-SHA256 over "timestamp.body") on call start / end
/// Payloads never include secrets. Webhook calls are fire-and-forget with a short timeout so a slow
/// CRM can never delay call handling.
/// </summary>
public sealed class CrmIntegration : IDisposable
{
    private readonly IAppEventHub _events;
    private readonly ISettingsStore _settings;
    private readonly ISecureCredentialStore _credentials;
    private readonly IIntegrationHost _host;
    private readonly HttpClient _http;
    private readonly ILogger<CrmIntegration> _log;

    public CrmIntegration(IAppEventHub events, ISettingsStore settings, ISecureCredentialStore credentials, IIntegrationHost host, HttpClient http, ILogger<CrmIntegration> log)
    {
        _events = events; _settings = settings; _credentials = credentials; _host = host; _http = http; _log = log;
        _http.Timeout = TimeSpan.FromSeconds(5);
        _events.Published += OnEvent;
    }

    private async void OnEvent(object? sender, AppEvent e)
    {
        var crm = _settings.Current.Crm;
        try
        {
            var openNow = (crm.OpenUrlOn == CrmTrigger.OnRinging && e.Name == AppEventNames.CallIncoming)
                       || (crm.OpenUrlOn == CrmTrigger.OnAnswer && e.Name == AppEventNames.CallAnswered && e.Data.GetValueOrDefault("direction") == "in");
            if (openNow && crm.UrlTemplate is { Length: > 0 } tpl)
            {
                var vars = new Dictionary<string, string?>
                {
                    ["caller"] = e.Data.GetValueOrDefault("remote"),
                    ["callee"] = e.Data.GetValueOrDefault("accountUser"),
                    ["remote"] = e.Data.GetValueOrDefault("remote"),
                    ["name"] = e.Data.GetValueOrDefault("name"),
                    ["callId"] = e.Data.GetValueOrDefault("sipCallId") ?? e.Data.GetValueOrDefault("callId"),
                    ["account"] = e.Data.GetValueOrDefault("account"),
                    ["accountUser"] = e.Data.GetValueOrDefault("accountUser"),
                    ["direction"] = e.Data.GetValueOrDefault("direction"),
                    ["timestamp"] = e.At.ToString("O"),
                };
                var uri = UrlTemplate.Expand(tpl, vars, crm.AllowedHosts);
                if (uri is not null) await _host.LaunchUriAsync(uri);
                else _log.LogWarning("CRM URL template rejected (host not allowed or invalid)");
            }

            var hook = (crm.WebhookOnStart && e.Name is AppEventNames.CallIncoming or AppEventNames.CallAnswered)
                    || (crm.WebhookOnEnd && e.Name is AppEventNames.CallEnded or AppEventNames.CallMissed or AppEventNames.CallFailed);
            if (hook && crm.WebhookUrl is { Length: > 0 } url) await SendWebhookAsync(url, crm, e);
        }
        catch (Exception ex) { _log.LogWarning(ex, "CRM integration error"); }
    }

    private async Task SendWebhookAsync(string url, CrmSettings crm, AppEvent e)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !UrlTemplate.IsHostAllowed(uri.Host, crm.AllowedHosts))
        {
            _log.LogWarning("Webhook URL rejected: https + allow-listed host required");
            return;
        }
        var body = JsonSerializer.Serialize(new { @event = e.Name, at = e.At, data = e.Data });
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("IVRTOP-Dialer", "1.0"));
        req.Headers.Add("X-IVRTOP-Event", e.Name);
        req.Headers.Add("X-IVRTOP-Timestamp", ts);
        var secret = await _credentials.GetAsync(CrmSettings.WebhookSecretKey);
        if (!string.IsNullOrEmpty(secret))
        {
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{ts}.{body}"));
            req.Headers.Add("X-IVRTOP-Signature", "sha256=" + Convert.ToHexString(mac).ToLowerInvariant());
        }
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) _log.LogInformation("Webhook {Event} → {Status}", e.Name, (int)resp.StatusCode);
    }

    public void Dispose() => _events.Published -= OnEvent;
}
