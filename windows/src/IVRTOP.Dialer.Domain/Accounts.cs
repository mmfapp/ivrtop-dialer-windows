namespace IVRTOP.Dialer.Domain;

public enum SipTransport { Auto = 0, Udp = 1, Tcp = 2, Tls = 3, Ws = 4, Wss = 5 }

public enum SrtpMode { Disabled = 0, Optional = 1, Mandatory = 2 }

public enum DtmfMode { Rfc4733 = 0, SipInfo = 1, InBand = 2, Auto = 3 }

public enum IpVersionPreference { Auto = 0, IPv4Only = 1, IPv6Preferred = 2, IPv6Only = 3 }

public enum NatTraversalMode { Auto = 0, None = 1, Stun = 2, Ice = 3, Turn = 4 }

/// <summary>Number dialling style expected by the PBX (Asterisk dial plans usually want local format).</summary>
public enum DialNumberFormat { AsTyped = 0, IsraeliLocal = 1, E164 = 2 }

public enum RegistrationState
{
    Disabled = 0,
    Unregistered = 1,
    Resolving = 2,
    Registering = 3,
    Registered = 4,
    AuthFailed = 5,
    Failed = 6,
    Unreachable = 7,
    Revoked = 8,
}

public sealed record CodecPreference(string Name, int Priority, bool Enabled);

/// <summary>
/// A SIP account. The password (and TURN password) are NEVER part of this object: they live in
/// <c>ISecureCredentialStore</c> under <see cref="CredentialKey"/> / <see cref="TurnCredentialKey"/>.
/// </summary>
public sealed class SipAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DisplayName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public string? AuthUsername { get; set; }
    public string Domain { get; set; } = "";
    public string? Registrar { get; set; }
    public string? OutboundProxy { get; set; }
    public string? Realm { get; set; }
    public int? Port { get; set; }
    public SipTransport Transport { get; set; } = SipTransport.Auto;
    public bool RequireTls { get; set; }
    public int RegistrationExpirySeconds { get; set; } = 300;
    public int KeepAliveSeconds { get; set; } = 15;
    public IpVersionPreference IpVersion { get; set; } = IpVersionPreference.Auto;
    public NatTraversalMode Nat { get; set; } = NatTraversalMode.Auto;
    public List<string> StunServers { get; set; } = [];
    public string? TurnServer { get; set; }
    public string? TurnUsername { get; set; }
    public bool IceEnabled { get; set; } = true;
    public bool RtcpMux { get; set; } = true;
    public SrtpMode Srtp { get; set; } = SrtpMode.Optional;
    public DtmfMode Dtmf { get; set; } = DtmfMode.Rfc4733;
    public List<CodecPreference> Codecs { get; set; } = DefaultCodecs();
    public DialNumberFormat DialFormat { get; set; } = DialNumberFormat.AsTyped;

    public string? RingtoneId { get; set; }
    public string ColorHex { get; set; } = "#10B2B4";
    public bool Dnd { get; set; }
    public bool AcceptIncoming { get; set; } = true;
    public bool AllowOutgoing { get; set; } = true;
    public bool IsDefault { get; set; }
    public bool IsEnabled { get; set; } = true;

    /// <summary>Asterisk feature codes / mailbox. Empty = feature hidden.</summary>
    public string? VoicemailNumber { get; set; }
    public string? PickupCode { get; set; }
    public string? ParkCode { get; set; }
    /// <summary>Numbers the user may choose as the outgoing caller ID (P-Preferred-Identity). Empty = no choice offered.</summary>
    public List<string> AllowedCallerIds { get; set; } = [];
    /// <summary>The chosen one, or null for the PBX's own caller ID. Used only while it is in <see cref="AllowedCallerIds"/>.</summary>
    public string? OutgoingCallerId { get; set; }

    /// <summary>Reserved for centrally managed accounts (not used by link setup).</summary>
    public ManagedAccountInfo? Managed { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string CredentialKey => $"sip:{Id:N}";
    public string TurnCredentialKey => $"turn:{Id:N}";
    public string EffectiveAuthUsername => string.IsNullOrWhiteSpace(AuthUsername) ? Username : AuthUsername!;
    public string Aor => $"sip:{Username}@{Domain}";

    public static List<CodecPreference> DefaultCodecs() =>
    [
        new("opus/48000", 250, true),
        new("G722/16000", 240, true),
        new("PCMA/8000", 230, true),
        new("PCMU/8000", 220, true),
        new("G729/8000", 0, false), // only when a licensed implementation is linked
    ];

    public SipAccount Clone() => (SipAccount)MemberwiseClone();
}

public sealed class ManagedAccountInfo
{
    public string ProvisioningServer { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public int ProfileRevision { get; set; }
    public FeatureFlags Features { get; set; } = new();
    public DateTimeOffset LastSyncAt { get; set; }
}

/// <summary>
/// Capabilities that the connected PBX actually supports. UI hides anything that is false.
/// Defaults are conservative for generic SIP providers; IVRTOP provisioning can enable more.
/// </summary>
public sealed class FeatureFlags
{
    public bool BlindTransfer { get; set; } = true;
    public bool AttendedTransfer { get; set; } = true;
    public bool Hold { get; set; } = true;
    public bool Conference { get; set; } = true;
    public bool CallWaiting { get; set; } = true;
    public bool Blf { get; set; }
    public bool Presence { get; set; }
    public bool Mwi { get; set; } = true;
    public bool Voicemail { get; set; }
    public bool CallPickup { get; set; }
    public bool CallPark { get; set; }
    public bool ServerDnd { get; set; }
    public bool ServerBlocklist { get; set; }
    public bool CdrSync { get; set; }
    public bool ContactsSync { get; set; }
    public bool ServerRecording { get; set; }
    public bool LocalRecording { get; set; }
    public bool CallerIdSelection { get; set; }
}
