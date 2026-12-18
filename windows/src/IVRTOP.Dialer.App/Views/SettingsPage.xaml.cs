using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using VirtualKey = Windows.System.VirtualKey;
using CoreVirtualKeyStates = Windows.UI.Core.CoreVirtualKeyStates;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = App.Services.GetRequiredService<SettingsViewModel>();
    private readonly ILocalizer _loc = App.Services.GetRequiredService<ILocalizer>();
    private DispatcherQueueTimer? _micTimer;

    public SettingsPage() => InitializeComponent();

    public bool HasText(string? s) => !string.IsNullOrEmpty(s);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
        _micTimer = DispatcherQueue.CreateTimer();
        _micTimer.Interval = TimeSpan.FromMilliseconds(100);
        _micTimer.Tick += (_, _) => ViewModel.SampleMicLevel();
        _micTimer.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _micTimer?.Stop();
        ViewModel.CancelHotkeyRecording();
        base.OnNavigatedFrom(e);
    }

    private async void OnRemoveBlockRule(object sender, RoutedEventArgs e) => await ViewModel.RemoveBlockRuleCommand.ExecuteAsync((BlockRule)((FrameworkElement)sender).Tag);
    private void OnHotkeyClick(object sender, RoutedEventArgs e) => ViewModel.BeginHotkeyRecording((HotkeyItem)((FrameworkElement)sender).Tag);
    private void OnHotkeyLostFocus(object sender, RoutedEventArgs e) => ViewModel.CancelHotkeyRecording();

    /// <summary>While a row records, every key press goes to the recorder (Escape cancels); the button does not click.</summary>
    private void OnHotkeyPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var item = (HotkeyItem)((FrameworkElement)sender).Tag;
        if (!item.IsRecording) return;
        e.Handled = true;
        uint mods = 0;
        if (IsDown(VirtualKey.Control)) mods |= HotkeyRules.Ctrl;
        if (IsDown(VirtualKey.Menu)) mods |= HotkeyRules.Alt;
        if (IsDown(VirtualKey.Shift)) mods |= HotkeyRules.Shift;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) mods |= HotkeyRules.Win;
        ViewModel.RecordHotkey(item, mods, (uint)e.Key);
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnRemoveDndWindow(object sender, RoutedEventArgs e) => ViewModel.RemoveDndWindowCommand.Execute((DndWindowItem)((FrameworkElement)sender).Tag);
    private async void OnRevokeClient(object sender, RoutedEventArgs e) => await ViewModel.RevokeApiClientCommand.ExecuteAsync((LocalApiClient)((FrameworkElement)sender).Tag);

    private async void OnDeleteAllClick(object sender, RoutedEventArgs e)
    {
        var d = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = _loc["Settings_DeleteAllConfirmTitle"], Content = _loc["Settings_DeleteAllConfirmBody"],
            PrimaryButtonText = _loc["Common_Delete"], CloseButtonText = _loc["Common_Cancel"], DefaultButton = ContentDialogButton.Close,
            FlowDirection = _loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        if (await d.ShowAsync() == ContentDialogResult.Primary) await ViewModel.DeleteAllDataAsync();
    }

    private async void OnLicensesClick(object sender, RoutedEventArgs e)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        var text = File.Exists(path) ? await File.ReadAllTextAsync(path) : "THIRD-PARTY-NOTICES.txt";
        await new ContentDialog
        {
            XamlRoot = XamlRoot, Title = _loc["Settings_Licenses/Header"], CloseButtonText = _loc["Common_Close"],
            Content = new ScrollViewer { MaxHeight = 480, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight, IsTextSelectionEnabled = true } },
        }.ShowAsync();
    }
}
