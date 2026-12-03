using System.Buffers.Binary;
using System.Text;

namespace Autocup.Core.Services;

public static class CameraDetector
{
    private static readonly HashSet<string> ExifExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".arw", ".nef", ".cr2", ".dng", ".rw2", ".orf", ".tif", ".tiff", ".raf"
    };

    public static string DetectCameraType(string rootPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                return "UnknownCamera";

            var exifCamera = TryDetectFromSamplePhotos(rootPath);
            if (!string.IsNullOrWhiteSpace(exifCamera))
                return PathTemplateEngine.SanitizeSegment(exifCamera);

            var signatureCamera = TryDetectFromCardSignatures(rootPath);
            if (!string.IsNullOrWhiteSpace(signatureCamera))
                return PathTemplateEngine.SanitizeSegment(signatureCamera);
        }
        catch { }

        return "UnknownCamera";
    }

    private static string? TryDetectFromSamplePhotos(string rootPath)
    {
        var searchRoot = Directory.Exists(Path.Combine(rootPath, "DCIM"))
            ? Path.Combine(rootPath, "DCIM")
            : rootPath;

        var checkedFiles = 0;
        var stack = new Stack<string>();
        stack.Push(searchRoot);

        while (stack.Count > 0 && checkedFiles < 6)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (!name.StartsWith('.') && !name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
                        stack.Push(sub);
                }

                foreach (var file in Directory.GetFiles(dir))
                {
                    var ext = Path.GetExtension(file);
                    if (!ExifExtensions.Contains(ext))
                        continue;

                    checkedFiles++;
                    var detected = ext.Equals(".raf", StringComparison.OrdinalIgnoreCase)
                        ? TryReadFujifilmRafModel(file)
                        : TryReadExifMakeModel(file);

                    if (!string.IsNullOrWhiteSpace(detected))
                        return detected;

                    if (checkedFiles >= 6)
                        break;
                }
            }
            catch { }
        }

        return null;
    }

    private static string? TryReadFujifilmRafModel(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[64];
        if (fs.Read(header) < 60)
            return null;

        var magic = Encoding.ASCII.GetString(header[..16]);
        if (!magic.StartsWith("FUJIFILMCCD-RAW", StringComparison.Ordinal))
            return null;

        var model = Encoding.ASCII.GetString(header.Slice(28, 32)).TrimEnd('\0', ' ');
        return NormalizeMakeAndModel("Fujifilm", model);
    }

    private static string? TryReadExifMakeModel(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[65536];
        var bytesRead = fs.Read(buffer, 0, buffer.Length);
        if (bytesRead < 16)
            return null;

        ReadOnlySpan<byte> span = buffer.AsSpan(0, bytesRead);
        int tiffOffset = -1;

        if (span[0] == 0xFF && span[1] == 0xD8)
        {
            int pos = 2;
            while (pos + 4 < span.Length)
            {
                if (span[pos] != 0xFF) break;
                byte marker = span[pos + 1];
                if (marker == 0xDA || marker == 0xD9) break;

                int segmentLength = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(pos + 2, 2));
                if (segmentLength < 2 || pos + 2 + segmentLength > span.Length) break;

                if (marker == 0xE1 && segmentLength >= 14)
                {
                    var exifHeader = Encoding.ASCII.GetString(span.Slice(pos + 4, 6));
                    if (exifHeader == "Exif\0\0")
                    {
                        tiffOffset = pos + 10;
                        break;
                    }
                }

                pos += 2 + segmentLength;
            }
        }
        else if ((span[0] == (byte)'I' && span[1] == (byte)'I') ||
                 (span[0] == (byte)'M' && span[1] == (byte)'M'))
        {
            tiffOffset = 0;
        }

        if (tiffOffset < 0 || tiffOffset + 8 > span.Length)
            return null;

        var tiff = span[tiffOffset..];
        bool littleEndian = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        if (!littleEndian && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M'))
            return null;

        uint ifd0Offset = ReadUInt32(tiff.Slice(4, 4), littleEndian);
        if (ifd0Offset > int.MaxValue || (int)ifd0Offset + 2 > tiff.Length)
            return null;

        int ifdPos = (int)ifd0Offset;
        ushort entryCount = ReadUInt16(tiff.Slice(ifdPos, 2), littleEndian);
        if (entryCount > 128) entryCount = 128;

        string? make = null;
        string? model = null;

        for (int i = 0; i < entryCount; i++)
        {
            int entryOffset = ifdPos + 2 + (i * 12);
            if (entryOffset + 12 > tiff.Length) break;

            ushort tag = ReadUInt16(tiff.Slice(entryOffset, 2), littleEndian);
            ushort type = ReadUInt16(tiff.Slice(entryOffset + 2, 2), littleEndian);
            uint count = ReadUInt32(tiff.Slice(entryOffset + 4, 4), littleEndian);

            if ((tag == 0x010F || tag == 0x0110) && type == 2 && count > 0 && count <= 128)
            {
                ReadOnlySpan<byte> strBytes;
                if (count <= 4)
                {
                    strBytes = tiff.Slice(entryOffset + 8, (int)count);
                }
                else
                {
                    uint valueOffset = ReadUInt32(tiff.Slice(entryOffset + 8, 4), littleEndian);
                    if (valueOffset > int.MaxValue || (int)valueOffset + (int)count > tiff.Length)
                        continue;
                    strBytes = tiff.Slice((int)valueOffset, (int)count);
                }

                var value = Encoding.ASCII.GetString(strBytes).TrimEnd('\0', ' ');
                if (tag == 0x010F) make = value;
                else if (tag == 0x0110) model = value;
            }
        }

        return NormalizeMakeAndModel(make, model);
    }

    private static string? NormalizeMakeAndModel(string? make, string? model)
    {
        var cleanMake = CleanBrandName(make);
        var cleanModel = model?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(cleanMake) && string.IsNullOrWhiteSpace(cleanModel))
            return null;

        if (string.IsNullOrWhiteSpace(cleanMake))
            return cleanModel;

        if (string.IsNullOrWhiteSpace(cleanModel))
            return cleanMake;

        if (cleanModel.StartsWith(cleanMake, StringComparison.OrdinalIgnoreCase))
            return cleanModel;

        return $"{cleanMake} {cleanModel}";
    }

    private static string CleanBrandName(string? rawMake)
    {
        if (string.IsNullOrWhiteSpace(rawMake)) return string.Empty;

        var upper = rawMake.Trim().ToUpperInvariant();
        if (upper.Contains("SONY")) return "Sony";
        if (upper.Contains("CANON")) return "Canon";
        if (upper.Contains("NIKON")) return "Nikon";
        if (upper.Contains("FUJIFILM") || upper.Contains("FUJI")) return "Fujifilm";
        if (upper.Contains("PANASONIC") || upper.Contains("LUMIX")) return "Panasonic";
        if (upper.Contains("OM DIGITAL") || upper.Contains("OLYMPUS")) return "OM_System";
        if (upper.Contains("RICOH") || upper.Contains("PENTAX")) return "Ricoh_Pentax";
        if (upper.Contains("LEICA")) return "Leica";
        if (upper.Contains("SIGMA")) return "Sigma";
        if (upper.Contains("GOPRO")) return "GoPro";
        if (upper.Contains("DJI")) return "DJI";
        if (upper.Contains("INSTA360")) return "Insta360";
        if (upper.Contains("APPLE")) return "Apple";
        if (upper.Contains("BLACKMAGIC")) return "Blackmagic";

        return rawMake.Trim();
    }

    private static string? TryDetectFromCardSignatures(string rootPath)
    {
        if (Directory.Exists(Path.Combine(rootPath, "PRIVATE", "M4ROOT")) ||
            Directory.Exists(Path.Combine(rootPath, "PRIVATE", "SONY")))
            return "Sony";

        var dcim = Path.Combine(rootPath, "DCIM");
        if (Directory.Exists(dcim))
        {
            foreach (var dir in Directory.GetDirectories(dcim))
            {
                var name = Path.GetFileName(dir).ToUpperInvariant();
                if (name.EndsWith("MSDCF")) return "Sony";
                if (name.EndsWith("CANON")) return "Canon";
                if (name.EndsWith("NIKON")) return "Nikon";
                if (name.EndsWith("_FUJI")) return "Fujifilm";
                if (name.EndsWith("_PANA")) return "Panasonic";
                if (name.EndsWith("OLYMP") || name.EndsWith("OMSYS")) return "OM_System";
                if (name.EndsWith("RICOH") || name.EndsWith("PENTX")) return "Ricoh_Pentax";
                if (name.EndsWith("LEICA")) return "Leica";
                if (name.EndsWith("SIGMA")) return "Sigma";
                if (name.EndsWith("GOPRO")) return "GoPro";
                if (name.StartsWith("DJI_") || name.EndsWith("MEDIA"))
                {
                    if (Directory.GetFiles(dir, "DJI_*.*").Length > 0)
                        return "DJI";
                }
                if (name.EndsWith("APPLE")) return "Apple";
            }
        }

        if (Directory.Exists(Path.Combine(rootPath, "PRIVATE", "AVCHD")))
            return "Panasonic";

        if (Directory.GetFiles(rootPath, "*.insv", SearchOption.AllDirectories).Length > 0 ||
            Directory.GetFiles(rootPath, "*.insp", SearchOption.AllDirectories).Length > 0)
            return "Insta360";

        if (Directory.GetFiles(rootPath, "*.braw", SearchOption.AllDirectories).Length > 0)
            return "Blackmagic";

        if (Directory.GetFiles(rootPath, "*.r3d", SearchOption.AllDirectories).Length > 0)
            return "RED";

        if (Directory.GetFiles(rootPath, "*.crm", SearchOption.AllDirectories).Length > 0)
            return "Canon";

        return null;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
