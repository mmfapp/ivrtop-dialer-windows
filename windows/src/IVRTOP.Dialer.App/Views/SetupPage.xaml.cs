using IVRTOP.Dialer.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class SetupPage : Page
{
    public SetupViewModel ViewModel { get; } = App.Services.GetRequiredService<SetupViewModel>();

    public SetupPage()
    {
        InitializeComponent();
        ViewModel.Completed += async (_, _) =>
        {
            await Task.Delay(1200); // let the user see "ready"
            App.Services.GetRequiredService<Services.WindowManager>().ShowMain("dialer");
        };
    }

    public Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private void OnCodeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { ViewModel.SubmitCommand.Execute(null); e.Handled = true; }
    }

    private async void OnManualClick(object sender, RoutedEventArgs e)
    {
        if (await AccountEditorDialog.ShowAsync(XamlRoot, null))
            App.Services.GetRequiredService<Services.WindowManager>().ShowMain("dialer");
    }
}
