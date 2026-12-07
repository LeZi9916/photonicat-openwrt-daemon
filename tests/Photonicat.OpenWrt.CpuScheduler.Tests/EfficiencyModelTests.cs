using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="EfficiencyModel"/>.
/// </summary>
public sealed class EfficiencyModelTests
{
    [Fact]
    public void ComputeSweetSpot_PicksTheHighestFrequencyAtTheLowestVoltage()
    {
        Assert.Equal(1416000, EfficiencyModel.ComputeSweetSpot(FakeCpuFrequencyControl.DeviceOpPoints));
    }

    [Fact]
    public void ComputeSweetSpot_WithoutVoltages_FallsBackToTheHighestFrequency()
    {
        var points = new List<OpPoint> { new(408000, 0), new(1992000, 0) };

        Assert.Equal(1992000, EfficiencyModel.ComputeSweetSpot(points));
    }

    [Fact]
    public void SelectCandidateFrequencies_SkipsTheStepsAboveTheKnee()
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            FakeCpuFrequencyControl.DeviceOpPoints,
            408000,
            1992000,
            true);

        Assert.Equal([408000, 1416000, 1992000], candidates);
    }

    [Fact]
    public void SelectCandidateFrequencies_KeepsEveryFrequencyWhenTheFilterIsOff()
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            FakeCpuFrequencyControl.DeviceOpPoints,
            408000,
            1992000,
            false);

        Assert.Equal(8, candidates.Count);
        Assert.Equal(408000, candidates[0]);
        Assert.Equal(1992000, candidates[^1]);
    }

    [Fact]
    public void SelectCandidateFrequencies_HonoursTheConfiguredRange()
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            FakeCpuFrequencyControl.DeviceOpPoints,
            600000,
            1608000,
            true);

        Assert.Equal([600000, 1416000, 1608000], candidates);
    }

    [Fact]
    public void SelectCandidateFrequencies_RangeBelowTheKnee_KeepsTheFloorAndTheCeiling()
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            FakeCpuFrequencyControl.DeviceOpPoints,
            408000,
            1104000,
            true);

        Assert.Equal([408000, 1104000], candidates);
    }

    [Fact]
    public void SelectCandidateFrequencies_EmptyRange_ReturnsAnEmptyList()
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            FakeCpuFrequencyControl.DeviceOpPoints,
            2000000,
            3000000,
            true);

        Assert.Empty(candidates);
    }

    [Fact]
    public void TryParseVoltageTable_ReadsFrequencyAndMicrovoltPairs()
    {
        Assert.True(EfficiencyModel.TryParseVoltageTable("408000000:900000;1992000000:1150000", out var voltages, out var error));

        Assert.Null(error);
        Assert.Equal(900000, voltages[408000]);
        Assert.Equal(1150000, voltages[1992000]);
    }

    [Theory]
    [InlineData("408000000")]
    [InlineData("abc:900000")]
    [InlineData("0:900000")]
    [InlineData("408000000:0")]
    public void TryParseVoltageTable_RejectsInvalidEntries(string text)
    {
        Assert.False(EfficiencyModel.TryParseVoltageTable(text, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TryParseVoltageTable_EmptyText_IsAccepted()
    {
        Assert.True(EfficiencyModel.TryParseVoltageTable(string.Empty, out var voltages, out var error));

        Assert.Null(error);
        Assert.Empty(voltages);
    }

    [Fact]
    public void ApplyVoltages_OverridesTheDeviceVoltages()
    {
        var applied = EfficiencyModel.ApplyVoltages(
            FakeCpuFrequencyControl.DeviceOpPoints,
            new Dictionary<int, int> { [1416000] = 1025000 });

        Assert.Equal(1025000, applied[4].VoltageMicrovolts);
        Assert.Equal(900000, applied[0].VoltageMicrovolts);
    }
}
