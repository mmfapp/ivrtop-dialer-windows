namespace IVRTOP.Dialer.Domain;

public enum PhoneLabel { Mobile = 0, Work = 1, Home = 2, Extension = 3, Fax = 4, Other = 5 }

public sealed class ContactPhone
{
    public long Id { get; set; }
    public long ContactId { get; set; }
    public string Number { get; set; } = "";
    /// <summary>Digits-only normalized form used for caller-ID matching and T9.</summary>
    public string NormalizedNumber { get; set; } = "";
    public PhoneLabel Label { get; set; }
}

public sealed class Contact
{
    public long Id { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Company { get; set; }
    public string? JobTitle { get; set; }
    public string? Email { get; set; }
    public string? SipUri { get; set; }
    public string? Notes { get; set; }
    public string? PhotoPath { get; set; }
    public bool IsFavorite { get; set; }
    public int FavoriteOrder { get; set; }
    public List<string> Groups { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public List<ContactPhone> Phones { get; set; } = [];
    /// <summary>Remote id when synced via IVRTOP backend / Graph / CardDAV.</summary>
    public string? ExternalId { get; set; }
    public string Source { get; set; } = "local";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string FullName => string.Join(' ', new[] { FirstName, LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string DisplayName => !string.IsNullOrWhiteSpace(FullName) ? FullName : Company ?? Phones.FirstOrDefault()?.Number ?? SipUri ?? "";
    public string Initials
    {
        get
        {
            var parts = DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length switch
            {
                0 => "?",
                1 => parts[0][..1],
                _ => string.Concat(parts[0].AsSpan(0, 1), parts[^1].AsSpan(0, 1)),
            };
        }
    }
}

/// <summary>Business extension shown on the BLF / extensions board.</summary>
public sealed class ExtensionEntry
{
    public string Extension { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid AccountId { get; set; }
    public BlfState State { get; set; } = BlfState.Unknown;
}

public enum BlfState { Unknown = 0, Available = 1, Busy = 2, Ringing = 3, Offline = 4, OnHold = 5 }

public sealed class VoicemailMessage
{
    public string Id { get; set; } = "";
    public Guid AccountId { get; set; }
    public string CallerNumber { get; set; } = "";
    public string? CallerName { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public TimeSpan Duration { get; set; }
    public bool IsNew { get; set; }
    public string? AudioUrl { get; set; }
    public string? Transcript { get; set; }
}
