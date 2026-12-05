using System.Runtime.InteropServices;
using Autocup.App.Services;
using Autocup.App.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using WinRT.Interop;

namespace Autocup.App;

public sealed partial class MainWindow : Window
{
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint WM_SETICON = 0x0080;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = new(1);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private bool _isExplicitExit;

    public IRelayCommand ShowWindowCommand { get; }

    public MainWindow()
    {
        ShowWindowCommand = new RelayCommand(RestoreWindow);
        InitializeComponent();

        AppWindow.Resize(new SizeInt32(760, 500));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 680;
            presenter.PreferredMinimumHeight = 450;
        }

        ApplySafeIcons();
        SyncSystemTitleBarTheme();

        Closed += OnWindowClosed;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private void ApplySafeIcons()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
            if (File.Exists(icoPath))
            {
                AppWindow.SetIcon(icoPath);

                var hwnd = WindowNative.GetWindowHandle(this);
                var hSmall = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                var hBig = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
                if (hSmall != IntPtr.Zero) SendMessage(hwnd, WM_SETICON, ICON_SMALL, hSmall);
                if (hBig != IntPtr.Zero) SendMessage(hwnd, WM_SETICON, ICON_BIG, hBig);

                TrayIcon.IconSource = new BitmapImage(new Uri(icoPath));
            }
        }
        catch { }
    }

    private void OnThemeChanged(object sender, object args) => SyncSystemTitleBarTheme();

    private void SyncSystemTitleBarTheme()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            int useDark = RootGrid.ActualTheme == ElementTheme.Dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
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
            Type pageType = tag switch
            {
                "Dashboard" => typeof(DashboardPage),
                "Rules" => typeof(RulesPage),
                "History" => typeof(HistoryPage),
                _ => typeof(DashboardPage)
            };
            ContentFrame.Navigate(pageType);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
            if (!_isExplicitExit && settings.CurrentRules.MinimizeToTrayOnClose)
            {
                args.Handled = true;
                AppWindow.Hide();
            }
        }
        catch { }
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
        try { TrayIcon.Dispose(); } catch { }
        Application.Current.Exit();
    }
}
