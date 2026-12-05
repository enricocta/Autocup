using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Autocup.App.Services;

public sealed class DetectedDeviceItem
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string GearLabel { get; init; }
    public required string VolumeLabel { get; init; }
    public string? RootPath { get; init; }
    public bool IsMtp { get; init; }
    public string? MtpDeviceName { get; init; }
    public bool IsRemovableDrive { get; init; }
}

public static class DeviceScannerService
{
    private static readonly string[] MediaMarkers =
    [
        "DCIM", "PRIVATE", "MISC", "MP_ROOT", "AVCHD",
        "DJI_Audio_001", "RECORD", "REC", "AUDIO"
    ];

    private static readonly HashSet<string> ExifSampleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".arw", ".cr2", ".nef", ".nrw", ".dng", ".orf", ".rw2", ".pef", ".srw"
    };

    public static List<DetectedDeviceItem> ScanAllDevices(string? excludedDestinationRoot = null)
    {
        var results = new List<DetectedDeviceItem>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? excludedDriveRoot = null;
        if (!string.IsNullOrWhiteSpace(excludedDestinationRoot))
        {
            try { excludedDriveRoot = Path.GetPathRoot(excludedDestinationRoot); } catch { }
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                    continue;

                var root = drive.RootDirectory.FullName;
                if (string.Equals(root, @"C:\", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrEmpty(excludedDriveRoot) &&
                    string.Equals(root, excludedDriveRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isRemovable = drive.DriveType == DriveType.Removable;
                bool hasCreatorFolders = HasMediaMarkerFolder(root);

                if (!isRemovable && !(drive.DriveType == DriveType.Fixed && hasCreatorFolders))
                    continue;

                string volLabel = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Storage" : drive.VolumeLabel.Trim();
                string driveLetter = root.TrimEnd('\\');
                string gearLabel = IdentifyGearFromDrive(root, volLabel);

                string display = string.IsNullOrWhiteSpace(gearLabel)
                    ? $"{volLabel} ({driveLetter})"
                    : $"{volLabel} ({driveLetter}) • {gearLabel}";

                if (seenIds.Add(root))
                {
                    results.Add(new DetectedDeviceItem
                    {
                        Id = root,
                        DisplayName = display,
                        GearLabel = string.IsNullOrWhiteSpace(gearLabel) ? volLabel : gearLabel,
                        VolumeLabel = volLabel,
                        RootPath = root,
                        IsMtp = false,
                        IsRemovableDrive = isRemovable
                    });
                }
            }
            catch { }
        }

        try
        {
            foreach (var mtpName in ScanMtpPortableDevices())
            {
                string id = $"MTP::{mtpName}";
                if (seenIds.Add(id))
                {
                    results.Add(new DetectedDeviceItem
                    {
                        Id = id,
                        DisplayName = $"{mtpName} (USB / MTP)",
                        GearLabel = mtpName,
                        VolumeLabel = mtpName,
                        IsMtp = true,
                        MtpDeviceName = mtpName,
                        IsRemovableDrive = false
                    });
                }
            }
        }
        catch { }

        return results;
    }

    private static bool HasMediaMarkerFolder(string root)
    {
        foreach (var marker in MediaMarkers)
        {
            if (Directory.Exists(Path.Combine(root, marker)))
                return true;
        }
        return false;
    }

    private static string IdentifyGearFromDrive(string root, string volumeLabel)
    {
        // 1. GoPro metadata
        string goProVersion = Path.Combine(root, "MISC", "version.txt");
        if (File.Exists(goProVersion))
        {
            try
            {
                string text = File.ReadAllText(goProVersion);
                var match = Regex.Match(text, @"""camera type""\s*:\s*""([^""]+)""");
                if (match.Success)
                    return $"GoPro {match.Groups[1].Value}";
            }
            catch { }
            return "GoPro";
        }
        if (HasDcimSubfolderPattern(root, "*GOPRO"))
            return "GoPro";

        // 2. Mics & Audio Recorders with internal storage
        if (Directory.Exists(Path.Combine(root, "DJI_Audio_001")) ||
            volumeLabel.Contains("DJI_MIC", StringComparison.OrdinalIgnoreCase) ||
            volumeLabel.Contains("DJI MIC", StringComparison.OrdinalIgnoreCase))
            return "DJI Mic";

        if (volumeLabel.Contains("RODE", StringComparison.OrdinalIgnoreCase) ||
            volumeLabel.Contains("WIRELESS", StringComparison.OrdinalIgnoreCase))
            return "Rode Wireless Mic";

        if (volumeLabel.Contains("ZOOM", StringComparison.OrdinalIgnoreCase) ||
            volumeLabel.Contains("TASCAM", StringComparison.OrdinalIgnoreCase) ||
            Directory.Exists(Path.Combine(root, "RECORD")) ||
            Directory.Exists(Path.Combine(root, "REC")))
            return "Audio Recorder / Mic";

        // 3. Exact Camera Make & Model from Sony Clip XML or EXIF photo header (e.g., "Sony ILCE-7M3")
        string? detectedModel = TryReadSonyClipXmlModel(root) ?? TryReadExifCameraModel(root);
        if (!string.IsNullOrWhiteSpace(detectedModel))
            return detectedModel;

        // 4. DJI Osmo Action, Osmo Pocket, and Drones
        if (HasDcimSubfolderPattern(root, "*MEDIA") ||
            HasDcimSubfolderPattern(root, "DJI_*") ||
            Directory.Exists(Path.Combine(root, "MISC", "GIS")))
        {
            if (volumeLabel.Contains("POCKET", StringComparison.OrdinalIgnoreCase))
                return "DJI Osmo Pocket";
            if (volumeLabel.Contains("ACTION", StringComparison.OrdinalIgnoreCase) ||
                volumeLabel.Contains("OSMO", StringComparison.OrdinalIgnoreCase))
                return "DJI Osmo Action";
            if (volumeLabel.Contains("MINI", StringComparison.OrdinalIgnoreCase) ||
                volumeLabel.Contains("MAVIC", StringComparison.OrdinalIgnoreCase) ||
                volumeLabel.Contains("AIR", StringComparison.OrdinalIgnoreCase) ||
                volumeLabel.Contains("AVATA", StringComparison.OrdinalIgnoreCase) ||
                volumeLabel.Contains("DJI", StringComparison.OrdinalIgnoreCase))
                return "DJI Drone / Camera";
            return "DJI Camera / Drone";
        }

        // 5. Insta360
        if (Directory.Exists(Path.Combine(root, "DCIM", "Camera01")))
            return "Insta360";

        // 6. Camera Brand Folder Fallbacks (handles 100MSDCF, 101MSDCF, M4ROOT, etc.)
        if (Directory.Exists(Path.Combine(root, "PRIVATE", "SONY")) ||
            Directory.Exists(Path.Combine(root, "PRIVATE", "M4ROOT")) ||
            Directory.Exists(Path.Combine(root, "AVF_INFO")) ||
            HasDcimSubfolderPattern(root, "*MSDCF"))
            return "Sony Camera";

        if (HasDcimSubfolderPattern(root, "*CANON") ||
            HasDcimSubfolderPattern(root, "*EOS*"))
            return "Canon Camera";

        if (HasDcimSubfolderPattern(root, "*NIKON") ||
            HasDcimSubfolderPattern(root, "*NCZ*"))
            return "Nikon Camera";

        if (HasDcimSubfolderPattern(root, "*_FUJI"))
            return "Fujifilm Camera";

        if (Directory.Exists(Path.Combine(root, "PRIVATE", "PANA_GRP")))
            return "Panasonic Lumix";

        return string.Empty;
    }

    private static bool HasDcimSubfolderPattern(string root, string pattern)
    {
        try
        {
            string dcim = Path.Combine(root, "DCIM");
            return Directory.Exists(dcim) && Directory.EnumerateDirectories(dcim, pattern).Any();
        }
        catch
        {
            return false;
        }
    }

    private static string? TryReadSonyClipXmlModel(string root)
    {
        try
        {
            string clipDir = Path.Combine(root, "PRIVATE", "M4ROOT", "CLIP");
            if (!Directory.Exists(clipDir))
                return null;

            string? xmlFile = Directory.EnumerateFiles(clipDir, "*.XML").FirstOrDefault();
            if (xmlFile is null)
                return null;

            string content = File.ReadAllText(xmlFile);
            var mfgMatch = Regex.Match(content, @"manufacturer=""([^""]+)""");
            var modelMatch = Regex.Match(content, @"modelName=""([^""]+)""");
            if (modelMatch.Success)
            {
                string make = mfgMatch.Success ? FormatMakeName(mfgMatch.Groups[1].Value) : "Sony";
                string model = modelMatch.Groups[1].Value.Trim();
                return CombineMakeAndModel(make, model);
            }
        }
        catch { }
        return null;
    }

    private static string? TryReadExifCameraModel(string root)
    {
        try
        {
            string dcim = Path.Combine(root, "DCIM");
            if (!Directory.Exists(dcim))
                return null;

            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
            };

            foreach (string file in Directory.EnumerateFiles(dcim, "*.*", opts))
            {
                string ext = Path.GetExtension(file);
                if (!ExifSampleExtensions.Contains(ext))
                    continue;

                string? parsed = ParseMakeModelFromHeader(file);
                if (!string.IsNullOrWhiteSpace(parsed))
                    return parsed;

                break;
            }
        }
        catch { }
        return null;
    }

    private static string? ParseMakeModelFromHeader(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int maxBytes = (int)Math.Min(fs.Length, 65536);
            if (maxBytes < 16)
                return null;

            byte[] buf = new byte[maxBytes];
            int read = fs.Read(buf, 0, maxBytes);
            ReadOnlySpan<byte> span = buf.AsSpan(0, read);

            int tiffOffset = -1;

            // JPEG SOI (FF D8) -> scan for APP1 Exif\0\0
            if (span[0] == 0xFF && span[1] == 0xD8)
            {
                int pos = 2;
                while (pos + 4 < span.Length)
                {
                    if (span[pos] != 0xFF)
                        break;

                    byte marker = span[pos + 1];
                    if (marker == 0xDA || marker == 0xD9)
                        break;

                    int segLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(pos + 2, 2));
                    if (segLen < 2 || pos + 2 + segLen > span.Length)
                        break;

                    if (marker == 0xE1 && segLen >= 10 &&
                        span[pos + 4] == (byte)'E' &&
                        span[pos + 5] == (byte)'x' &&
                        span[pos + 6] == (byte)'i' &&
                        span[pos + 7] == (byte)'f' &&
                        span[pos + 8] == 0 &&
                        span[pos + 9] == 0)
                    {
                        tiffOffset = pos + 10;
                        break;
                    }

                    pos += 2 + segLen;
                }
            }
            // TIFF / RAW (ARW, CR2, NEF, DNG, ORF, RW2)
            else if ((span[0] == 0x49 && span[1] == 0x49) || (span[0] == 0x4D && span[1] == 0x4D))
            {
                tiffOffset = 0;
            }

            if (tiffOffset < 0 || tiffOffset + 8 > span.Length)
                return null;

            ReadOnlySpan<byte> tiff = span.Slice(tiffOffset);
            bool littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
            if (!littleEndian && !(tiff[0] == 0x4D && tiff[1] == 0x4D))
                return null;

            uint ifd0Offset = ReadUInt32(tiff.Slice(4, 4), littleEndian);
            if (ifd0Offset > int.MaxValue || (int)ifd0Offset + 2 > tiff.Length)
                return null;

            int ifdPos = (int)ifd0Offset;
            ushort entryCount = ReadUInt16(tiff.Slice(ifdPos, 2), littleEndian);
            ifdPos += 2;

            string? make = null;
            string? model = null;

            for (int i = 0; i < entryCount && ifdPos + 12 <= tiff.Length; i++, ifdPos += 12)
            {
                ushort tag = ReadUInt16(tiff.Slice(ifdPos, 2), littleEndian);
                ushort type = ReadUInt16(tiff.Slice(ifdPos + 2, 2), littleEndian);
                uint count = ReadUInt32(tiff.Slice(ifdPos + 4, 4), littleEndian);

                if ((tag == 0x010F || tag == 0x0110) && type == 2 && count > 1 && count < 128)
                {
                    string? text = ReadAsciiTagValue(tiff, ifdPos + 8, (int)count, littleEndian);
                    if (tag == 0x010F) make = text;
                    if (tag == 0x0110) model = text;
                }
            }

            if (!string.IsNullOrWhiteSpace(model))
            {
                string cleanMake = FormatMakeName(make ?? string.Empty);
                return CombineMakeAndModel(cleanMake, model.Trim());
            }
        }
        catch { }
        return null;
    }

    private static string? ReadAsciiTagValue(ReadOnlySpan<byte> tiff, int valueFieldOffset, int count, bool littleEndian)
    {
        ReadOnlySpan<byte> raw;
        if (count <= 4)
        {
            raw = tiff.Slice(valueFieldOffset, count);
        }
        else
        {
            uint offset = ReadUInt32(tiff.Slice(valueFieldOffset, 4), littleEndian);
            if (offset > int.MaxValue || (int)offset + count > tiff.Length)
                return null;
            raw = tiff.Slice((int)offset, count);
        }

        int nullIdx = raw.IndexOf((byte)0);
        if (nullIdx >= 0)
            raw = raw.Slice(0, nullIdx);

        return Encoding.ASCII.GetString(raw).Trim();
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> s, bool le) =>
        le ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);

    private static uint ReadUInt32(ReadOnlySpan<byte> s, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);

    private static string FormatMakeName(string make)
    {
        if (string.IsNullOrWhiteSpace(make))
            return string.Empty;

        string upper = make.Trim().ToUpperInvariant();
        if (upper.StartsWith("SONY")) return "Sony";
        if (upper.StartsWith("CANON")) return "Canon";
        if (upper.StartsWith("NIKON")) return "Nikon";
        if (upper.StartsWith("FUJIFILM")) return "Fujifilm";
        if (upper.StartsWith("PANASONIC")) return "Panasonic";
        if (upper.StartsWith("OLYMPUS") || upper.StartsWith("OM SYSTEM")) return "OM System";
        if (upper.StartsWith("LEICA")) return "Leica";
        if (upper.StartsWith("DJI")) return "DJI";
        if (upper.StartsWith("GOPRO")) return "GoPro";
        if (upper.StartsWith("INSTA360")) return "Insta360";
        if (upper.StartsWith("BLACKMAGIC")) return "Blackmagic";
        return make.Trim();
    }

    private static string CombineMakeAndModel(string make, string model)
    {
        if (string.IsNullOrWhiteSpace(make))
            return model;

        if (model.StartsWith(make, StringComparison.OrdinalIgnoreCase))
            return model;

        return $"{make} {model}";
    }

    private static List<string> ScanMtpPortableDevices()
    {
        var devices = new List<string>();
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
            return devices;

        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null)
            return devices;

        try
        {
            dynamic computer = shell.NameSpace(17);
            if (computer is null)
                return devices;

            foreach (dynamic item in computer.Items())
            {
                string path = item.Path as string ?? string.Empty;
                string name = item.Name as string ?? string.Empty;

                if (path.StartsWith("::", StringComparison.Ordinal) ||
                    path.Contains("usb#", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        devices.Add(name);
                }
            }
        }
        finally
        {
            try { Marshal.FinalReleaseComObject(shell); } catch { }
        }

        return devices;
    }
}
