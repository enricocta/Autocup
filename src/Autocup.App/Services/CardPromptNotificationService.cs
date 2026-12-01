using Autocup.Core.Models;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Autocup.App.Services;

public sealed class CardPromptNotificationService
{
    private bool _toastRegistered;

    public event EventHandler<string>? BackupApprovedForDrive;
    public event EventHandler<(RemovableDriveInfo Drive, string TargetPreview)>? InAppPromptRequested;

    public void Register()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            AppNotificationManager.Default.Register();
            _toastRegistered = true;
        }
        catch
        {
            _toastRegistered = false;
        }
    }

    public void ShowCardInsertedPrompt(RemovableDriveInfo drive, string targetPreviewPath)
    {
        if (!_toastRegistered)
        {
            InAppPromptRequested?.Invoke(this, (drive, targetPreviewPath));
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddText($"Memory Card Detected: {drive.VolumeLabel} ({drive.DriveLetter.TrimEnd('\\')})")
                .AddText($"{drive.UsedGigabytes:F2} GB used • Target: {targetPreviewPath}")
                .AddButton(new AppNotificationButton("Backup Now")
                    .AddArgument("action", "backup")
                    .AddArgument("drive", drive.DriveLetter))
                .AddButton(new AppNotificationButton("Skip")
                    .AddArgument("action", "skip")
                    .AddArgument("drive", drive.DriveLetter))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch
        {
            InAppPromptRequested?.Invoke(this, (drive, targetPreviewPath));
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (args.Arguments.TryGetValue("action", out var action) &&
            action == "backup" &&
            args.Arguments.TryGetValue("drive", out var drive))
        {
            BackupApprovedForDrive?.Invoke(this, drive);
        }
    }
}
