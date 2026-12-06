using Photonicat.OpenWrt.Pmu.Protocol;
using System;
using Xunit;

namespace Photonicat.OpenWrt.Pmu.Protocol.Tests;

/// <summary>
/// Tests for <see cref="BatteryTable"/>.
/// </summary>
public sealed class BatteryTableTests
{
    [Fact]
    public void DefaultTables_HaveElevenStrictlyDecreasingEntries()
    {
        Assert.True(BatteryTable.IsValid(BatteryTable.DefaultCharge.Entries));
        Assert.True(BatteryTable.IsValid(BatteryTable.DefaultDischarge.Entries));
        Assert.True(BatteryTable.IsValid(BatteryTable.DefaultDischarge5G.Entries));
        Assert.Equal(4200, BatteryTable.DefaultDischarge[0]);
        Assert.Equal(3450, BatteryTable.DefaultDischarge[BatteryTable.EntryCount - 1]);
        Assert.Equal(3600, BatteryTable.DefaultDischarge5G[BatteryTable.EntryCount - 1]);
        Assert.Equal(3700, BatteryTable.DefaultCharge[BatteryTable.EntryCount - 1]);
    }

    [Fact]
    public void IsValid_TooFewEntries_ReturnsFalse()
    {
        ReadOnlySpan<ushort> entries = [4200, 4100, 4000];

        Assert.False(BatteryTable.IsValid(entries));
    }

    [Fact]
    public void IsValid_EqualNeighbours_ReturnsFalse()
    {
        ReadOnlySpan<ushort> entries = [4200, 4060, 4060, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 3450];

        Assert.False(BatteryTable.IsValid(entries));
    }

    [Fact]
    public void IsValid_IncreasingEntries_ReturnsFalse()
    {
        ReadOnlySpan<ushort> entries = [3450, 4060, 3980, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 4200];

        Assert.False(BatteryTable.IsValid(entries));
    }

    [Fact]
    public void IsValid_ExtraEntriesBeyondEleven_ReturnsTrue()
    {
        ReadOnlySpan<ushort> entries = [4200, 4060, 3980, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 3450, 3300];

        Assert.True(BatteryTable.IsValid(entries));
    }

    [Fact]
    public void Create_InvalidEntries_Throws()
    {
        var entries = new ushort[] { 1, 2, 3 };

        Assert.Throws<ArgumentException>(() => BatteryTable.Create(entries));
    }

    [Fact]
    public void TryCreate_ValidEntries_KeepsTheFirstElevenEntries()
    {
        ReadOnlySpan<ushort> entries = [4200, 4060, 3980, 3920, 3870, 3820, 3790, 3770, 3740, 3680, 3450, 3300];

        Assert.True(BatteryTable.TryCreate(entries, out var table));
        Assert.Equal(BatteryTable.EntryCount, table.Entries.Length);
        Assert.Equal(3450, table[BatteryTable.EntryCount - 1]);
    }

    [Fact]
    public void TryCreate_InvalidEntries_ReturnsFalse()
    {
        ReadOnlySpan<ushort> entries = [1, 2, 3];

        Assert.False(BatteryTable.TryCreate(entries, out var table));
        Assert.Null(table);
    }
}
