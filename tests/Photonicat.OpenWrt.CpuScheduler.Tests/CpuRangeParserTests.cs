using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuRangeParser"/>.
/// </summary>
public sealed class CpuRangeParserTests
{
    [Theory]
    [InlineData("0-3", new[] { 0, 1, 2, 3 })]
    [InlineData("0", new[] { 0 })]
    [InlineData("0 2 4", new[] { 0, 2, 4 })]
    [InlineData("2-4,7", new[] { 2, 3, 4, 7 })]
    [InlineData("3-1", new int[0])]
    [InlineData("", new int[0])]
    [InlineData("abc", new int[0])]
    public void Parse_ReadsTheKernelSyntax(string text, int[] expected)
    {
        Assert.Equal(expected, CpuRangeParser.Parse(text));
    }

    [Fact]
    public void Parse_NullText_ReturnsAnEmptyList()
    {
        Assert.Empty(CpuRangeParser.Parse(null));
    }
}
