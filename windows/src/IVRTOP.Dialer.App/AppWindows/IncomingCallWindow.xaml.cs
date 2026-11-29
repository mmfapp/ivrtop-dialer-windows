using System.ComponentModel;
using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace IVRTOP.Dialer.App.AppWindows;

/// <summary>
/// Toast-like incoming call popup: borderless, always-on-top, shown WITHOUT activation so it never
/// steals focus from the app the user is typing in. Keyboard: the hotkeys (answer/hangup) still work.
/// </summary>
public sealed partial class IncomingCallWindow : Window, INotifyPropertyChanged
{
    private readonly CallsViewModel _calls = App.Services.GetRequiredService<CallsViewModel>();
    private readonly ILocalizer _loc = App.Services.GetRequiredService<ILocalizer>();

    public CallViewModel? Call { get; private set; }
    public FlowDirection RootFlowDirection { get; }
    public string Announcement => Call is null ? "" : _loc.Format("Incoming_Announcement", Call.Title, Call.AccountName);
    public event PropertyChangedEventHandler? PropertyChanged;

    public IncomingCallWindow(Guid sessionId)
    {
        RootFlowDirection = ((Localizer)_loc).FlowDirection;
        Call = _calls.Calls.FirstOrDefault(c => c.Id == sessionId);
        InitializeComponent();
        Title = _loc["Incoming_Header.Text"];
        if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()) SystemBackdrop = new DesktopAcrylicBackdrop();

        var p = OverlappedPresenter.CreateForDialog();
        p.IsAlwaysOnTop = true;
        p.IsResizable = false;
        p.IsMaximizable = false;
        p.IsMinimizable = false;
        p.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(p);
        AppWindow.IsShownInSwitchers = false;

        // CallsViewModel may receive the session slightly after the popup is requested.
        if (Call is null)
            _calls.Calls.CollectionChanged += (_, _) =>
            {
                if (Call is not null) return;
                Call = _calls.Calls.FirstOrDefault(c => c.Id == sessionId);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Call)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Announcement)));
            };
    }
}
