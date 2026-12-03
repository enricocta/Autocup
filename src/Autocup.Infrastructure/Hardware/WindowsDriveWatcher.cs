using System.Collections.Concurrent;
using System.Management;
using System.Runtime.InteropServices;
using Autocup.Core.Models;
using Autocup.Core.Services;

namespace Autocup.Infrastructure.Hardware;

public sealed partial class WindowsDriveWatcher : IDisposable
{
    private readonly ManagementEventWatcher _arrivalWatcher;
    private readonly ManagementEventWatcher _removalWatcher;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTransfers = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler<RemovableDriveInfo>? CardInserted;
    public event EventHandler<string>? CardRemoved;

    public WindowsDriveWatcher()
    {
        _arrivalWatcher = new ManagementEventWatcher(
            new WqlEventQuery("SELECT * FROM Win32_VolumeChangeEvent WHERE EventType = 2"));
        _arrivalWatcher.EventArrived += OnVolumeArrived;

        _removalWatcher = new ManagementEventWatcher(
            new WqlEventQuery("SELECT * FROM Win32_VolumeChangeEvent WHERE EventType = 3"));
        _removalWatcher.EventArrived += OnVolumeRemoved;
    }

    public void Start()
    {
        _arrivalWatcher.Start();
        _removalWatcher.Start();
    }

    public CancellationToken RegisterTransferCancellation(string driveLetter, CancellationToken externalToken)
    {
        var normalized = NormalizeRoot(driveLetter);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        _activeTransfers[normalized] = linkedCts;
        return linkedCts.Token;
    }

    public void UnregisterTransferCancellation(string driveLetter)
    {
        var normalized = NormalizeRoot(driveLetter);
        if (_activeTransfers.TryRemove(normalized, out var cts))
            cts.Dispose();
    }

    public IReadOnlyList<RemovableDriveInfo> GetConnectedRemovableDrives()
    {
        var results = new List<RemovableDriveInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (TryInspectRemovableDrive(drive.Name, out var info) && info is not null)
                results.Add(info);
        }
        return results;
    }

    private void OnVolumeArrived(object sender, EventArrivedEventArgs e)
    {
        var driveName = e.NewEvent.Properties["DriveName"]?.Value?.ToString();
        if (string.IsNullOrWhiteSpace(driveName)) return;

        Thread.Sleep(350);

        if (TryInspectRemovableDrive(driveName, out var info) && info is not null)
            CardInserted?.Invoke(this, info);
    }

    private void OnVolumeRemoved(object sender, EventArrivedEventArgs e)
    {
        var driveName = e.NewEvent.Properties["DriveName"]?.Value?.ToString();
        if (string.IsNullOrWhiteSpace(driveName)) return;

        var normalized = NormalizeRoot(driveName);
        if (_activeTransfers.TryGetValue(normalized, out var cts))
            cts.Cancel();

        CardRemoved?.Invoke(this, normalized);
    }

    public static bool TryInspectRemovableDrive(string drivePath, out RemovableDriveInfo? info)
    {
        info = null;
        try
        {
            var root = NormalizeRoot(drivePath);
            var drive = new DriveInfo(root);

            if (!drive.IsReady || drive.DriveType != DriveType.Removable)
                return false;

            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.Equals(root, systemRoot, StringComparison.OrdinalIgnoreCase))
                return false;

            var volumeSerial = GetVolumeSerialHex(root);
            var uniqueCardId = !string.IsNullOrWhiteSpace(volumeSerial)
                ? volumeSerial
                : $"{drive.VolumeLabel}_{drive.TotalSize:X}";

            info = new RemovableDriveInfo(
                DriveLetter: root,
                VolumeLabel: string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "UNTITLED" : drive.VolumeLabel,
                FileSystem: drive.DriveFormat,
                UniqueCardId: uniqueCardId,
                TotalBytes: drive.TotalSize,
                FreeBytes: drive.AvailableFreeSpace,
                IsRemovableMedia: true,
                CameraType: CameraDetector.DetectCameraType(root));

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetVolumeSerialHex(string rootPath)
    {
        var volumeName = new char[261];
        var fsName = new char[261];

        return GetVolumeInformationW(
            rootPath,
            volumeName,
            (uint)volumeName.Length,
            out var serialNumber,
            out _,
            out _,
            fsName,
            (uint)fsName.Length)
            ? serialNumber.ToString("X8")
            : string.Empty;
    }

    private static string NormalizeRoot(string drive)
    {
        var trimmed = drive.Trim().TrimEnd('\\');
        return trimmed.EndsWith(':') ? trimmed + "\\" : trimmed;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationW(
        string lpRootPathName,
        [Out] char[] lpVolumeNameBuffer,
        uint nVolumeNameSize,
        out uint lpVolumeSerialNumber,
        out uint lpMaximumComponentLength,
        out uint lpFileSystemFlags,
        [Out] char[] lpFileSystemNameBuffer,
        uint nFileSystemNameSize);

    public void Dispose()
    {
        _arrivalWatcher.Stop();
        _removalWatcher.Stop();
        _arrivalWatcher.Dispose();
        _removalWatcher.Dispose();
    }
}

