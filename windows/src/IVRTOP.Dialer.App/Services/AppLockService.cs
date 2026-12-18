using CommunityToolkit.Mvvm.ComponentModel;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Policies;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Windows.Security.Credentials.UI;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// App lock with Windows Hello (Settings > Privacy). <see cref="AppLockPolicy"/> decides when the main and compact
/// windows are covered; the user unlocks with Windows Hello (face, fingerprint or PIN), shown for the window.
/// If Windows Hello is not available any more (PIN removed, policy), the app unlocks and says why: a dialer that
/// cannot be opened is worse than one protected by the Windows sign-in alone.
/// </summary>
public sealed partial class AppLockService(ISettingsStore settings, ILocalizer loc, ISystemTrayService tray, ILogger<AppLockService> log) : ObservableObject
{
    private readonly AppLockPolicy _policy = new();

    [ObservableProperty] public partial bool IsLocked { get; private set; }
    /// <summary>Shown on the lock screen (why unlocking failed, or that Hello is missing); null when nothing to say.</summary>
    [ObservableProperty] public partial string? Message { get; private set; }

    public bool Enabled => settings.Current.AppLockEnabled;

    public void Start()
    {
        _policy.Start(Enabled);
        IsLocked = _policy.IsLocked;
    }

    /// <summary>Follows a window's foreground changes (main and compact windows; not the incoming-call popups).</summary>
    public void Attach(Window window) => window.Activated += (_, e) =>
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) _policy.Deactivated(DateTimeOffset.UtcNow);
        else IsLocked = _policy.Activated(Enabled, DateTimeOffset.UtcNow);
    };

    public static async Task<bool> IsHelloAvailableAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception) { return false; }
    }

    /// <summary>Asks Windows Hello for the user, shown for <paramref name="window"/>. True only when verified.</summary>
    public async Task<bool> VerifyAsync(Window window)
    {
        try
        {
            var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(WindowNative.GetWindowHandle(window), loc["AppLock_Prompt"]);
            if (result != UserConsentVerificationResult.Verified) log.LogInformation("Windows Hello: {Result}", result);
            return result == UserConsentVerificationResult.Verified;
        }
        catch (Exception ex)
        {
            log.LogWarning("Windows Hello failed: {Error}", ex.Message);
            return false;
        }
    }

    /// <summary>The lock screen's Unlock button.</summary>
    public async Task UnlockAsync(Window window)
    {
        if (!await IsHelloAvailableAsync())
        {
            log.LogWarning("App lock: Windows Hello is not available, unlocking");
            Message = null;
            tray.ShowBalloon(loc["AppName"], loc["AppLock_HelloMissing"]);   // the lock screen is gone, so say it here
            _policy.Unlock();
            IsLocked = false;
            return;
        }
        if (await VerifyAsync(window))
        {
            Message = null;
            _policy.Unlock();
            IsLocked = false;
        }
        else Message = loc["AppLock_NotVerified"];
    }

    /// <summary>Settings switched the lock on or off (after a successful Windows Hello check).</summary>
    public void SettingChanged(bool enabled)
    {
        if (!enabled) { _policy.Unlock(); IsLocked = false; }
        Message = null;
    }
}
