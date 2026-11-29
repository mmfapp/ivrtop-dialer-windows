using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; } = App.Services.GetRequiredService<HistoryViewModel>();
    private readonly ILocalizer _loc = App.Services.GetRequiredService<ILocalizer>();

    public HistoryPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadAsync();
    }

    private static HistoryItem I(object sender) => (HistoryItem)((FrameworkElement)sender).Tag;

    private void OnFilterChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string t && Enum.TryParse<HistoryFilterKind>(t, out var f)) ViewModel.Filter = f;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var a in e.AddedItems.OfType<HistoryItem>()) a.IsSelected = true;
        foreach (var r in e.RemovedItems.OfType<HistoryItem>()) r.IsSelected = false;
    }

    private async void OnRedial(object sender, RoutedEventArgs e) => await ViewModel.RedialCommand.ExecuteAsync(I(sender));
    private void OnCopy(object sender, RoutedEventArgs e) => ViewModel.CopyNumberCommand.Execute(I(sender));
    private async void OnBlock(object sender, RoutedEventArgs e) => await ViewModel.BlockCommand.ExecuteAsync(I(sender));
    private async void OnDelete(object sender, RoutedEventArgs e) => await ViewModel.DeleteCommand.ExecuteAsync(I(sender));

    private async void OnCreateContact(object sender, RoutedEventArgs e) =>
        await ContactEditorDialog.ShowAsync(XamlRoot, null, I(sender).Record.RemoteNumber);

    private async void OnDetails(object sender, RoutedEventArgs e)
    {
        var r = I(sender).Record;
        var text = string.Join(Environment.NewLine,
            $"{_loc["History_DetailDirection"]}: {_loc[$"Direction_{r.Direction}"]}",
            $"{_loc["History_DetailOutcome"]}: {_loc[$"Outcome_{r.Outcome}"]}",
            $"{_loc["History_DetailStarted"]}: {r.StartedAt.ToLocalTime():dd/MM/yyyy HH:mm:ss}",
            $"{_loc["History_DetailDuration"]}: {r.Duration:hh\\:mm\\:ss}",
            $"{_loc["History_DetailSipStatus"]}: {r.SipStatusCode} {r.EndReason}",
            $"Call-ID: {r.SipCallId}");
        await new ContentDialog { XamlRoot = XamlRoot, Title = I(sender).Title, Content = new TextBlock { Text = text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap }, CloseButtonText = _loc["Common_Close"] }.ShowAsync();
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = $"call-history-{DateTime.Now:yyyyMMdd}" };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Services.GetRequiredService<Services.WindowManager>().Main!));
        picker.FileTypeChoices.Add("CSV", [".csv"]);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await using var s = await file.OpenStreamForWriteAsync();
        s.SetLength(0);
        await ViewModel.ExportCsvAsync(s);
    }
}
