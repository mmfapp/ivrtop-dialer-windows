using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class AccountEditorDialog : ContentDialog
{
    public AccountEditorViewModel Vm { get; } = App.Services.GetRequiredService<AccountEditorViewModel>();

    public AccountEditorDialog()
    {
        InitializeComponent();
        FlowDirection = App.Services.GetRequiredService<ILocalizer>().IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    public static async Task<bool> ShowAsync(XamlRoot root, SipAccount? account, bool asNew = false)
    {
        var d = new AccountEditorDialog { XamlRoot = root };
        d.Vm.Load(account, asNew);
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    public bool NotBusy(bool busy) => !busy;
    public bool HasText(string? s) => !string.IsNullOrEmpty(s);

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try { args.Cancel = !await Vm.SaveAsync(); }
        finally { deferral.Complete(); }
    }
}
