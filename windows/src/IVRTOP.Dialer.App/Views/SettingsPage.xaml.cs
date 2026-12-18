using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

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
        base.OnNavigatedFrom(e);
    }

    private async void OnRemoveBlockRule(object sender, RoutedEventArgs e) => await ViewModel.RemoveBlockRuleCommand.ExecuteAsync((BlockRule)((FrameworkElement)sender).Tag);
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
