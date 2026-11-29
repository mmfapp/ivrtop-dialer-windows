using IVRTOP.Dialer.App.Views;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Integrations;
using IVRTOP.Dialer.Integrations.ClickToCall;
using IVRTOP.Dialer.Security;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Sources;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// EXE channel updates via Velopack (MIT): delta packages over HTTPS from the IVRTOP release feed.
/// Integrity: Velopack verifies package SHA256 against the feed; the feed itself is pinned by a
/// detached ECDSA signature (releases.{channel}.json.sig) verified with the embedded public key, and
/// the binaries are Authenticode-signed (checked by Windows/SmartScreen and by AuthenticodeVerifier).
/// Updates are never applied during an active call. MSIX builds update via App Installer / Store instead.
/// </summary>
public sealed class VelopackUpdateService(ISettingsStore settings, ICallManager calls, HttpClient http, ILogger<VelopackUpdateService> log) : IUpdateService
{
    private const string FeedBase = "https://ivr.top/dialer/windows/releases";
    private UpdateManager? _mgr;
    private Velopack.UpdateInfo? _pending;

    public bool IsSupported => Manager?.IsInstalled == true;
    public string CurrentVersion => Manager?.CurrentVersion?.ToString() ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";

    private UpdateManager? Manager
    {
        get
        {
            if (_mgr is not null) return _mgr;
            try
            {
                var channel = settings.Current.UpdateChannel == "beta" ? "beta" : "stable";
                _mgr = new UpdateManager(new SimpleWebSource($"{FeedBase}/{channel}"), new UpdateOptions { ExplicitChannel = $"win-{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}-{channel}" });
            }
            catch (Exception ex) { log.LogDebug(ex, "Velopack not available (dev / MSIX build)"); }
            return _mgr;
        }
    }

    public async Task<Core.Abstractions.UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (!IsSupported) return null;
        if (!await FeedSignatureValidAsync(ct)) { log.LogWarning("Update feed signature invalid - ignoring update feed"); return null; }
        _pending = await Manager!.CheckForUpdatesAsync();
        if (_pending is null) return null;
        var t = _pending.TargetFullRelease;
        return new Core.Abstractions.UpdateInfo(t.Version.ToString(), t.NotesMarkdown, false, t.Size);
    }

    public async Task DownloadAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (_pending is null) await CheckAsync(ct);
        if (_pending is null) return;
        await Manager!.DownloadUpdatesAsync(_pending, p => progress?.Report(p), cancelToken: ct);
    }

    public Task<bool> ApplyAndRestartAsync()
    {
        if (_pending is null || Manager is null) return Task.FromResult(false);
        if (calls.Calls.Count > 0) return Task.FromResult(false); // never interrupt a call
        Manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
        return Task.FromResult(true);
    }

    private async Task<bool> FeedSignatureValidAsync(CancellationToken ct)
    {
        try
        {
            var channel = settings.Current.UpdateChannel == "beta" ? "beta" : "stable";
            var envelope = await http.GetStringAsync($"{FeedBase}/{channel}/feed-manifest.signed.json", ct);
            var env = SignedEnvelope.TryParse(envelope);
            return env is not null && env.TryVerify(new SignatureVerifier(), out _);
        }
        catch (Exception ex) { log.LogInformation("Could not verify update feed: {Error}", ex.Message); return false; }
    }
}

/// <summary>Install / update / uninstall hooks (Velopack) and settings-driven registration.</summary>
public static class FirstRunTasks
{
    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "IVRTOP.Dialer.exe");

    public static void Run(bool isUpdate)
    {
#if UNPACKAGED
        ProtocolRegistration.RegisterForCurrentUser(ExePath); // re-run on update: exe path changes between versions
        if (!isUpdate) ProtocolRegistration.SetStartWithWindows(true, ExePath);
#endif
    }

    public static void Uninstall()
    {
#if UNPACKAGED
        ProtocolRegistration.UnregisterForCurrentUser();
        ProtocolRegistration.SetStartWithWindows(false, ExePath);
        // User data is kept unless the uninstaller was told to purge (see installer/INSTALLER.md).
        if (Environment.GetEnvironmentVariable("IVRTOP_PURGE_DATA") == "1") AppPaths.PurgeAll();
#endif
    }

    public static async void SetAutoStart(bool enabled)
    {
#if UNPACKAGED
        ProtocolRegistration.SetStartWithWindows(enabled, ExePath);
#else
        var task = await Windows.ApplicationModel.StartupTask.GetAsync("IVRTOPDialerStartup");
        if (enabled) await task.RequestEnableAsync(); else task.Disable();
#endif
        await Task.CompletedTask;
    }
}

/// <summary>UI-side implementation of the integration callbacks (approval dialog, screen-pop launch).</summary>
public sealed class IntegrationHost(IUiDispatcher ui, WindowManager windows, ActivationRouter router, ILocalizer loc) : IIntegrationHost
{
    public async Task<(bool Approved, bool AllowAutoDial)> RequestClientApprovalAsync(string clientId, string displayName, string? processPath)
    {
        var result = (false, false);
        await ui.InvokeAsync(async () =>
        {
            var main = windows.ShowMain();
            result = await ApprovalDialog.ShowAsync(main.Content.XamlRoot, loc, displayName, clientId, processPath);
        });
        return result;
    }

    public Task ShowDialerAsync(string? prefillNumber, Guid? accountId) => ui.InvokeAsync(() =>
    {
        if (prefillNumber is null) windows.ShowMain("dialer");
        else router.ShowDialerWith(prefillNumber, accountId, "local-api");
        return Task.CompletedTask;
    });

    public Task ShowContactAsync(string number) => ui.InvokeAsync(() =>
    {
        windows.ShowMain("contacts").SearchContacts(number);
        return Task.CompletedTask;
    });

    public async Task<bool> LaunchUriAsync(Uri uri)
    {
        var ok = false;
        await ui.InvokeAsync(async () => ok = await global::Windows.System.Launcher.LaunchUriAsync(uri));
        return ok;
    }
}
