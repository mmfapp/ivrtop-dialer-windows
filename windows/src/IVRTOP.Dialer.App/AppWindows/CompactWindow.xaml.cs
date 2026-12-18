using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace IVRTOP.Dialer.App.AppWindows;

/// <summary>Small everyday dialer that sits next to other apps; optional always-on-top.</summary>
public sealed partial class CompactWindow : Window
{
    public ShellViewModel Shell { get; } = App.Services.GetRequiredService<ShellViewModel>();
    public DialerViewModel Dialer { get; } = App.Services.GetRequiredService<DialerViewModel>();
    public CallsViewModel Calls { get; } = App.Services.GetRequiredService<CallsViewModel>();
    public AppLockService Lock { get; } = App.Services.GetRequiredService<AppLockService>();
    /// <summary>The compact window has no separate call panel: during a call it stays usable (hang up, hold).</summary>
    public Visibility LockVisibility(bool locked, bool hasCalls) => locked && !hasCalls ? Visibility.Visible : Visibility.Collapsed;
    public FlowDirection RootFlowDirection { get; } = ((Localizer)App.Services.GetRequiredService<ILocalizer>()).FlowDirection;

    public CompactWindow()
    {
        InitializeComponent();
        Title = App.Services.GetRequiredService<ILocalizer>()["AppName"];
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        Lock.Attach(this);
        if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()) SystemBackdrop = new DesktopAcrylicBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsMaximizable = false;
            p.PreferredMinimumWidth = 320;
            p.PreferredMinimumHeight = 480;
            PinToggle.IsChecked = App.Services.GetRequiredService<ISettingsStore>().Current.CompactAlwaysOnTop;
        }
    }

    public Visibility NoCalls(bool hasCalls) => hasCalls ? Visibility.Collapsed : Visibility.Visible;
    public bool HasText(string? s) => !string.IsNullOrEmpty(s);

    private void OnKey(object? sender, string key) => Dialer.PressCommand.Execute(key);
    private void OnPlus(object? sender, EventArgs e) => Dialer.PressPlusCommand.Execute(null);
    private void OnSuggestionClick(object sender, ItemClickEventArgs e) => Dialer.CallSuggestionCommand.Execute(e.ClickedItem);

    private void OnNumberKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { Dialer.CallCommand.Execute(null); e.Handled = true; }
        else if (e.Key == VirtualKey.Escape) { Dialer.ClearCommand.Execute(null); e.Handled = true; }
    }

    private async void OnPinClick(object sender, RoutedEventArgs e)
    {
        var on = PinToggle.IsChecked == true;
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = on;
        await App.Services.GetRequiredService<ISettingsStore>().SaveAsync(s => s.CompactAlwaysOnTop = on);
    }

    private void OnExpandClick(object sender, RoutedEventArgs e) => App.Services.GetRequiredService<WindowManager>().SwitchToFull();
}
