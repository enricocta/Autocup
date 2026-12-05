using System.Runtime.InteropServices;
using Autocup.App.Services;
using Autocup.App.Views;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WinRT.Interop;

namespace Autocup.App;

public sealed partial class MainWindow : Window
{
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint WM_SETICON = 0x0080;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = new(1);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr SetClassLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private bool _isExplicitExit;

    public IRelayCommand ShowWindowCommand { get; }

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

        ApplyWindowAndTaskbarIcons();

        Closed += OnWindowClosed;
        RootNav.SelectedItem = RootNav.MenuItems[0];
    }

    private void ApplyWindowAndTaskbarIcons()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
            if (!File.Exists(icoPath))
                return;

            AppWindow.SetIcon(icoPath);

            var hwnd = WindowNative.GetWindowHandle(this);
            var hSmall = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
            var hBig = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);

            if (hSmall != IntPtr.Zero)
            {
                SendMessage(hwnd, WM_SETICON, ICON_SMALL, hSmall);
                SetClassLongPtrW(hwnd, GCLP_HICONSM, hSmall);
            }

            if (hBig != IntPtr.Zero)
            {
                SendMessage(hwnd, WM_SETICON, ICON_BIG, hBig);
                SetClassLongPtrW(hwnd, GCLP_HICON, hBig);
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
