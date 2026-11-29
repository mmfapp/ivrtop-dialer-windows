using IVRTOP.Dialer.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class DiagnosticsPage : Page
{
    public DiagnosticsViewModel ViewModel { get; } = App.Services.GetRequiredService<DiagnosticsViewModel>();

    public DiagnosticsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Refresh();
    }

    private async void OnBundleClick(object sender, RoutedEventArgs e)
    {
        var path = await ViewModel.CreateSupportBundleAsync();
        BundlePath.Text = path;
        await Windows.System.Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(path)!);
    }
}
