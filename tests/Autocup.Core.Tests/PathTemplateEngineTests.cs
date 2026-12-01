using Autocup.Core.Models;
using Autocup.Core.Services;
using Xunit;

namespace Autocup.Core.Tests;

public sealed class PathTemplateEngineTests
{
    private readonly PathTemplateEngine _engine = new();

    [Theory]
    [InlineData("mm-dd-yy", "12-01-26")]
    [InlineData("yy-mm-dd", "26-12-01")]
    [InlineData("dd-mm-yy", "01-12-26")]
    [InlineData("dd.MM.yyyy", "01.12.2026")]
    public void FormatDateToken_SupportsPresetsAndCustomPatterns(string pattern, string expected)
    {
        var date = new DateTimeOffset(2026, 12, 1, 14, 30, 0, TimeSpan.FromHours(7));
        var actual = _engine.FormatDateToken(date, pattern);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ResolveTargetDirectory_DisambiguatesTwoCardsWithSameLabelOnSameDay()
    {
        var date = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var path = _engine.ResolveTargetDirectory(
            @"D:\Backups",
            @"{date}\{card_name}\{media_type}",
            "yy-mm-dd",
            date,
            "SONY_SD",
            "B88219AA",
            MediaCategory.Photo,
            ".ARW",
            1,
            existingFolderOwnerLookup: _ => "11223344");

        Assert.Equal(Path.Combine(@"D:\Backups", "26-12-01", "SONY_SD_B88219", "Photo"), path);
    }

    [Fact]
    public void ResolveDuplicateFileName_IncrementsCounterUntilUnused()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "AutocupTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "DSC00123_dup1.ARW"), "existing");
            var resolved = _engine.ResolveDuplicateFileName(tempDir, "DSC00123.ARW", "{name}_dup{n}{ext}");
            Assert.Equal(Path.Combine(tempDir, "DSC00123_dup2.ARW"), resolved);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
