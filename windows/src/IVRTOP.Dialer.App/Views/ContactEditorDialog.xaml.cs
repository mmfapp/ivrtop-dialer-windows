using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class ContactEditorDialog : ContentDialog
{
    public ContactEditorViewModel Vm { get; } = App.Services.GetRequiredService<ContactEditorViewModel>();

    public ContactEditorDialog()
    {
        InitializeComponent();
        var loc = App.Services.GetRequiredService<ILocalizer>();
        FlowDirection = loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    public static async Task<bool> ShowAsync(XamlRoot root, Contact? contact, string? presetNumber = null)
    {
        var d = new ContactEditorDialog { XamlRoot = root };
        d.Vm.Load(contact, presetNumber);
        var saved = await d.ShowAsync() == ContentDialogResult.Primary;
        if (!saved) d.Vm.Discard();
        return saved;
    }

    private async void OnChoosePhoto(object sender, RoutedEventArgs e)
    {
        var loc = App.Services.GetRequiredService<ILocalizer>();
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Services.GetRequiredService<Services.WindowManager>().Main!));
        foreach (var t in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".heic", ".webp" }) picker.FileTypeFilter.Add(t);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        try { Vm.SetPhoto(await Services.ContactPhotoService.ImportAsync(file)); }
        catch (Services.ContactPhotoService.PhotoException ex) { Vm.Error = loc[ex.Message == "too-large" ? "ContactEditor_PhotoTooLarge" : "ContactEditor_PhotoUnreadable"]; }
    }

    public bool HasError(string? e) => !string.IsNullOrEmpty(e);

    private void OnRemovePhone(object sender, RoutedEventArgs e) => Vm.RemovePhoneCommand.Execute(((FrameworkElement)sender).Tag);

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try { args.Cancel = !await Vm.SaveAsync(); }
        finally { deferral.Complete(); }
    }
}
