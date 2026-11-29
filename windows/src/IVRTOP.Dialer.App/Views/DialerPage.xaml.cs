using IVRTOP.Dialer.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace IVRTOP.Dialer.App.Views;

public sealed partial class DialerPage : Page
{
    public DialerViewModel Vm { get; } = App.Services.GetRequiredService<DialerViewModel>();

    public DialerPage() => InitializeComponent();

    public bool HasText(string? s) => !string.IsNullOrEmpty(s);
    public Visibility TextVisibility(string? s) => string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        // Typing digits anywhere on the page goes straight into the number field.
        NumberBox.Focus(FocusState.Programmatic);
        NumberBox.SelectionStart = Vm.Number.Length;
    }

    private void OnKey(object? sender, string key)
    {
        Vm.PressCommand.Execute(key);
        NumberBox.SelectionStart = Vm.Number.Length;
    }

    private void OnPlus(object? sender, EventArgs e) => Vm.PressPlusCommand.Execute(null);

    private void OnNumberKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                Vm.CallCommand.Execute(null);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                Vm.ClearCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnBackspaceHolding(object sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState == Microsoft.UI.Input.HoldingState.Started) Vm.ClearCommand.Execute(null);
    }

    private void OnPasteAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Normalized paste (strips spaces / dashes / bidi marks, keeps * # + and extensions).
        Vm.PasteCommand.Execute(null);
        args.Handled = true;
    }

    private void OnCopyAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Vm.CopyCommand.Execute(null);
        args.Handled = true;
    }

    private void OnSuggestionClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DialSuggestion s) Vm.Number = s.Number; // fill only; user presses Call
        NumberBox.Focus(FocusState.Programmatic);
    }
}
