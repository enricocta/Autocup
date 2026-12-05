using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Autocup.App;

public sealed partial class EjectPromptWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint WM_SETICON = 0x0080;

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_ALIAS = 0x00010000;
    private const uint MB_ICONASTERISK = 0x00000040;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySoundW(string pszSound, IntPtr hmod, uint fdwSound);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    private readonly TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _completed;

    public EjectPromptWindow(string deviceDisplayName)
    {
        InitializeComponent();

        MessageText.Text = $"Backup for \"{deviceDisplayName}\" is complete.\nDo you want to safely eject this device now?";

        if (MainWindow.Current is not null)
        {
            DialogRoot.RequestedTheme = MainWindow.Current.CurrentTheme;
        }

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarGrid);
        }
        catch { }

        const int width = 430;
        const int height = 216;
        AppWindow.Resize(new SizeInt32(width, height));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(true, true);
        }

        try
        {
            var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            int x = displayArea.WorkArea.X + (displayArea.WorkArea.Width - width) / 2;
            int y = displayArea.WorkArea.Y + (displayArea.WorkArea.Height - height) / 2;
            AppWindow.Move(new PointInt32(x, y));
        }
        catch { }

        LoadBrandIcon();
        ApplyWin11FrameStyling();
        Closed += (_, _) => Complete(false);
    }

    public Task<bool> ShowAndWaitAsync()
    {
        Activate();
        BringToTopmostForeground();
        PlayNotificationSound();
        YesButton.Focus(FocusState.Programmatic);
        return _tcs.Task;
    }

    private static void PlayNotificationSound()
    {
        try
        {
            if (!PlaySoundW("Notification.Default", IntPtr.Zero, SND_ALIAS | SND_ASYNC | SND_NODEFAULT))
            {
                MessageBeep(MB_ICONASTERISK);
            }
        }
        catch
        {
            try { MessageBeep(MB_ICONASTERISK); } catch { }
        }
    }

    private void LoadBrandIcon()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Autocup.ico");
            if (!File.Exists(icoPath))
                return;

            TitleBarIcon.Source = new BitmapImage(new Uri(icoPath));

            var hwnd = WindowNative.GetWindowHandle(this);
            IntPtr hIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
            if (hIcon != IntPtr.Zero)
            {
                SendMessage(hwnd, WM_SETICON, IntPtr.Zero, hIcon);
                AppWindow.SetIcon(Win32Interop.GetIconIdFromIcon(hIcon));
            }
        }
        catch { }
    }

    private void ApplyWin11FrameStyling()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            int cornerPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            bool isDark = DialogRoot.ActualTheme == ElementTheme.Dark;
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
                    titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C);
                    titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0xFF, 0xA8, 0x24, 0x17);
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
                }
                else
                {
                    titleBar.ButtonForegroundColor = Colors.Black;
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C);
                    titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0xFF, 0xA8, 0x24, 0x17);
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0x00, 0x00, 0x00);
                }
            }
        }
        catch { }
    }

    private void BringToTopmostForeground()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            IntPtr fgHwnd = GetForegroundWindow();
            uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out _) : 0;
            uint curThread = GetCurrentThreadId();

            if (fgThread != 0 && fgThread != curThread)
            {
                AttachThreadInput(curThread, fgThread, true);
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                SetForegroundWindow(hwnd);
                AttachThreadInput(curThread, fgThread, false);
            }
            else
            {
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                SetForegroundWindow(hwnd);
            }
        }
        catch { }
    }

    private void Complete(bool result)
    {
        if (_completed) return;
        _completed = true;
        _tcs.TrySetResult(result);
    }

    private void OnYesClick(object sender, RoutedEventArgs e)
    {
        Complete(true);
        Close();
    }

    private void OnNoClick(object sender, RoutedEventArgs e)
    {
        Complete(false);
        Close();
    }

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Complete(false);
            Close();
        }
        else if (e.Key == VirtualKey.Enter && NoButton.FocusState == FocusState.Unfocused)
        {
            e.Handled = true;
            Complete(true);
            Close();
        }
    }
}
