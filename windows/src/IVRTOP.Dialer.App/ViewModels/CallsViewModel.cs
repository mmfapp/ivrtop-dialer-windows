using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Security;
using IVRTOP.Dialer.Sip;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace IVRTOP.Dialer.App.ViewModels;

/// <summary>All live calls + the focused one. Owns the 1 s UI timer for durations and quality.</summary>
public sealed partial class CallsViewModel : ObservableObject
{
    private readonly ICallManager _calls;
    private readonly ISipAccountManager _accounts;
    private readonly IUiDispatcher _ui;
    private readonly ILocalizer _loc;
    private readonly ILogger<CallsViewModel> _log;
    private readonly DispatcherQueueTimer _timer;

    public ObservableCollection<CallViewModel> Calls { get; } = [];
    [ObservableProperty] public partial CallViewModel? Focused { get; set; }
    [ObservableProperty] public partial bool HasCalls { get; set; }
    [ObservableProperty] public partial bool HasMultipleCalls { get; set; }
    [ObservableProperty] public partial string? LastError { get; set; }

    public CallsViewModel(ICallManager calls, ISipAccountManager accounts, IUiDispatcher ui, ILocalizer loc, ILogger<CallsViewModel> log)
    {
        _calls = calls; _accounts = accounts; _ui = ui; _loc = loc; _log = log;
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
        _calls.CallAdded += (_, s) => _ui.Post(() => Upsert(s));
        _calls.CallUpdated += (_, s) => _ui.Post(() => Upsert(s));
        _calls.CallRemoved += (_, s) => _ui.Post(() => Remove(s));
    }

    public ICallManager Manager => _calls;
    public ILocalizer Loc => _loc;

    private void Upsert(CallSession s)
    {
        if (s.IsTerminal) { Remove(s); return; }
        var vm = Calls.FirstOrDefault(c => c.Id == s.Id);
        if (vm is null)
        {
            vm = new CallViewModel(s, this, _accounts.Find(s.AccountId));
            Calls.Add(vm);
        }
        vm.Refresh();
        Focused = Calls.FirstOrDefault(c => c.Id == _calls.FocusedCall?.Id) ?? Calls.FirstOrDefault();
        foreach (var c in Calls) c.IsFocused = c == Focused;
        HasCalls = Calls.Count > 0;
        HasMultipleCalls = Calls.Count > 1;
        if (HasCalls && !_timer.IsRunning) _timer.Start();
    }

    private void Remove(CallSession s)
    {
        var vm = Calls.FirstOrDefault(c => c.Id == s.Id);
        if (vm is not null) Calls.Remove(vm);
        Focused = Calls.FirstOrDefault(c => c.Id == _calls.FocusedCall?.Id) ?? Calls.FirstOrDefault();
        HasCalls = Calls.Count > 0;
        HasMultipleCalls = Calls.Count > 1;
        if (!HasCalls) _timer.Stop();
    }

    private void Tick()
    {
        foreach (var c in Calls) c.Refresh();
        if (Focused is { IsLive: true } f)
        {
            var id = f.Id;
            _ = Task.Run(() => _calls.GetQuality(id)).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) _ui.Post(() => f.ApplyQuality(t.Result));
            }, TaskScheduler.Default);
        }
    }

    internal async Task RunAsync(Func<Task> action)
    {
        try { LastError = null; await action(); }
        catch (Exception ex)
        {
            _log.LogWarning("Call action failed: {Error}", ex.Message);
            LastError = _loc[$"Error_{ex.Message}"] is var t && !t.StartsWith('[') ? t : _loc["Error_CallAction"];
        }
    }

    [RelayCommand]
    private Task MergeAllAsync() => RunAsync(() => _calls.MergeAsync(Calls.Where(c => c.IsLive).Select(c => c.Id).ToArray()));

    [RelayCommand]
    private Task HangupAllAsync() => RunAsync(_calls.HangupAllAsync);
}

public sealed partial class CallViewModel : ObservableObject
{
    private readonly CallSession _s;
    private readonly CallsViewModel _owner;

    public CallViewModel(CallSession session, CallsViewModel owner, SipAccount? account)
    {
        _s = session; _owner = owner;
        AccountName = account?.DisplayName ?? "";
        AccountColor = account?.ColorHex ?? "#10B2B4";
        Features = account?.Managed?.Features ?? new FeatureFlags();
        HasVoicemail = !string.IsNullOrEmpty(account?.VoicemailNumber);
        CanRecord = account?.Managed?.Features.LocalRecording ?? true;
    }

    public Guid Id => _s.Id;
    public FeatureFlags Features { get; }
    public string AccountName { get; }
    public string AccountColor { get; }
    public bool HasVoicemail { get; }
    public bool CanRecord { get; }
    public string Initials => string.Concat(Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => w[0]));
    public string? PhotoPath => _s.ContactPhotoPath;
    public bool IsIncoming => _s.Direction == CallDirection.Incoming;

    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Number { get; set; } = "";
    [ObservableProperty] public partial string StateText { get; set; } = "";
    [ObservableProperty] public partial string DurationText { get; set; } = "";
    [ObservableProperty] public partial bool IsRinging { get; set; }
    [ObservableProperty] public partial bool IsLive { get; set; }
    [ObservableProperty] public partial bool IsMuted { get; set; }
    [ObservableProperty] public partial bool IsOnHold { get; set; }
    [ObservableProperty] public partial bool IsRecording { get; set; }
    [ObservableProperty] public partial bool IsFocused { get; set; }
    [ObservableProperty] public partial bool ShowKeypad { get; set; }
    [ObservableProperty] public partial string DtmfSent { get; set; } = "";
    [ObservableProperty] public partial string QualityText { get; set; } = "";
    [ObservableProperty] public partial int QualityBars { get; set; }
    [ObservableProperty] public partial bool IsSecure { get; set; }
    [ObservableProperty] public partial string TransferTarget { get; set; } = "";
    [ObservableProperty] public partial bool HasTransferRequest { get; set; }
    [ObservableProperty] public partial string TransferRequestText { get; set; } = "";

    public void Refresh()
    {
        var loc = _owner.Loc;
        Title = _s.Title;
        Number = PhoneNumberNormalizer.FormatForDisplay(_s.RemoteNumber);
        IsRinging = _s.State == CallState.IncomingRinging;
        IsLive = _s.IsLive;
        IsMuted = _s.IsMuted;
        IsOnHold = _s.State == CallState.LocalHold;
        IsRecording = _s.IsRecording;
        HasTransferRequest = _s.TransferRequestTarget is not null;
        if (_s.TransferRequestTarget is { } t)
        {
            var user = SipUriUtil.UserPart(t);
            var label = string.IsNullOrEmpty(user) ? t : PhoneNumberNormalizer.FormatForDisplay(user);
            TransferRequestText = loc.Format("Call_TransferRequest", "\u2066" + label + "\u2069");   // LTR isolate in Hebrew text
        }
        StateText = _s.State switch
        {
            CallState.Calling => loc["Call_Calling"],
            CallState.RemoteRinging => loc["Call_Ringing"],
            CallState.EarlyMedia => loc["Call_Progress"],
            CallState.IncomingRinging => loc["Call_Incoming"],
            CallState.Connecting => loc["Call_Connecting"],
            CallState.LocalHold => loc["Call_OnHold"],
            CallState.RemoteHold => loc["Call_RemoteHold"],
            CallState.Transferring => loc["Call_Transferring"],
            CallState.Ending => loc["Call_Ending"],
            _ => "",
        };
        var e = _s.Elapsed;
        DurationText = _s.AnsweredAt is null ? "" : e.TotalHours >= 1 ? e.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture) : e.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    public void ApplyQuality(CallQuality q)
    {
        if (string.IsNullOrEmpty(q.Codec)) return;
        IsSecure = q.Srtp;
        QualityBars = q.MosEstimateX10 switch { >= 40 => 4, >= 36 => 3, >= 31 => 2, > 0 => 1, _ => 0 };
        QualityText = $"{q.Codec}/{q.ClockRate / 1000}k · RTT {q.RttMs:0} ms · Jitter {q.JitterMs:0.0} ms · Loss {q.PacketLossPercent:0.0}% · ↑{q.TxBitrateKbps:0} ↓{q.RxBitrateKbps:0} kbps · MOS {q.MosEstimateX10 / 10.0:0.0}";
    }

    private ICallManager M => _owner.Manager;

    [RelayCommand] private Task AnswerAsync() => _owner.RunAsync(() => M.AnswerAsync(Id));
    [RelayCommand] private Task DeclineAsync() => _owner.RunAsync(() => M.RejectAsync(Id));
    [RelayCommand] private Task ToVoicemailAsync() => _owner.RunAsync(() => M.RejectAsync(Id, toVoicemail: true));
    [RelayCommand] private Task SilenceAsync() => _owner.RunAsync(() => M.SilenceRingerAsync(Id));
    [RelayCommand] private Task HangupAsync() => _owner.RunAsync(() => M.HangupAsync(Id));
    [RelayCommand] private Task ToggleMuteAsync() => _owner.RunAsync(() => M.SetMuteAsync(Id, !IsMuted));
    [RelayCommand] private Task ToggleHoldAsync() => _owner.RunAsync(() => M.SetHoldAsync(Id, !IsOnHold));
    [RelayCommand] private Task SwapToAsync() => _owner.RunAsync(() => M.SwapToAsync(Id));
    [RelayCommand] private Task AcceptTransferRequestAsync() => _owner.RunAsync(() => M.AnswerTransferRequestAsync(Id, true));
    [RelayCommand] private Task DeclineTransferRequestAsync() => _owner.RunAsync(() => M.AnswerTransferRequestAsync(Id, false));
    [RelayCommand] private void ToggleKeypad() => ShowKeypad = !ShowKeypad;

    [RelayCommand]
    private Task SendDigitAsync(string digit)
    {
        DtmfSent = (DtmfSent + digit)[^Math.Min(DtmfSent.Length + 1, 24)..];
        return _owner.RunAsync(() => M.SendDtmfAsync(Id, digit));
    }

    [RelayCommand]
    private Task BlindTransferAsync() => string.IsNullOrWhiteSpace(TransferTarget)
        ? Task.CompletedTask
        : _owner.RunAsync(() => M.BlindTransferAsync(Id, TransferTarget));

    [RelayCommand]
    private Task ConsultAsync() => string.IsNullOrWhiteSpace(TransferTarget)
        ? Task.CompletedTask
        : _owner.RunAsync(async () => await M.StartConsultationAsync(Id, TransferTarget));

    [RelayCommand]
    private Task CompleteAttendedTransferAsync()
    {
        var consult = _owner.Calls.FirstOrDefault(c => c.Id != Id && c.IsLive);
        return consult is null ? Task.CompletedTask : _owner.RunAsync(() => M.CompleteAttendedTransferAsync(Id, consult.Id));
    }

    [RelayCommand]
    private Task ToggleRecordAsync() => _owner.RunAsync(() => IsRecording ? M.StopLocalRecordingAsync(Id) : M.StartLocalRecordingAsync(Id, AppPaths.Recordings));
}
