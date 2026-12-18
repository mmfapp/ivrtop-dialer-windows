using IVRTOP.Dialer.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IVRTOP.Dialer.App.Controls;

public sealed partial class LockOverlay : UserControl
{
    public AppLockService Lock { get; } = App.Services.GetRequiredService<AppLockService>();

    public LockOverlay() => InitializeComponent();

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        var windows = App.Services.GetRequiredService<WindowManager>();
        Window? owner = windows.Main?.Content?.XamlRoot == XamlRoot ? windows.Main : windows.Compact;
        if (owner is null) return;
        ((Button)sender).IsEnabled = false;
        try { await Lock.UnlockAsync(owner); }
        finally { ((Button)sender).IsEnabled = true; }
    }
}
