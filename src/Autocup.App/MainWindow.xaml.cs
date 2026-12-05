using Autocup.App.Services;
using Autocup.App.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Autocup.App;

public sealed partial class MainWindow : Window
{
    private bool _isExplicitExit;

    public IRelayCommand ShowWindowCommand { get; }

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(RestoreWindow);
        InitializeComponent();

        try
        {
            AppWindow.Resize(new SizeInt32(780, 520));
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 680;
                presenter.PreferredMinimumHeight = 460;
            }

            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
            if (File.Exists(icoPath))
            {
                AppWindow.SetIcon(icoPath);
                TrayIcon.IconSource = new BitmapImage(new Uri(icoPath));
            }
        }
        catch { }

        Closed += OnWindowClosed;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItemContainer?.Tag is string tag)
        {
            Type? pageType = tag switch
            {
                "Dashboard" => typeof(DashboardPage),
                "Rules" => typeof(RulesPage),
                "Cards" => typeof(CardsPage),
                "History" => typeof(HistoryPage),
                _ => typeof(DashboardPage)
            };
            ContentFrame.Navigate(pageType);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        if (!_isExplicitExit && settings.CurrentRules.MinimizeToTrayOnClose)
        {
            args.Handled = true;
            AppWindow.Hide();
        }
    }

    private void RestoreWindow()
    {
        AppWindow.Show();
        Activate();
    }

    private void OnOpenWindowClick(object sender, RoutedEventArgs e) => RestoreWindow();

    private void OnExitAppClick(object sender, RoutedEventArgs e)
    {
        _isExplicitExit = true;
        TrayIcon.Dispose();
        Application.Current.Exit();
    }
}
