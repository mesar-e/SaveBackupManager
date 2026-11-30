using SaveBackupManager.Core.Services;

namespace SaveBackupManager.Tests.Services;

public sealed class PathSanitizerTests
{
    [Theory]
    [InlineData("Cyberpunk: 2077", "Cyberpunk_ 2077")]
    [InlineData("Game*Name?With/Slashes\\And|Pipe", "Game_Name_With_Slashes_And_Pipe")]
    [InlineData("Multiple:::Invalid***Chars", "Multiple_Invalid_Chars")]
    [InlineData("Repeated   Spaces   Here", "Repeated Spaces Here")]
    public void SanitizeSegment_ReplacesInvalidCharactersAndCollapsesRuns(string input, string expected)
    {
        var result = PathSanitizer.SanitizeSegment(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("TrailingDots...", "TrailingDots")]
    [InlineData("TrailingSpaces   ", "TrailingSpaces")]
    [InlineData("Mixed. . . ", "Mixed")]
    public void SanitizeSegment_TrimsTrailingDotsAndSpaces(string input, string expected)
    {
        var result = PathSanitizer.SanitizeSegment(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1", "_COM1")]
    [InlineData("lpt9", "_lpt9")]
    [InlineData("AUX.txt", "_AUX.txt")]
    public void SanitizeSegment_PrefixesWindowsReservedDeviceNames(string input, string expected)
    {
        var result = PathSanitizer.SanitizeSegment(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    public void SanitizeSegment_EmptyOrDotsOnly_ReturnsFallback(string? input)
    {
        var result = PathSanitizer.SanitizeSegment(input, fallback: "DefaultProfile");
        Assert.Equal("DefaultProfile", result);
    }

    [Theory]
    [InlineData("Cyberpunk 2077", "cyberpunk-2077")]
    [InlineData("The Witcher 3: Wild Hunt", "the-witcher-3-wild-hunt")]
    [InlineData("  Baldur's Gate 3!!  ", "baldur-s-gate-3")]
    [InlineData("???", "game")]
    [InlineData("", "game")]
    public void CreateSlug_GeneratesStableLowercaseIdentifier(string input, string expected)
    {
        var result = PathSanitizer.CreateSlug(input);
        Assert.Equal(expected, result);
    }
}
