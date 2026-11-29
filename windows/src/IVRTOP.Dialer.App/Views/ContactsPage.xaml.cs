using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class ContactsPage : Page
{
    public ContactsViewModel ViewModel { get; } = App.Services.GetRequiredService<ContactsViewModel>();
    private readonly ILocalizer _loc = App.Services.GetRequiredService<ILocalizer>();

    public ContactsPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private static Contact C(object sender) => (Contact)((FrameworkElement)sender).Tag;

    private async void OnCallFirstClick(object sender, RoutedEventArgs e)
    {
        var c = C(sender);
        if (c.Phones.Count == 1) await ViewModel.CallCommand.ExecuteAsync(c.Phones[0]);
        else if (c.Phones.Count > 1)
        {
            var menu = new MenuFlyout();
            foreach (var p in c.Phones)
            {
                var item = new MenuFlyoutItem { Text = $"{_loc[$"PhoneLabel_{p.Label}"]}: {p.Number}" };
                item.Click += async (_, _) => await ViewModel.CallCommand.ExecuteAsync(p);
                menu.Items.Add(item);
            }
            menu.ShowAt((FrameworkElement)sender);
        }
        else if (c.SipUri is not null) await ViewModel.CallSipCommand.ExecuteAsync(c);
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (await ContactEditorDialog.ShowAsync(XamlRoot, null)) await ViewModel.LoadAsync();
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (await ContactEditorDialog.ShowAsync(XamlRoot, C(sender))) await ViewModel.LoadAsync();
    }

    private async void OnFavoriteClick(object sender, RoutedEventArgs e) => await ViewModel.ToggleFavoriteCommand.ExecuteAsync(C(sender));

    private async void OnBlockClick(object sender, RoutedEventArgs e)
    {
        foreach (var p in C(sender).Phones) await ViewModel.BlockCommand.ExecuteAsync(p);
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var c = C(sender);
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = _loc["Contacts_DeleteConfirmTitle"], Content = c.DisplayName,
            PrimaryButtonText = _loc["Common_Delete"], CloseButtonText = _loc["Common_Cancel"], DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() == ContentDialogResult.Primary) await ViewModel.DeleteCommand.ExecuteAsync(c);
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Services.GetRequiredService<Services.WindowManager>().Main!));
        picker.FileTypeFilter.Add(".csv");
        picker.FileTypeFilter.Add(".vcf");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        await using var s = await file.OpenStreamForReadAsync();
        await ViewModel.ImportAsync(s, file.FileType);
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = "contacts" };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Services.GetRequiredService<Services.WindowManager>().Main!));
        picker.FileTypeChoices.Add("CSV", [".csv"]);
        picker.FileTypeChoices.Add("vCard", [".vcf"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await using var s = await file.OpenStreamForWriteAsync();
        s.SetLength(0);
        await ViewModel.ExportAsync(s, file.FileType);
    }
}
