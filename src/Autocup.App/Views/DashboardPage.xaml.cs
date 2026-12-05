using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Autocup.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class DashboardPage : Page
{
    private const uint MB_YESNO = 0x00000004;
    private const uint MB_ICONQUESTION = 0x00000020;
    private const uint MB_SYSTEMMODAL = 0x00001000;
    private const uint MB_SETFOREGROUND = 0x00010000;
    private const uint MB_TOPMOST = 0x00040000;
    private const int IDYES = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    private static readonly MultiBackupManager BackupManager = new();
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    private readonly DispatcherTimer _autoDetectTimer;
    private List<DetectedDeviceItem> _currentDevices = [];
    private DetectedDeviceItem? _selectedDevice;

    public DashboardPage()
    {
        InitializeComponent();

        BackupManager.ConfirmEjectDeviceAsync = PromptConfirmEjectGlobalAsync;
        TransfersItemsControl.ItemsSource = BackupManager.ActiveJobs;
        BackupManager.ActiveJobs.CollectionChanged += OnJobsCollectionChanged;
        foreach (var job in BackupManager.ActiveJobs)
        {
            job.PropertyChanged += OnJobPropertyChanged;
        }
        UpdateActiveTransfersState();

        RefreshDestinationLabel();
        RefreshDevices();

        _autoDetectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _autoDetectTimer.Tick += (_, _) => RefreshDevices();
        _autoDetectTimer.Start();

        Unloaded += (_, _) =>
        {
            _autoDetectTimer.Stop();
            BackupManager.ActiveJobs.CollectionChanged -= OnJobsCollectionChanged;
            foreach (var job in BackupManager.ActiveJobs)
            {
                job.PropertyChanged -= OnJobPropertyChanged;
            }
        };
    }

    /// <summary>
    /// Displays an always-on-top system modal confirmation over any active window (even when Autocup is unfocused or in tray).
    /// </summary>
    private static async Task<bool> PromptConfirmEjectGlobalAsync(DetectedDeviceItem device)
    {
        await DialogGate.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                int response = MessageBoxW(
                    IntPtr.Zero,
                    $"Backup for \"{device.DisplayName}\" is complete.\n\nDo you want to safely eject this device now?",
                    "Autocup — Safely Eject Device?",
                    MB_YESNO | MB_ICONQUESTION | MB_SYSTEMMODAL | MB_SETFOREGROUND | MB_TOPMOST);

                return response == IDYES;
            });
        }
        finally
        {
            DialogGate.Release();
        }
    }

    private void OnPageThemeChanged(FrameworkElement sender, object args) =>
        BackupManager.RefreshAllThemeBrushes();

    private void OnJobsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (BackupJobItem job in e.NewItems)
                job.PropertyChanged += OnJobPropertyChanged;
        }
        if (e.OldItems is not null)
        {
            foreach (BackupJobItem job in e.OldItems)
                job.PropertyChanged -= OnJobPropertyChanged;
        }
        UpdateActiveTransfersState();
    }

    private void OnJobPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupJobItem.IsActive))
        {
            UpdateClearFinishedVisibility();
        }
    }

    private void UpdateActiveTransfersState()
    {
        bool hasJobs = BackupManager.ActiveJobs.Count > 0;
        NoActiveBackupPlaceholder.Visibility = hasJobs ? Visibility.Collapsed : Visibility.Visible;
        TransfersScrollViewer.Visibility = hasJobs ? Visibility.Visible : Visibility.Collapsed;
        UpdateClearFinishedVisibility();
        UpdateScrollBarSpacing();
    }

    private void UpdateClearFinishedVisibility()
    {
        bool hasFinished = BackupManager.ActiveJobs.Any(j => !j.IsActive);
        ClearFinishedButton.Visibility = hasFinished ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTransfersScrollLayoutChanged(object? sender, object e) =>
        UpdateScrollBarSpacing();

    private void UpdateScrollBarSpacing()
    {
        if (TransfersScrollViewer.Visibility != Visibility.Visible)
        {
            TransfersItemsControl.Margin = new Thickness(0);
            return;
        }

        bool needsScroll = TransfersScrollViewer.ScrollableHeight > 0.5;
        Thickness desired = needsScroll ? new Thickness(0, 0, 14, 0) : new Thickness(0);
        if (TransfersItemsControl.Margin != desired)
        {
            TransfersItemsControl.Margin = desired;
        }
    }

    private void RefreshDestinationLabel()
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        DestinationText.Text = settings.CurrentRules.DefaultDestinationRoot;
    }

    private void RefreshDevices()
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        var scanned = DeviceScannerService.ScanAllDevices(settings.CurrentRules.DefaultDestinationRoot);

        bool changed = scanned.Count != _currentDevices.Count ||
                       !scanned.Select(d => d.DisplayName).SequenceEqual(_currentDevices.Select(d => d.DisplayName));

        if (!changed)
            return;

        string? previousId = _selectedDevice?.Id;
        _currentDevices = scanned;

        var match = _currentDevices.FirstOrDefault(d => d.Id == previousId) ?? _currentDevices.FirstOrDefault();
        ApplySelectedDevice(match);
        RebuildDeviceMenuFlyout();
    }

    private void ApplySelectedDevice(DetectedDeviceItem? device)
    {
        _selectedDevice = device;
        if (device is not null)
        {
            DeviceHeadlineText.Text = $"Device detected: {device.DisplayName}";
            SelectedDeviceText.Text = device.DisplayName;
            DeviceSelectorButton.IsEnabled = true;
            BackupNowButton.IsEnabled = true;
        }
        else
        {
            DeviceHeadlineText.Text = "No device detected — Connect a SD card or Device";
            SelectedDeviceText.Text = "No device detected";
            DeviceSelectorButton.IsEnabled = false;
            BackupNowButton.IsEnabled = false;
        }
    }

    private void RebuildDeviceMenuFlyout()
    {
        DeviceMenuFlyout.Items.Clear();
        foreach (var dev in _currentDevices)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = dev.DisplayName,
                IsChecked = _selectedDevice?.Id == dev.Id,
                Tag = dev
            };
            item.Click += (s, _) =>
            {
                if (s is ToggleMenuFlyoutItem { Tag: DetectedDeviceItem chosen })
                {
                    ApplySelectedDevice(chosen);
                    RebuildDeviceMenuFlyout();
                }
            };
            DeviceMenuFlyout.Items.Add(item);
        }
    }

    private void OnDeviceMenuOpening(object? sender, object e)
    {
        double width = DeviceSelectorButton.ActualWidth;
        if (width > 40)
        {
            var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, width));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, width));
            DeviceMenuFlyout.MenuFlyoutPresenterStyle = presenterStyle;
        }
    }

    private void OnBackupNowClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDevice is not null)
        {
            BackupManager.StartBackup(_selectedDevice, DispatcherQueue);
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshDevices();

    private void OnPauseJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BackupJobItem job })
        {
            BackupManager.TogglePauseJob(job);
        }
    }

    private async void OnCancelJobClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: BackupJobItem job } || !job.IsActive)
                return;

            bool wasAlreadyPaused = job.PauseForConfirmation();

            await DialogGate.WaitAsync();
            ContentDialogResult result;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Cancel Backup?",
                    Content = $"Stop backing up \"{job.DeviceTitle}\"? Choose whether to keep the files already copied or delete them.",
                    PrimaryButtonText = "Cancel Only",
                    SecondaryButtonText = "Cancel & Delete Files",
                    CloseButtonText = "Continue Backup",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                };
                result = await dialog.ShowAsync();
            }
            finally
            {
                DialogGate.Release();
            }

            if (result == ContentDialogResult.Primary)
            {
                await BackupManager.CancelJobAsync(job, deleteCopiedFiles: false, DispatcherQueue);
            }
            else if (result == ContentDialogResult.Secondary)
            {
                await BackupManager.CancelJobAsync(job, deleteCopiedFiles: true, DispatcherQueue);
            }
            else
            {
                job.ResumeAfterConfirmation(wasAlreadyPaused);
            }
        }
        catch { }
    }

    private void OnRemoveJobClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BackupJobItem job })
        {
            BackupManager.RemoveJob(job);
        }
    }

    private void OnClearFinishedClick(object sender, RoutedEventArgs e) =>
        BackupManager.ClearFinishedJobs();

    private void OnChangeFolderClick(object sender, RoutedEventArgs e)
    {
        MainWindow.Current?.NavigateToSettings();
    }
}
