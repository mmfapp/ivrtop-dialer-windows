using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Audio;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Infrastructure;
using IVRTOP.Dialer.Infrastructure.Data;
using IVRTOP.Dialer.Infrastructure.Logging;
using IVRTOP.Dialer.Integrations;
using IVRTOP.Dialer.Integrations.Crm;
using IVRTOP.Dialer.Integrations.Headsets;
using IVRTOP.Dialer.Integrations.LocalApi;
using IVRTOP.Dialer.Notifications;
using IVRTOP.Dialer.Security;
using IVRTOP.Dialer.Sip;
using IVRTOP.Dialer.Sip.Discovery;
using IVRTOP.Dialer.Sip.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Globalization;

namespace IVRTOP.Dialer.App;

/// <summary>
/// Composition root and process lifetime. Startup is split in two:
///   - synchronous, fast: settings, DB migration, language, tray icon, (optionally) main window
///   - background: SIP engine, accounts, registration, audio devices, integrations
/// so the window appears immediately and never waits for the network.
/// </summary>
public partial class App : Application
{
    public static new App? Current => (App?)Application.Current;
    public static IServiceProvider Services { get; private set; } = null!;

    private ILogger<App>? _log;
    private bool _exiting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            _log?.LogCritical(e.Exception, "Unhandled UI exception");
            e.Handled = true; // keep the phone alive; the error is logged and visible in diagnostics
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => _log?.LogCritical(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) => { _log?.LogError(e.Exception, "Unobserved task exception"); e.SetObserved(); };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = ConfigureServices();
        _log = Services.GetRequiredService<ILogger<App>>();
        _log.LogInformation("IVRTOP Dialer starting ({Version}, {Arch})", Services.GetRequiredService<IDeviceIdentity>().AppVersion, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);

        var settings = Services.GetRequiredService<ISettingsStore>();
        await settings.LoadAsync();
        ApplyLanguage(settings.Current.Language);
        await Services.GetRequiredService<Database>().MigrateAsync();
        await Services.GetRequiredService<ISipAccountManager>().LoadAsync();

        var activation = ParseActivation(AppInstance.GetCurrent().GetActivatedEventArgs());

        // These singletons capture the UI DispatcherQueue: resolve them here, on the UI thread,
        // before any background thread can be the first to request them.
        _ = Services.GetRequiredService<IUiDispatcher>();
        _ = Services.GetRequiredService<ShellViewModel>();
        _ = Services.GetRequiredService<CallsViewModel>();
        _ = Services.GetRequiredService<DialerViewModel>();

        Services.GetRequiredService<AppLockService>().Start();
        var windows = Services.GetRequiredService<WindowManager>();
        windows.Initialize();
        Services.GetRequiredService<ISystemTrayService>().Show();

        var startHidden = activation.Kind == ActivationKind.Background && settings.Current.StartMinimized;
        if (!startHidden)
        {
            if (settings.Current.StartInCompactMode) windows.ShowCompact(); else windows.ShowMain();
        }

        _ = Task.Run(StartBackgroundServicesAsync);
        await Services.GetRequiredService<ActivationRouter>().HandleAsync(activation);

#if PACKAGED
        // Microsoft Store install referrer: only a normal launch of the MSIX, after the window is shown.
        // The service checks the "handled" flag and the accounts itself, and never throws.
        if (activation.Kind == ActivationKind.OpenMain)
            _ = Services.GetRequiredService<StoreInstallSetup>().RunAsync();
#endif
    }

    private async Task StartBackgroundServicesAsync()
    {
        var log = _log!;
        try
        {
            Services.GetRequiredService<INotificationService>().Initialize();
            var settings = Services.GetRequiredService<ISettingsStore>().Current;
            var engine = Services.GetRequiredService<ISipEngine>();
            var accounts = Services.GetRequiredService<ISipAccountManager>().Accounts;
            try
            {
                await engine.StartAsync(new SipEngineOptions(
                    UserAgent: $"IVRTOP-Dialer/{Services.GetRequiredService<IDeviceIdentity>().AppVersion} (Windows)",
                    LogLevel: 4,
                    LogFilePath: null,
                    EnableIpv6: accounts.Any(a => a.IpVersion != Domain.IpVersionPreference.IPv4Only),
                    SipPort: 0,
                    NameServers: [],
                    StunServers: accounts.SelectMany(a => a.StunServers).Distinct().ToArray(),
                    Audio: settings.Audio));
                await engine.SetCodecPrioritiesAsync(Domain.SipAccount.DefaultCodecs());
            }
            catch (Exception ex)
            {
                log.LogError(ex, "SIP engine failed to start");
                Services.GetRequiredService<ShellViewModel>().ReportEngineProblem(ex.Message);
            }

            await Services.GetRequiredService<IAudioDeviceManager>().InitializeAsync();
            await Services.GetRequiredService<IRegistrationManager>().StartAsync();
            Services.GetRequiredService<IncomingCallCoordinator>().Start();
            Services.GetRequiredService<SystemEventsMonitor>().Start();
            Services.GetRequiredService<HidHeadsetService>().Start();
            _ = Services.GetRequiredService<CrmIntegration>(); // subscribes to events
            if (settings.LocalApiEnabled) await Services.GetRequiredService<ILocalIntegrationService>().StartAsync();
            Services.GetRequiredService<BackgroundSync>().Start();
        }
        catch (Exception ex) { log.LogCritical(ex, "Background startup failed"); }
    }

    /// <summary>Activation forwarded from a second process (link click, toast, second launch).</summary>
    internal static void OnRedirectedActivation(AppActivationArguments args)
    {
        var request = ParseActivation(args);
        Services?.GetRequiredService<IUiDispatcher>().Post(async () =>
        {
            if (request.Kind is ActivationKind.OpenMain or ActivationKind.None) Services.GetRequiredService<WindowManager>().ShowMain();
            await Services.GetRequiredService<ActivationRouter>().HandleAsync(request);
        });
    }

    internal static ActivationRequest ParseActivation(AppActivationArguments args)
    {
        try
        {
            switch (args.Kind)
            {
                case ExtendedActivationKind.Protocol when args.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs p:
                    return ActivationParser.FromUri(p.Uri.AbsoluteUri);
                case ExtendedActivationKind.StartupTask:
                    return new ActivationRequest(ActivationKind.Background, new Dictionary<string, string>(), "startup-task");
                case ExtendedActivationKind.AppNotification:
                    return new ActivationRequest(ActivationKind.NotificationAction, new Dictionary<string, string>(), "toast");
                case ExtendedActivationKind.Launch when args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs l:
                    return ActivationParser.FromCommandLine(CommandLine.Split(l.Arguments));
                default:
                    return ActivationParser.FromCommandLine(Environment.GetCommandLineArgs().Skip(1).ToArray());
            }
        }
        catch { return ActivationRequest.Invalid("parse-error"); }
    }

    private static void ApplyLanguage(string language)
    {
        try { ApplicationLanguages.PrimaryLanguageOverride = language; } catch { /* not fatal */ }
    }

    /// <summary>Full, orderly exit: unregister → stop engine (releases sockets & audio) → dispose → quit.</summary>
    public async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _log?.LogInformation("Exiting");
        try
        {
            var calls = Services.GetRequiredService<ICallManager>();
            await calls.HangupAllAsync();
            await Services.GetRequiredService<ILocalIntegrationService>().StopAsync();
            await Services.GetRequiredService<IRegistrationManager>().StopAsync();
            await Services.GetRequiredService<ISipEngine>().StopAsync();
            await Services.GetRequiredService<IAudioDeviceManager>().StopRingingAsync();
            Services.GetRequiredService<INotificationService>().Unregister();
            await Services.GetRequiredService<WindowManager>().SavePlacementsAsync();
        }
        catch (Exception ex) { _log?.LogWarning(ex, "Error during shutdown"); }
        finally
        {
            Services.GetRequiredService<ISystemTrayService>().Dispose();
            (Services as IDisposable)?.Dispose();
            Exit();
        }
    }

    private static ServiceProvider ConfigureServices()
    {
        var s = new ServiceCollection();

        s.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Debug);
            b.AddDebug();
            b.AddProvider(new RollingFileLoggerProvider(AppPaths.Logs));
        });

        // Core / infrastructure
        s.AddSingleton<ISettingsStore, SettingsStore>();
        s.AddSingleton(_ => new Database(AppPaths.Database));
        s.AddSingleton<ISecureCredentialStore, DpapiCredentialStore>();
        s.AddSingleton<IDeviceIdentity, DeviceIdentity>();
        s.AddSingleton<ISipAccountManager, SipAccountManager>();
        s.AddSingleton<IContactsRepository, ContactsRepository>();
        s.AddSingleton<ICallHistoryRepository, CallHistoryRepository>();
        s.AddSingleton<IBlockListRepository, BlockListRepository>();
        s.AddSingleton<LocalApiClientRepository>();
        s.AddSingleton<IAppEventHub, AppEventHub>();

        // SIP
        s.AddSingleton<ISipEngine, PjsipEngine>();
        s.AddSingleton<ICallStateMachine, CallStateMachine>();
        s.AddSingleton<IRegistrationManager, RegistrationManager>();
        s.AddSingleton<ICallManager, CallManager>();
        s.AddSingleton<PresenceManager>();
        s.AddSingleton<SipAutoDetector>();

        // Platform
        s.AddSingleton<IUiDispatcher, UiDispatcher>();
        s.AddSingleton<ILocalizer, Localizer>();
        s.AddSingleton<IAudioDeviceManager, AudioDeviceManager>();
        s.AddSingleton<INotificationService, AppNotificationService>();
        s.AddSingleton<ISystemTrayService, TrayIconService>();
        s.AddSingleton<WindowManager>();
        s.AddSingleton<AppLockService>();
        s.AddSingleton<ThemeService>();
        s.AddSingleton<ActivationRouter>();
        s.AddSingleton<IncomingCallCoordinator>();
        s.AddSingleton<SystemEventsMonitor>();
        s.AddSingleton<BackgroundSync>();
        s.AddSingleton<IIntegrationHost, IntegrationHost>();
        s.AddHttpClient("updates", c => c.Timeout = TimeSpan.FromSeconds(30));
        s.AddSingleton<IUpdateService>(sp => new VelopackUpdateService(
            sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ICallManager>(),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("updates"), sp.GetRequiredService<ILogger<VelopackUpdateService>>()));
        s.AddSingleton<IPbxIntegrationProvider, NullPbxProvider>();
        // Own client for the Store install-code redeem call (15 s timeout, small answers only).
        s.AddHttpClient("store-install", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(15);
            c.MaxResponseContentBufferSize = 64 * 1024;
        });
        s.AddSingleton(sp => new StoreInstallSetup(
            sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ISipAccountManager>(),
            sp.GetRequiredService<WindowManager>(), sp.GetRequiredService<ActivationRouter>(),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("store-install"), sp.GetRequiredService<ILogger<StoreInstallSetup>>()));

        // Integrations
        s.AddHttpClient<CrmIntegration>();
        s.AddSingleton<ILocalIntegrationService, NamedPipeLocalApi>();
        s.AddSingleton<HidHeadsetService>();

        // ViewModels
        s.AddSingleton<ShellViewModel>();
        s.AddSingleton<CallsViewModel>();
        s.AddSingleton<DialerViewModel>();
        s.AddTransient<ContactsViewModel>();
        s.AddTransient<ContactEditorViewModel>();
        s.AddTransient<HistoryViewModel>();
        s.AddTransient<FavoritesViewModel>();
        s.AddTransient<AccountsViewModel>();
        s.AddTransient<AccountEditorViewModel>();
        s.AddTransient<SetupViewModel>();
        s.AddTransient<SettingsViewModel>();
        s.AddTransient<VoicemailViewModel>();
        s.AddTransient<ExtensionsViewModel>();
        s.AddTransient<DiagnosticsViewModel>();

        return s.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }
}
