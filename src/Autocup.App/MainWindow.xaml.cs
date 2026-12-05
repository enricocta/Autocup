using System.Runtime.InteropServices;
using Autocup.App.Services;
using Autocup.App.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Autocup.App;

public sealed partial class MainWindow : Window
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    private bool _isExplicitExit;

    public IRelayCommand ShowWindowCommand { get; }

    static MainWindow()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Autocup");
                Directory.CreateDirectory(dir);
                File.WriteAllText(
                    Path.Combine(dir, "crash.log"),
                    e.ExceptionObject?.ToString() ?? "Unknown startup error");
            }
            catch { }
        };
    }

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(RestoreWindow);
        InitializeComponent();

        AppWindow.Resize(new SizeInt32(780, 520));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 680;
            presenter.PreferredMinimumHeight = 460;
        }

        ApplyWindowAndTrayIcons();

        Closed += OnWindowClosed;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private void ApplyWindowAndTrayIcons()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
            if (File.Exists(icoPath))
            {
                AppWindow.SetIcon(icoPath);
            }
            else
            {
                var hIcon = LoadIconW(GetModuleHandleW(null), new IntPtr(32512));
                if (hIcon != IntPtr.Zero)
                    AppWindow.SetIcon(Win32Interop.GetIconIdFromIcon(hIcon));
            }
        }
        catch { }

        try
        {
            var trayPngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Square44x44Logo.png");
            if (File.Exists(trayPngPath))
            {
                TrayIcon.IconSource = new BitmapImage(new Uri(trayPngPath));
            }
        }
        catch { }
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
