using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
        return await d.ShowAsync() == ContentDialogResult.Primary;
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
