using System;
using System.IO;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuSchedulerStateFile"/>.
/// </summary>
public sealed class CpuSchedulerStateFileTests
{
    [Fact]
    public void TryWriteAndTryRead_RoundTripsTheRestorePoint()
    {
        var path = CreatePath();

        try
        {
            var point = new CpuSchedulerRestorePoint(
                "schedutil",
                408000,
                1992000,
                [0, 1, 2, 3],
                [new ThermalTripRestore("cpu-thermal", 0, 70), new ThermalTripRestore("cpu-thermal", 1, 75)]);

            Assert.True(CpuSchedulerStateFile.TryWrite(path, point, out var error));
            Assert.Null(error);

            var read = CpuSchedulerStateFile.TryRead(path);

            Assert.NotNull(read);
            Assert.Equal("schedutil", read!.Governor);
            Assert.Equal(408000, read.MinimumFrequencyKHz);
            Assert.Equal(1992000, read.MaximumFrequencyKHz);
            Assert.Equal([0, 1, 2, 3], read.OnlineCpus);
            Assert.Equal(2, read.Trips.Count);
            Assert.Equal("cpu-thermal", read.Trips[0].ZoneType);
            Assert.Equal(70, read.Trips[0].TemperatureCelsius);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryRead_MissingFile_ReturnsNull()
    {
        Assert.Null(CpuSchedulerStateFile.TryRead(CreatePath()));
    }

    [Fact]
    public void TryRead_InvalidContent_ReturnsNull()
    {
        var path = CreatePath();

        try
        {
            File.WriteAllText(path, "not json");

            Assert.Null(CpuSchedulerStateFile.TryRead(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryDelete_RemovesTheFile()
    {
        var path = CreatePath();

        File.WriteAllText(path, "{}");
        CpuSchedulerStateFile.TryDelete(path);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TryDelete_MissingFile_DoesNothing()
    {
        CpuSchedulerStateFile.TryDelete(CreatePath());
    }

    private static string CreatePath()
    {
        return Path.Combine(AppContext.BaseDirectory, $"pcat-cpu-state-{Guid.NewGuid():N}.json");
    }
}
