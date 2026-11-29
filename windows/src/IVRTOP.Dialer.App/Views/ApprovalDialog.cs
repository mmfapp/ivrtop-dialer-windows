using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IVRTOP.Dialer.App.Views;

/// <summary>User consent for a new Local API client. Auto-dial is OFF unless explicitly ticked.</summary>
public static class ApprovalDialog
{
    public static async Task<(bool Approved, bool AllowAutoDial)> ShowAsync(XamlRoot root, ILocalizer loc, string name, string clientId, string? processPath)
    {
        var autoDial = new CheckBox { Content = loc["LocalApi_AllowAutoDial"], IsChecked = false };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = loc.Format("LocalApi_ApproveBody", name), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = $"ID: {clientId}", FlowDirection = FlowDirection.LeftToRight, Opacity = 0.7 });
        if (processPath is not null)
            body.Children.Add(new TextBlock { Text = processPath, FlowDirection = FlowDirection.LeftToRight, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        body.Children.Add(autoDial);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = loc["LocalApi_ApproveTitle"],
            Content = body,
            PrimaryButtonText = loc["Common_Allow"],
            CloseButtonText = loc["Common_Deny"],
            DefaultButton = ContentDialogButton.Close, // safe default
            FlowDirection = loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        var r = await dialog.ShowAsync();
        return (r == ContentDialogResult.Primary, r == ContentDialogResult.Primary && autoDial.IsChecked == true);
    }
}
