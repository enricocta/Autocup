using System.Text.RegularExpressions;
using Autocup.Core.Models;

namespace Autocup.Core.Services;

public sealed partial class PathTemplateEngine
{
    private static readonly char[] InvalidFileChars = Path.GetInvalidFileNameChars();

    public string NormalizeDatePattern(string userPattern)
    {
        if (string.IsNullOrWhiteSpace(userPattern))
            return "MM-dd-yy";

        return MonthTokenRegex().Replace(userPattern.Trim(), match => match.Value.ToUpperInvariant());
    }

    public string FormatDateToken(DateTimeOffset timestamp, string userDateFormat)
    {
        var netFormat = NormalizeDatePattern(userDateFormat);
        return timestamp.LocalDateTime.ToString(netFormat);
    }

    public string ResolveTargetDirectory(
        string destinationRoot,
        string folderTemplate,
        string userDateFormat,
        DateTimeOffset sessionTime,
        string cardName,
        string uniqueCardId,
        MediaCategory category,
        string fileExtension,
        int sessionIndex,
        Func<string, string?>? existingFolderOwnerLookup = null,
        string? cameraType = null)
    {
        var sanitizedCardName = SanitizeSegment(string.IsNullOrWhiteSpace(cardName) ? "Untitled_Card" : cardName);
        var sanitizedCamera = SanitizeSegment(string.IsNullOrWhiteSpace(cameraType) ? "UnknownCamera" : cameraType);
        var shortId = uniqueCardId.Length > 6 ? uniqueCardId[..6].ToUpperInvariant() : uniqueCardId.ToUpperInvariant();
        var formattedDate = FormatDateToken(sessionTime, userDateFormat);
        var cleanExt = fileExtension.TrimStart('.').ToUpperInvariant();

        var resolved = folderTemplate
            .Replace("{date}", formattedDate, StringComparison.OrdinalIgnoreCase)
            .Replace("{yyyy}", sessionTime.LocalDateTime.ToString("yyyy"), StringComparison.OrdinalIgnoreCase)
            .Replace("{yy}", sessionTime.LocalDateTime.ToString("yy"), StringComparison.OrdinalIgnoreCase)
            .Replace("{MM}", sessionTime.LocalDateTime.ToString("MM"), StringComparison.OrdinalIgnoreCase)
            .Replace("{dd}", sessionTime.LocalDateTime.ToString("dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{camera}", sanitizedCamera, StringComparison.OrdinalIgnoreCase)
            .Replace("{camera_type}", sanitizedCamera, StringComparison.OrdinalIgnoreCase)
            .Replace("{card_id}", shortId, StringComparison.OrdinalIgnoreCase)
            .Replace("{media_type}", category.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{file_ext}", cleanExt, StringComparison.OrdinalIgnoreCase)
            .Replace("{session_index}", sessionIndex.ToString("D2"), StringComparison.OrdinalIgnoreCase);

        if (resolved.Contains("{card_name}", StringComparison.OrdinalIgnoreCase))
        {
            var candidate = resolved.Replace("{card_name}", sanitizedCardName, StringComparison.OrdinalIgnoreCase);

            if (!folderTemplate.Contains("{card_id}", StringComparison.OrdinalIgnoreCase) &&
                existingFolderOwnerLookup is not null)
            {
                var cardSegmentPath = GetCardLevelPath(destinationRoot, candidate, sanitizedCardName);
                var existingOwnerId = existingFolderOwnerLookup(cardSegmentPath);

                if (!string.IsNullOrEmpty(existingOwnerId) &&
                    !string.Equals(existingOwnerId, uniqueCardId, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = resolved.Replace(
                        "{card_name}",
                        $"{sanitizedCardName}_{shortId}",
                        StringComparison.OrdinalIgnoreCase);
                }
            }

            resolved = candidate;
        }

        var segments = resolved
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Select(SanitizeSegment);

        return Path.Combine([destinationRoot, .. segments]);
    }

    public string ResolveDuplicateFileName(string targetDirectory, string originalFileName, string pattern)
    {
        var baseName = Path.GetFileNameWithoutExtension(originalFileName);
        var ext = Path.GetExtension(originalFileName);
        var effectivePattern = string.IsNullOrWhiteSpace(pattern) ? "{name}_dup{n}{ext}" : pattern;

        for (var index = 1; index < 100_000; index++)
        {
            var candidateName = effectivePattern
                .Replace("{name}", baseName, StringComparison.OrdinalIgnoreCase)
                .Replace("{n}", index.ToString(), StringComparison.OrdinalIgnoreCase)
                .Replace("{ext}", ext, StringComparison.OrdinalIgnoreCase);

            candidateName = SanitizeSegment(candidateName);
            var fullCandidatePath = Path.Combine(targetDirectory, candidateName);

            if (!File.Exists(fullCandidatePath))
                return fullCandidatePath;
        }

        throw new IOException($"Unable to allocate unique duplicate filename for {originalFileName}.");
    }

    private static string GetCardLevelPath(string root, string relativeTemplatePath, string cardSegment)
    {
        var parts = relativeTemplatePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var idx = Array.FindIndex(parts, p => p.Equals(cardSegment, StringComparison.OrdinalIgnoreCase));
        return idx >= 0
            ? Path.Combine([root, .. parts.Take(idx + 1)])
            : Path.Combine(root, relativeTemplatePath);
    }

    public static string SanitizeSegment(string value)
    {
        var cleaned = new string(value.Select(ch => InvalidFileChars.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Default" : cleaned;
    }

    [GeneratedRegex(@"(?<![a-zA-Z])m{1,2}(?![a-zA-Z])")]
    private static partial Regex MonthTokenRegex();
}

