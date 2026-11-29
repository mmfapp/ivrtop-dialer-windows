using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace IVRTOP.Dialer.App.Controls;

public sealed partial class ActiveCallPanel : UserControl
{
    public CallsViewModel Vm { get; } = App.Services.GetRequiredService<CallsViewModel>();

    public ActiveCallPanel() => InitializeComponent();

    public Visibility IsNotRinging(bool ringing) => ringing ? Visibility.Collapsed : Visibility.Visible;
    public bool HasError(string? e) => !string.IsNullOrEmpty(e);

    private void OnDtmfKey(object? sender, string key) => Vm.Focused?.SendDigitCommand.Execute(key);

    private void OnAddCallClick(object sender, RoutedEventArgs e) => App.Services.GetRequiredService<WindowManager>().ShowMain("dialer");
}

/// <summary>4-bar call quality indicator (from the E-model MOS estimate).</summary>
public sealed partial class SignalBars : StackPanel
{
    public static readonly DependencyProperty BarsProperty =
        DependencyProperty.Register(nameof(Bars), typeof(int), typeof(SignalBars), new PropertyMetadata(0, (d, _) => ((SignalBars)d).Update()));

    public int Bars { get => (int)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }

    public SignalBars()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        VerticalAlignment = VerticalAlignment.Bottom;
        FlowDirection = FlowDirection.LeftToRight;
        for (var i = 0; i < 4; i++) Children.Add(new Rectangle { Width = 3, Height = 4 + i * 3, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Bottom });
        Update();
    }

    private void Update()
    {
        var on = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[Bars >= 3 ? "StatusOnlineBrush" : Bars == 2 ? "StatusConnectingBrush" : "StatusErrorBrush"];
        var off = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrongFillColorDisabledBrush"];
        for (var i = 0; i < Children.Count; i++) ((Rectangle)Children[i]).Fill = i < Bars ? on : off;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, $"{Bars}/4");
    }
}
