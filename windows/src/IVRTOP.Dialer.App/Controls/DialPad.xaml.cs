using IVRTOP.Dialer.Core.Phone;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace IVRTOP.Dialer.App.Controls;

/// <summary>
/// Accessible dial pad: each key has an automation name ("5, J K L, י כ ל") for Narrator, keyboard
/// focus visuals, letters in Latin + Hebrew, and long-press on 0 → '+'.
/// </summary>
public sealed partial class DialPad : UserControl
{
    private static readonly string[] KeyList = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "*", "0", "#"];

    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(DialPad), new PropertyMetadata(false));

    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public double KeySpacing => IsCompact ? 10 : 16;

    public event EventHandler<string>? KeyPressed;
    public event EventHandler? PlusRequested;

    public DialPad()
    {
        InitializeComponent();
        Keys.ItemsSource = KeyList;
    }

    private void OnKeyLoaded(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        var key = (string)b.Tag;
        if (IsCompact) b.Style = (Style)Application.Current.Resources["CompactDialPadKeyStyle"];
        var (latin, hebrew) = T9.KeyLetters.TryGetValue(key[0], out var l) ? l : ("", "");
        if (b.Content is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock letters)
        {
            var hebrewUi = App.Services.GetService(typeof(IVRTOP.Dialer.Core.Abstractions.ILocalizer)) is IVRTOP.Dialer.Core.Abstractions.ILocalizer { IsRightToLeft: true };
            letters.Text = IsCompact
                ? (hebrewUi && hebrew.Length > 0 ? hebrew : latin)   // narrow key: one alphabet only
                : string.Join("  ", new[] { latin, hebrew }.Where(s => s.Length > 0));
        }
        AutomationProperties.SetName(b, string.Join(", ", new[] { key, string.Join(' ', latin.ToCharArray()), string.Join(' ', hebrew.ToCharArray()) }.Where(s => s.Length > 0)));

        if (key == "0")
        {
            b.Holding -= OnZeroHolding;
            b.Holding += OnZeroHolding;
            b.RightTapped -= OnZeroRightTapped;
            b.RightTapped += OnZeroRightTapped;
        }
    }

    private void OnKeyClick(object sender, RoutedEventArgs e) => KeyPressed?.Invoke(this, (string)((Button)sender).Tag);

    private void OnZeroHolding(object sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState == Microsoft.UI.Input.HoldingState.Started) PlusRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnZeroRightTapped(object sender, RightTappedRoutedEventArgs e) => PlusRequested?.Invoke(this, EventArgs.Empty);
}
