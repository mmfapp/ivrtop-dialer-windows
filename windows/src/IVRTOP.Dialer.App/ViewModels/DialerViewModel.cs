using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Windows.ApplicationModel.DataTransfer;

namespace IVRTOP.Dialer.App.ViewModels;

public sealed record DialSuggestion(string Title, string Number, string Subtitle, long? ContactId, bool FromHistory)
{
    public string Initials => string.Concat(Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => w[0]));
}

public sealed record AccountChoice(Guid Id, string Name, string Number, string ColorHex)
{
    public override string ToString() => Name;
}

/// <summary>An outgoing caller ID in the dialer; <see cref="Number"/> null = the PBX's own.</summary>
public sealed record CallerIdChoice(string? Number, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Dial pad: physical keyboard + click input, paste normalization, T9 + history suggestions,
/// account selection. Dialing ALWAYS requires an explicit user action (button / Enter).
/// </summary>
public sealed partial class DialerViewModel : ObservableObject
{
    private readonly ICallManager _calls;
    private readonly ISipAccountManager _accounts;
    private readonly IContactsRepository _contacts;
    private readonly ICallHistoryRepository _history;
    private readonly IAudioDeviceManager _audio;
    private readonly IUiDispatcher _ui;
    private readonly ILocalizer _loc;
    private CancellationTokenSource? _searchCts;

    public ObservableCollection<DialSuggestion> Suggestions { get; } = [];
    public ObservableCollection<AccountChoice> AccountChoices { get; } = [];
    public ObservableCollection<CallerIdChoice> CallerIdChoices { get; } = [];
    private bool _loadingCallerIds;

    [ObservableProperty] public partial string Number { get; set; } = "";
    [ObservableProperty] public partial string DisplayNumber { get; set; } = "";
    [ObservableProperty] public partial AccountChoice? SelectedAccount { get; set; }
    [ObservableProperty] public partial bool HasMultipleAccounts { get; set; }
    [ObservableProperty] public partial CallerIdChoice? SelectedCallerId { get; set; }
    [ObservableProperty] public partial bool HasCallerIdChoice { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? PrefillSourceHint { get; set; }

    public DialerViewModel(ICallManager calls, ISipAccountManager accounts, IContactsRepository contacts, ICallHistoryRepository history,
        IAudioDeviceManager audio, IUiDispatcher ui, ILocalizer loc)
    {
        _calls = calls; _accounts = accounts; _contacts = contacts; _history = history; _audio = audio; _ui = ui; _loc = loc;
        _accounts.AccountsChanged += (_, _) => _ui.Post(LoadAccounts);
        LoadAccounts();
    }

    partial void OnNumberChanged(string value)
    {
        DisplayNumber = PhoneNumberNormalizer.FormatForDisplay(value);
        Error = null;
        _ = SearchAsync(value);
    }

    private void LoadAccounts()
    {
        var keep = SelectedAccount?.Id;
        AccountChoices.Clear();
        foreach (var a in _accounts.Accounts.Where(a => a.IsEnabled && a.AllowOutgoing))
            AccountChoices.Add(new AccountChoice(a.Id, a.DisplayName, a.PhoneNumber, a.ColorHex));
        SelectedAccount = AccountChoices.FirstOrDefault(a => a.Id == keep)
            ?? AccountChoices.FirstOrDefault(a => a.Id == _accounts.DefaultAccount?.Id)
            ?? AccountChoices.FirstOrDefault();
        HasMultipleAccounts = AccountChoices.Count > 1;
        LoadCallerIds();
    }

    partial void OnSelectedAccountChanged(AccountChoice? value) => LoadCallerIds();

    /// <summary>The selected account's allowed caller IDs; shown only when it has some (Accounts > edit).</summary>
    private void LoadCallerIds()
    {
        _loadingCallerIds = true;
        try
        {
            CallerIdChoices.Clear();
            var a = SelectedAccount is { } s ? _accounts.Find(s.Id) : null;
            var allowed = a is null ? [] : CallerIdRules.Allowed(a);
            if (allowed.Count > 0)
            {
                CallerIdChoices.Add(new CallerIdChoice(null, _loc["Dialer_CallerIdDefault"]));
                foreach (var n in allowed) CallerIdChoices.Add(new CallerIdChoice(n, n));
            }
            var chosen = a is null ? null : CallerIdRules.Normalize(a.OutgoingCallerId);
            SelectedCallerId = CallerIdChoices.FirstOrDefault(c => c.Number == chosen) ?? CallerIdChoices.FirstOrDefault();
            HasCallerIdChoice = CallerIdChoices.Count > 0;
        }
        finally { _loadingCallerIds = false; }
    }

    partial void OnSelectedCallerIdChanged(CallerIdChoice? value)
    {
        if (_loadingCallerIds || value is null || SelectedAccount is not { } s) return;
        _ = _accounts.SetOutgoingCallerIdAsync(s.Id, value.Number);
    }

    [RelayCommand]
    private void Press(string key)
    {
        if (Number.Length >= 64) return;
        Number += key;
        _ = _audio.PlayKeypadToneAsync(key[0]);
    }

    /// <summary>Long-press on 0 inserts '+'.</summary>
    [RelayCommand]
    private void PressPlus() { if (Number.Length == 0 || Number == "0") Number = "+"; }

    [RelayCommand]
    private void Backspace() { if (Number.Length > 0) Number = Number[..^1]; }

    [RelayCommand]
    private void Clear() => Number = "";

    public void Prefill(string number, Guid? accountId, string? source)
    {
        Number = PhoneNumberNormalizer.Parse(number).Value;
        if (accountId is { } id && AccountChoices.FirstOrDefault(a => a.Id == id) is { } acc) SelectedAccount = acc;
        PrefillSourceHint = source;
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        var text = await content.GetTextAsync();
        var target = PhoneNumberNormalizer.Parse(text);
        if (target.Kind is DialTargetKind.Invalid or DialTargetKind.Empty) { Error = _loc["Dialer_InvalidPaste"]; return; }
        Number = target.Value;
    }

    [RelayCommand]
    private void Copy()
    {
        if (Number.Length == 0) return;
        var dp = new DataPackage();
        dp.SetText(Number);
        Clipboard.SetContent(dp);
    }

    [RelayCommand]
    private async Task CallAsync()
    {
        if (string.IsNullOrWhiteSpace(Number))
        {
            // Empty + Call = redial the last outgoing number (fills the field first, user presses again).
            var last = await _history.GetLastOutgoingAsync();
            if (last is not null) Number = last.RemoteNumber;
            return;
        }
        try
        {
            Error = null;
            await _calls.DialAsync(Number, SelectedAccount?.Id);
            Number = "";
            PrefillSourceHint = null;
        }
        catch (Exception ex)
        {
            Error = _loc[$"Error_{ex.Message}"] is var t && !t.StartsWith('[') ? t : _loc["Error_DialFailed"];
        }
    }

    [RelayCommand]
    private async Task CallSuggestionAsync(DialSuggestion s)
    {
        Number = s.Number;
        await CallAsync();
    }

    private async Task SearchAsync(string value)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(120, cts.Token);
            var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length < 2) { Suggestions.Clear(); return; }

            var contacts = await _contacts.SearchT9Async(digits, 8, cts.Token);
            var recent = await _history.QueryAsync(new CallHistoryFilter(Search: digits, Limit: 6), cts.Token);
            if (cts.IsCancellationRequested) return;

            var list = new List<DialSuggestion>();
            foreach (var c in contacts)
            {
                var phone = c.Phones.FirstOrDefault(p => p.NormalizedNumber.Contains(digits)) ?? c.Phones.FirstOrDefault();
                if (phone is null) continue;
                list.Add(new DialSuggestion(c.DisplayName, phone.Number, PhoneNumberNormalizer.FormatForDisplay(phone.Number), c.Id, false));
            }
            foreach (var r in recent.DistinctBy(r => r.RemoteNumber))
            {
                if (list.Any(x => PhoneNumberNormalizer.ToMatchKey(x.Number) == PhoneNumberNormalizer.ToMatchKey(r.RemoteNumber))) continue;
                list.Add(new DialSuggestion(r.RemoteDisplayName ?? PhoneNumberNormalizer.FormatForDisplay(r.RemoteNumber), r.RemoteNumber,
                    _loc["Dialer_FromHistory"], r.ContactId, true));
            }
            Suggestions.Clear();
            foreach (var s in list.Take(8)) Suggestions.Add(s);
        }
        catch (OperationCanceledException) { }
    }
}
