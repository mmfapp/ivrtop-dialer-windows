using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class FavoritesPage : Page
{
    public FavoritesViewModel ViewModel { get; } = App.Services.GetRequiredService<FavoritesViewModel>();
    public FavoritesPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) { base.OnNavigatedTo(e); await ViewModel.LoadAsync(); }

    private async void OnItemClick(object sender, ItemClickEventArgs e) => await ViewModel.CallCommand.ExecuteAsync((Contact)e.ClickedItem);
}

public sealed partial class VoicemailPage : Page
{
    public VoicemailViewModel ViewModel { get; } = App.Services.GetRequiredService<VoicemailViewModel>();
    public VoicemailPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) { base.OnNavigatedTo(e); await ViewModel.LoadAsync(); }

    public Visibility NotAvailable(bool available) => available ? Visibility.Collapsed : Visibility.Visible;

    private async void OnCallMailbox(object sender, RoutedEventArgs e) => await ViewModel.CallVoicemailCommand.ExecuteAsync((AccountStatus)((FrameworkElement)sender).Tag);
    private async void OnCallBack(object sender, RoutedEventArgs e) => await ViewModel.CallBackCommand.ExecuteAsync((VoicemailMessage)((FrameworkElement)sender).Tag);
    private async void OnDelete(object sender, RoutedEventArgs e) => await ViewModel.DeleteCommand.ExecuteAsync((VoicemailMessage)((FrameworkElement)sender).Tag);
}

public sealed partial class ExtensionsPage : Page
{
    public ExtensionsViewModel ViewModel { get; } = App.Services.GetRequiredService<ExtensionsViewModel>();
    public ExtensionsPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) { base.OnNavigatedTo(e); await ViewModel.LoadAsync(); }

    public static Brush StateBrush(BlfState s) => (Brush)Application.Current.Resources[s switch
    {
        BlfState.Available => "StatusOnlineBrush",
        BlfState.Ringing => "StatusConnectingBrush",
        BlfState.Busy or BlfState.OnHold => "StatusErrorBrush",
        _ => "StatusOfflineBrush",
    }];

    public static string StateText(BlfState s) => App.Services.GetRequiredService<ILocalizer>()[$"Blf_{s}"];

    private async void OnCall(object sender, RoutedEventArgs e) => await ViewModel.CallCommand.ExecuteAsync((ExtensionEntry)((FrameworkElement)sender).Tag);
    private async void OnTransfer(object sender, RoutedEventArgs e) => await ViewModel.TransferToCommand.ExecuteAsync((ExtensionEntry)((FrameworkElement)sender).Tag);
}
