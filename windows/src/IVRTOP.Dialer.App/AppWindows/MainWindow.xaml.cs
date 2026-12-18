using System.ComponentModel;
using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.App.Views;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace IVRTOP.Dialer.App.AppWindows;

public sealed partial class MainWindow : Window, INotifyPropertyChanged
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["dialer"] = typeof(DialerPage),
        ["contacts"] = typeof(ContactsPage),
        ["favorites"] = typeof(FavoritesPage),
        ["history"] = typeof(HistoryPage),
        ["voicemail"] = typeof(VoicemailPage),
        ["extensions"] = typeof(ExtensionsPage),
        ["accounts"] = typeof(AccountsPage),
        ["settings"] = typeof(SettingsPage),
        ["diagnostics"] = typeof(DiagnosticsPage),
        ["setup"] = typeof(SetupPage),
    };

    public ShellViewModel Shell { get; } = App.Services.GetRequiredService<ShellViewModel>();
    public CallsViewModel Calls { get; } = App.Services.GetRequiredService<CallsViewModel>();
    public AppLockService Lock { get; } = App.Services.GetRequiredService<AppLockService>();
    public FlowDirection RootFlowDirection { get; } = ((Localizer)App.Services.GetRequiredService<ILocalizer>()).FlowDirection;
    public bool HasEngineProblem => Shell.EngineProblem is not null;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow()
    {
        InitializeComponent();
        Title = App.Services.GetRequiredService<ILocalizer>()["AppName"];
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        // Mica on Windows 11, graceful fallback (solid theme background) on Windows 10.
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        else if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()) SystemBackdrop = new DesktopAcrylicBackdrop();

        if (AppWindow.Presenter is OverlappedPresenter p) { p.PreferredMinimumWidth = 420; p.PreferredMinimumHeight = 560; }

        Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.EngineProblem)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasEngineProblem)));
        };
        Root.Loaded += (_, _) => ReserveCaptionButtonsSpace();
        Lock.Attach(this);
        Navigate(Shell.HasAccounts ? "dialer" : "setup");
    }

    /// <summary>
    /// The caption buttons stay physically on the right even in an RTL UI, while XAML mirrors Padding.
    /// Reserve their width on the correct visual side using the real insets (DPI aware).
    /// </summary>
    private void ReserveCaptionButtonsSpace()
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        var inset = AppWindow.TitleBar.RightInset / scale + 8;
        AppTitleBar.Padding = RootFlowDirection == FlowDirection.RightToLeft
            ? new Thickness(inset, 0, 16, 0)   // Left == visual right in RTL
            : new Thickness(16, 0, inset, 0);
    }

    public Visibility BadgeVisible(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VisibleWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public void Navigate(string tag)
    {
        if (!Pages.TryGetValue(tag, out var type)) return;
        if (ContentFrame.CurrentSourcePageType != type)
            ContentFrame.Navigate(type, null, new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight });
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (tag == "settings") Nav.SelectedItem = Nav.SettingsItem;
        else if (tag == "setup") Nav.SelectedItem = null; // setup is not a menu item
        else if (item is not null) Nav.SelectedItem = item;
    }

    /// <summary>Shows the setup page with a confirmation card for an ivrtop-dialer://setup link.</summary>
    public void ShowSetupLink(IReadOnlyDictionary<string, string> parameters)
    {
        Navigate("setup");
        if (ContentFrame.Content is SetupPage page) page.ViewModel.LoadFromActivation(parameters);
    }

    public void SearchContacts(string number)
    {
        Navigate("contacts");
        if (ContentFrame.Content is ContactsPage page) page.ViewModel.Query = number;
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is null && !args.IsSettingsSelected) return;
        var tag = args.IsSettingsSelected ? "settings" : (args.SelectedItem as NavigationViewItem)?.Tag as string;
        if (tag is not null && Pages.TryGetValue(tag, out var type) && ContentFrame.CurrentSourcePageType != type)
            ContentFrame.Navigate(type, null, args.RecommendedNavigationTransitionInfo);
    }

    private void OnCompactClick(object sender, RoutedEventArgs e) => App.Services.GetRequiredService<WindowManager>().SwitchToCompact();
}
