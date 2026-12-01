using System.Management;
using System.Runtime.InteropServices;
using Autocup.Core.Abstractions;
using Autocup.Core.Services;
using Microsoft.Win32.SafeHandles;

namespace Autocup.Infrastructure.Storage;

public sealed partial class SafeVolumeService : ISafeVolumeService
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;

    public async Task<(bool Success, string Message)> EjectRemovableVolumeAsync(string driveLetter, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            if (!ValidateRemovableDriveGuard(driveLetter, out var validationError))
                return (false, validationError);

            var cleanDrive = driveLetter.TrimEnd('\\');
            var devicePath = $@"\\.\{cleanDrive}";

            using var handle = CreateFileW(
                devicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                nint.Zero,
                OPEN_EXISTING,
                0,
                nint.Zero);

            if (handle.IsInvalid)
                return (false, $"Unable to open volume handle for {cleanDrive} (Win32 Error {Marshal.GetLastWin32Error()}).");

            var locked = false;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (DeviceIoControl(handle, FSCTL_LOCK_VOLUME, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
                {
                    locked = true;
                    break;
                }
                Thread.Sleep(300);
            }

            if (!locked)
                return (false, $"Volume {cleanDrive} is currently in use by another application or Explorer window.");

            if (!DeviceIoControl(handle, FSCTL_DISMOUNT_VOLUME, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
                return (false, $"Failed to dismount volume {cleanDrive}.");

            var preventRemoval = new byte[] { 0 };
            var pinned = GCHandle.Alloc(preventRemoval, GCHandleType.Pinned);
            try
            {
                DeviceIoControl(handle, IOCTL_STORAGE_MEDIA_REMOVAL, pinned.AddrOfPinnedObject(), 1, nint.Zero, 0, out _, nint.Zero);
            }
            finally
            {
                pinned.Free();
            }

            if (!DeviceIoControl(handle, IOCTL_STORAGE_EJECT_MEDIA, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
                return (false, $"Volume {cleanDrive} dismounted, but hardware eject signal was unsupported by reader.");

            return (true, $"Safely ejected {cleanDrive}.");
        }, ct);
    }

    public async Task<(bool Success, string Message)> FormatRemovableVolumeAsync(
        string driveLetter,
        string newVolumeLabel,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            if (!ValidateRemovableDriveGuard(driveLetter, out var validationError))
                return (false, validationError);

            var cleanDrive = driveLetter.TrimEnd('\\');
            var driveInfo = new DriveInfo(cleanDrive + "\\");
            var targetFileSystem = driveInfo.DriveFormat is "exFAT" or "FAT32"
                ? driveInfo.DriveFormat
                : (driveInfo.TotalSize > 32L * 1024 * 1024 * 1024 ? "exFAT" : "FAT32");

            var sanitizedLabel = PathTemplateEngine.SanitizeSegment(newVolumeLabel);
            if (sanitizedLabel.Length > 11)
                sanitizedLabel = sanitizedLabel[..11];

            using var searcher = new ManagementObjectSearcher(
                $"SELECT * FROM Win32_Volume WHERE DriveLetter = '{cleanDrive}'");

            foreach (ManagementObject volume in searcher.Get())
            {
                var wmiDriveType = Convert.ToUInt32(volume["DriveType"]);
                if (wmiDriveType != 2)
                    return (false, $"Blocked format: WMI reports {cleanDrive} is not a removable disk.");

                var inParams = volume.GetMethodParameters("Format");
                inParams["FileSystem"] = targetFileSystem;
                inParams["QuickFormat"] = true;
                inParams["ClusterSize"] = 0;
                inParams["Label"] = sanitizedLabel;
                inParams["EnableCompression"] = false;

                var outParams = volume.InvokeMethod("Format", inParams, null);
                var returnCode = Convert.ToUInt32(outParams["ReturnValue"]);

                return returnCode == 0
                    ? (true, $"Formatted {cleanDrive} as {targetFileSystem} ({sanitizedLabel}).")
                    : (false, $"Win32_Volume.Format returned error code {returnCode}.");
            }

            return (false, $"Volume {cleanDrive} not found in WMI.");
        }, ct);
    }

    private static bool ValidateRemovableDriveGuard(string driveLetter, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(driveLetter))
        {
            error = "Drive letter was empty.";
            return false;
        }

        var root = driveLetter.Trim().TrimEnd('\\') + "\\";
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);

        if (string.Equals(root, systemRoot, StringComparison.OrdinalIgnoreCase))
        {
            error = "CRITICAL GUARD: Operation blocked on Windows system drive.";
            return false;
        }

        var drive = new DriveInfo(root);
        if (!drive.IsReady)
        {
            error = $"Drive {root} is not ready.";
            return false;
        }

        if (drive.DriveType != DriveType.Removable)
        {
            error = $"CRITICAL GUARD: Drive {root} is '{drive.DriveType}', not Removable.";
            return false;
        }

        return true;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        uint nInBufferSize,
        nint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);
}
