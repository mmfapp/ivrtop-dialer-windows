using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Interchange;
using Windows.ApplicationModel.DataTransfer;

namespace IVRTOP.Dialer.App.ViewModels;

public sealed partial class HistoryItem(CallRecord record, string accountName, string accountColor, string? photoPath = null) : ObservableObject
{
    public CallRecord Record { get; } = record;
    /// <summary>The contact's photo (by the call's ContactId), or null: the picture then shows the name's initials.</summary>
    public string? PhotoPath { get; } = photoPath;
    public string PictureName => Record.RemoteDisplayName ?? "";
    public string Title => Record.RemoteDisplayName ?? PhoneNumberNormalizer.FormatForDisplay(Record.RemoteNumber);
    public string Number => PhoneNumberNormalizer.FormatForDisplay(Record.RemoteNumber);
    public string AccountName { get; } = accountName;
    public string AccountColor { get; } = accountColor;
    public DateTimeOffset When => Record.StartedAt.ToLocalTime();
    public TimeSpan Duration => Record.Duration;
    public CallOutcome Outcome => Record.Outcome;
    public CallDirection Direction => Record.Direction;
    public bool IsMissed => Record.Outcome == CallOutcome.Missed;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public enum HistoryFilterKind { All, Missed, Incoming, Outgoing, Blocked }

public sealed partial class HistoryViewModel(ICallHistoryRepository repo, ISipAccountManager accounts, ICallManager calls, IBlockListRepository blocks, ILocalizer loc,
    IContactsRepository contacts) : ObservableObject
{
    private CancellationTokenSource? _cts;
    public ObservableCollection<HistoryItem> Items { get; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial HistoryFilterKind Filter { get; set; } = HistoryFilterKind.All;
    [ObservableProperty] public partial bool IsEmpty { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }

    partial void OnQueryChanged(string value) => _ = LoadAsync();
    partial void OnFilterChanged(HistoryFilterKind value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            await Task.Delay(Query.Length == 0 ? 0 : 150, cts.Token);
            var f = new CallHistoryFilter(
                Direction: Filter switch { HistoryFilterKind.Incoming => CallDirection.Incoming, HistoryFilterKind.Outgoing => CallDirection.Outgoing, _ => null },
                Outcome: Filter switch { HistoryFilterKind.Missed => CallOutcome.Missed, HistoryFilterKind.Blocked => CallOutcome.Blocked, _ => null },
                Search: Query, Limit: 500);
            var rows = await repo.QueryAsync(f, cts.Token);
            var photos = rows.Any(r => r.ContactId is not null)
                ? (await contacts.GetAllAsync(cts.Token)).Where(c => c.PhotoPath is not null).ToDictionary(c => c.Id, c => c.PhotoPath)
                : [];
            Items.Clear();
            foreach (var r in rows)
            {
                var a = accounts.Find(r.AccountId);
                var photo = r.ContactId is { } cid ? photos.GetValueOrDefault(cid) : null;
                Items.Add(new HistoryItem(r, a?.DisplayName ?? "", a?.ColorHex ?? "#8C8C8C", photo));
            }
            IsEmpty = Items.Count == 0;
            await repo.MarkMissedSeenAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private async Task RedialAsync(HistoryItem item)
    {
        try { await calls.DialAsync(item.Record.RemoteNumber, item.Record.AccountId, item.Record.RemoteDisplayName); }
        catch (Exception ex) { Status = loc[$"Error_{ex.Message}"]; }
    }

    [RelayCommand]
    private void CopyNumber(HistoryItem item)
    {
        var dp = new DataPackage();
        dp.SetText(item.Record.RemoteNumber);
        Clipboard.SetContent(dp);
        Status = loc["Common_Copied"];
    }

    [RelayCommand]
    private async Task DeleteAsync(HistoryItem item)
    {
        await repo.DeleteAsync([item.Record.Id]);
        Items.Remove(item);
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var sel = Items.Where(i => i.IsSelected).ToArray();
        if (sel.Length == 0) return;
        await repo.DeleteAsync(sel.Select(i => i.Record.Id));
        foreach (var i in sel) Items.Remove(i);
    }

    [RelayCommand]
    private async Task BlockAsync(HistoryItem item)
    {
        if (string.IsNullOrEmpty(item.Record.RemoteNumber)) return;
        await blocks.AddAsync(new BlockRule { Kind = BlockRuleKind.ExactNumber, Pattern = PhoneNumberNormalizer.ToMatchKey(item.Record.RemoteNumber), Note = item.Record.RemoteDisplayName });
        Status = loc["Block_Added"];
    }

    public async Task ExportCsvAsync(Stream stream)
    {
        var all = await repo.QueryAsync(new CallHistoryFilter(Limit: 5000));
        await ContactInterchange.ExportHistoryCsvAsync(all, id => accounts.Find(id)?.DisplayName ?? "", stream);
        Status = loc.Format("History_Exported", all.Count);
    }
}
