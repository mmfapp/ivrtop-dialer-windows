using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class AccountsPage : Page
{
    public AccountsViewModel ViewModel { get; } = App.Services.GetRequiredService<AccountsViewModel>();
    private readonly ILocalizer _loc = App.Services.GetRequiredService<ILocalizer>();

    public AccountsPage() => InitializeComponent();

    public Visibility NoAccounts(bool has) => has ? Visibility.Collapsed : Visibility.Visible;

    private static AccountStatusItem I(object sender) => (AccountStatusItem)((FrameworkElement)sender).Tag;

    private async void OnAddClick(object sender, RoutedEventArgs e) => await AccountEditorDialog.ShowAsync(XamlRoot, null);
    private async void OnEdit(object sender, RoutedEventArgs e) => await AccountEditorDialog.ShowAsync(XamlRoot, ViewModel.Manager.Find(I(sender).Id));
    private void OnSetupLinkClick(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SetupPage));
    private async void OnReconnect(object sender, RoutedEventArgs e) => await ViewModel.ReconnectCommand.ExecuteAsync(I(sender));
    private async void OnMakeDefault(object sender, RoutedEventArgs e) => await ViewModel.SetDefaultCommand.ExecuteAsync(I(sender));
    private async void OnToggleEnabled(object sender, RoutedEventArgs e) => await ViewModel.ToggleEnabledCommand.ExecuteAsync(I(sender));

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var item = I(sender);
        var d = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = _loc["Accounts_DeleteConfirmTitle"], Content = item.Name,
            PrimaryButtonText = _loc["Common_Delete"], CloseButtonText = _loc["Common_Cancel"], DefaultButton = ContentDialogButton.Close,
            FlowDirection = _loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        if (await d.ShowAsync() == ContentDialogResult.Primary) await ViewModel.DeleteAsync(item.Id);
    }
}
