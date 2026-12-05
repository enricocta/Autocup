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
using Windows.UI;
using WinRT.Interop;

namespace Autocup.App;

public sealed partial class MainWindow : Window
{
    public static MainWindow? Current { get; private set; }
    public ElementTheme CurrentTheme => RootGrid.ActualTheme;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint WM_SETICON = 0x0080;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;
    private const int SM_CXICON = 11;
    private const int SM_CYICON = 12;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = new(1);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr SetClassLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private IntPtr _hSmallIcon;
    private IntPtr _hBigIcon;
    private bool _iconsInitialized;
    private bool _isExplicitExit;

    public IRelayCommand ShowWindowCommand { get; }

    public MainWindow()
    {
        Current = this;
        ShowWindowCommand = new RelayCommand(RestoreWindow);
        InitializeComponent();

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
        }
        catch { }

        AppWindow.Resize(new SizeInt32(760, 500));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 680;
            presenter.PreferredMinimumHeight = 450;
        }

        ApplySafeIcons();
        SyncSystemTitleBarTheme();

        Activated += (_, _) =>
        {
            ApplySafeIcons();
            SyncSystemTitleBarTheme();
        };
        Closed += OnWindowClosed;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    public void NavigateToSettings()
    {
        RootNav.SelectedItem = RootNav.SettingsItem;
    }

    private void ApplySafeIcons()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");

            if (_hSmallIcon == IntPtr.Zero && _hBigIcon == IntPtr.Zero)
            {
                int smW = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
                int smH = Math.Max(16, GetSystemMetrics(SM_CYSMICON));
                int lgW = Math.Max(32, GetSystemMetrics(SM_CXICON));
                int lgH = Math.Max(32, GetSystemMetrics(SM_CYICON));

                if (File.Exists(icoPath))
                {
                    _hSmallIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, smW, smH, LR_LOADFROMFILE);
                    _hBigIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, lgW, lgH, LR_LOADFROMFILE);
                }

                if ((_hSmallIcon == IntPtr.Zero || _hBigIcon == IntPtr.Zero) && !string.IsNullOrEmpty(Environment.ProcessPath))
                {
                    ExtractIconExW(Environment.ProcessPath, 0, out IntPtr extBig, out IntPtr extSmall, 1);
                    if (_hSmallIcon == IntPtr.Zero)
                    {
                        _hSmallIcon = extSmall != IntPtr.Zero ? extSmall : extBig;
                    }
                    if (_hBigIcon == IntPtr.Zero)
                    {
                        _hBigIcon = extBig != IntPtr.Zero ? extBig : extSmall;
                    }
                }
            }

            var hwnd = WindowNative.GetWindowHandle(this);
            if (_hSmallIcon != IntPtr.Zero)
            {
                SendMessage(hwnd, WM_SETICON, ICON_SMALL, _hSmallIcon);
                SetClassLongPtrW(hwnd, GCLP_HICONSM, _hSmallIcon);
            }
            if (_hBigIcon != IntPtr.Zero)
            {
                SendMessage(hwnd, WM_SETICON, ICON_BIG, _hBigIcon);
                SetClassLongPtrW(hwnd, GCLP_HICON, _hBigIcon);
            }

            var titleIcon = _hSmallIcon != IntPtr.Zero ? _hSmallIcon : _hBigIcon;
            if (titleIcon != IntPtr.Zero)
            {
                AppWindow.SetIcon(Win32Interop.GetIconIdFromIcon(titleIcon));
            }
        }
        catch { }

        if (!_iconsInitialized)
        {
            try
            {
                var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
                if (File.Exists(icoPath))
                {
                    var bmp = new BitmapImage(new Uri(icoPath));
                    TitleBarIcon.Source = bmp;
                    TrayIcon.IconSource = bmp;
                    _iconsInitialized = true;
                }
            }
            catch { }
        }
    }

    private void OnThemeChanged(object sender, object args) => SyncSystemTitleBarTheme();

    private void SyncSystemTitleBarTheme()
    {
        try
        {
            bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
            var hwnd = WindowNative.GetWindowHandle(this);
            int useDark = isDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
            }

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var titleBar = AppWindow.TitleBar;
                titleBar.ButtonBackgroundColor = Colors.Transparent;
                titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

                if (isDark)
                {
                    titleBar.ButtonForegroundColor = Colors.White;
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
                    titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF);
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
                }
                else
                {
                    titleBar.ButtonForegroundColor = Colors.Black;
                    titleBar.ButtonHoverForegroundColor = Colors.Black;
                    titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x15, 0x00, 0x00, 0x00);
                    titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x25, 0x00, 0x00, 0x00);
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0x00, 0x00, 0x00);
                }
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

