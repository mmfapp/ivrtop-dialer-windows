namespace IVRTOP.Dialer.Domain;

public enum AppTheme { System = 0, Light = 1, Dark = 2 }

public enum CloseBehavior { HideToTray = 0, Minimize = 1, Exit = 2 }

public enum IncomingPopupPosition { BottomRight = 0, BottomLeft = 1, TopRight = 2, TopLeft = 3, Center = 4 }

public sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    /// <summary>Monitor device name the window was on, used to detect a removed external display.</summary>
    public string? DisplayId { get; set; }
}

public sealed class HotkeyBinding
{
    public string Action { get; set; } = "";
    /// <summary>Win32 MOD_* flags.</summary>
    public uint Modifiers { get; set; }
    /// <summary>Win32 virtual key.</summary>
    public uint VirtualKey { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Default bindings, one per action (HotkeyRules.Actions order). Win32 MOD_CONTROL | MOD_SHIFT.</summary>
    public static List<HotkeyBinding> Defaults() =>
    [
        new() { Action = "open-dialer", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x44, Enabled = true },    // Ctrl+Shift+D
        new() { Action = "dial-clipboard", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x43, Enabled = true }, // Ctrl+Shift+C
        new() { Action = "answer", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x41, Enabled = false },        // Ctrl+Shift+A
        new() { Action = "hangup", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x48, Enabled = false },        // Ctrl+Shift+H
        new() { Action = "toggle-mute", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x4D, Enabled = false },   // Ctrl+Shift+M
        new() { Action = "toggle-dnd", Modifiers = 0x0002 | 0x0004, VirtualKey = 0x4E, Enabled = false },    // Ctrl+Shift+N
    ];
}

public sealed class AudioSettings
{
    /// <summary>Device names as reported by the SIP engine; null = Windows default.</summary>
    public string? CaptureDevice { get; set; }
    public string? PlaybackDevice { get; set; }
    /// <summary>Windows device id (DeviceInformation.Id) for the ringer; null = default render.</summary>
    public string? RingerDeviceId { get; set; }
    public bool RingOnBothDevices { get; set; }
    public double RingerVolume { get; set; } = 0.8;
    public bool EchoCancellation { get; set; } = true;
    public int EchoTailMs { get; set; } = 200;
    public bool NoiseSuppression { get; set; } = true;
    public bool AutoGainControl { get; set; } = true;
    public bool VoiceActivityDetection { get; set; }
    public bool KeypadTones { get; set; } = true;
    public bool FallbackOnDeviceLoss { get; set; } = true;
}

public sealed class AppSettings
{
    public string Language { get; set; } = "he-IL";
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.HideToTray;
    public bool CompactAlwaysOnTop { get; set; } = true;
    public bool StartInCompactMode { get; set; }
    public IncomingPopupPosition IncomingPopupPosition { get; set; } = IncomingPopupPosition.BottomRight;
    public bool IncomingPopupOnAllMonitors { get; set; }
    public bool UseAppNotificationsForIncoming { get; set; } = true;
    public bool CallWaitingEnabled { get; set; } = true;
    public bool ConfirmBeforeDialFromLink { get; set; } = true;
    public string DefaultCountryCode { get; set; } = "972";

    public WindowPlacement? MainWindow { get; set; }
    public WindowPlacement? CompactWindow { get; set; }

    public AudioSettings Audio { get; set; } = new();
    public DndSettings Dnd { get; set; } = new();
    public BlockListMode BlockMode { get; set; } = BlockListMode.BlockList;
    public bool BlockAnonymous { get; set; }

    public List<HotkeyBinding> Hotkeys { get; set; } = HotkeyBinding.Defaults();

    public bool LocalApiEnabled { get; set; }
    public bool HeadsetIntegrationEnabled { get; set; } = true;
    public string UpdateChannel { get; set; } = "stable";
    public bool AutoInstallUpdates { get; set; }
    public bool SyncContactsWithIvrtop { get; set; }
    public bool SyncHistoryWithIvrtop { get; set; }
    public bool AppLockEnabled { get; set; }

    /// <summary>
    /// MSIX only: the Microsoft Store install code (campaign ID) was redeemed, or no longer matters because accounts exist.
    /// Stays false after a network failure so the next launch retries. See StoreInstallSetup.
    /// </summary>
    public bool StoreInstallCodeHandled { get; set; }

    public CrmSettings Crm { get; set; } = new();
}

public enum CrmTrigger { Never = 0, OnRinging = 1, OnAnswer = 2 }

public sealed class CrmSettings
{
    public CrmTrigger OpenUrlOn { get; set; } = CrmTrigger.Never;
    /// <summary>e.g. https://crm.example.com/search?phone={caller}&amp;callid={callId}</summary>
    public string? UrlTemplate { get; set; }
    public List<string> AllowedHosts { get; set; } = [];
    public string? WebhookUrl { get; set; }
    /// <summary>Webhook HMAC secret lives in the credential store under this key.</summary>
    public const string WebhookSecretKey = "crm:webhook";
    public bool WebhookOnStart { get; set; }
    public bool WebhookOnEnd { get; set; }
}

public sealed class LocalApiClient
{
    public string ClientId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>SHA-256 of the client token (the token itself is never stored).</summary>
    public string TokenHash { get; set; } = "";
    public bool AllowAutoDial { get; set; }
    public bool AllowEvents { get; set; } = true;
    public DateTimeOffset ApprovedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
}
