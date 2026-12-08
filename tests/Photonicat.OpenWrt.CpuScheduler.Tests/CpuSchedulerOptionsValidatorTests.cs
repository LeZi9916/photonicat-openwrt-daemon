using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuSchedulerOptionsValidator"/>.
/// </summary>
public sealed class CpuSchedulerOptionsValidatorTests
{
    private static readonly CpuCapabilities s_capabilities = FakeCpuFrequencyControl.CreateCapabilities();
    private static readonly ThermalCapabilities s_thermal = new(["cpu-thermal"], ["step_wise"], true, 95);

    [Fact]
    public void TryNormalize_Defaults_ResolveToTheDeviceLimits()
    {
        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(new CpuSchedulerOptions(), s_capabilities, s_thermal, out var normalized, out var warnings, out var error));

        Assert.Null(error);
        Assert.Empty(warnings);
        Assert.Equal(408000, normalized.MinFrequencyKHz);
        Assert.Equal(1992000, normalized.MaxFrequencyKHz);
        Assert.Equal(1, normalized.MinOnlineCores);
        Assert.Equal(4, normalized.MaxOnlineCores);
    }

    [Fact]
    public void TryNormalize_OutOfRangeValues_AreClampedWithAWarning()
    {
        var candidate = new CpuSchedulerOptions
        {
            MinFrequencyKHz = 100000,
            MaxFrequencyKHz = 9000000,
            SampleIntervalMs = 5,
            TargetUtilization = 99,
            EwmaAlpha = 5.0,
        };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out var normalized, out var warnings, out _));

        Assert.Equal(408000, normalized.MinFrequencyKHz);
        Assert.Equal(1992000, normalized.MaxFrequencyKHz);
        Assert.Equal(50, normalized.SampleIntervalMs);
        Assert.Equal(95, normalized.TargetUtilization);
        Assert.Equal(1.0, normalized.EwmaAlpha);
        Assert.NotEmpty(warnings);
    }

    /// <summary>Verifies the hold limits and the warnings for each clamped value.</summary>
    /// <param name="hold">Candidate hold time in milliseconds.</param>
    /// <param name="expected">Expected normalized hold time in milliseconds.</param>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(60000, 60000)]
    [InlineData(60001, 60000)]
    public void TryNormalize_CoreHoldTimes_ClampToTheInclusiveRange(int hold, int expected)
    {
        var candidate = new CpuSchedulerOptions
        {
            CoreUpHoldMs = hold,
            CoreDownHoldMs = hold,
        };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out var normalized, out var warnings, out var error));

        Assert.Null(error);
        Assert.Equal(expected, normalized.CoreUpHoldMs);
        Assert.Equal(expected, normalized.CoreDownHoldMs);

        if (hold == expected)
        {
            Assert.Empty(warnings);
        }
        else
        {
            Assert.Equal(
                [$"CoreUpHoldMs was clamped from {hold} to {expected}", $"CoreDownHoldMs was clamped from {hold} to {expected}"],
                warnings);
        }
    }

    [Fact]
    public void TryNormalize_InvertedFrequencyRange_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { MinFrequencyKHz = 1992000, MaxFrequencyKHz = 408000 };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Equal("MinFreqKHz is higher than MaxFreqKHz", error);
    }

    [Fact]
    public void TryNormalize_InvertedCoreRange_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { MinOnlineCores = 4, MaxOnlineCores = 2 };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Equal("MinOnlineCores is higher than MaxOnlineCores", error);
    }

    [Fact]
    public void TryNormalize_RaisedKernelTripsWithoutThermalManagement_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { ThermalEnabled = false, KernelThermal = KernelThermalMode.Raise };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Equal("KernelThermal=Raise requires the thermal management of the scheduler", error);
    }

    [Fact]
    public void TryNormalize_EmergencyAtTheCriticalTrip_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { ThermalEmergencyCelsius = 95 };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Contains("critical trip", error);
    }

    [Fact]
    public void TryNormalize_PassiveTripAboveTheEmergency_IsAccepted()
    {
        var candidate = new CpuSchedulerOptions { ThermalEmergencyCelsius = 88, KernelPassiveTripCelsius = 90 };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out var normalized, out _, out _));
        Assert.Equal(90, normalized.KernelPassiveTripCelsius);
    }

    [Fact]
    public void TryNormalize_PassiveTripBelowTheEmergency_IsRaisedToTheEmergency()
    {
        var candidate = new CpuSchedulerOptions { ThermalEmergencyCelsius = 88, KernelPassiveTripCelsius = 70 };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out var normalized, out var warnings, out _));
        Assert.Equal(88, normalized.KernelPassiveTripCelsius);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void TryNormalize_InvalidCurve_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { ThermalCurve = "70:816000;60:1416000" };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Contains("Curve is invalid", error);
    }

    [Fact]
    public void TryNormalize_InvalidVoltageTable_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { VoltageTableMicrovolts = "not-a-pair" };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Contains("VoltageTableMicrovolts is invalid", error);
    }

    [Fact]
    public void TryNormalize_EmptyThermalZones_IsRejected()
    {
        var candidate = new CpuSchedulerOptions { ThermalZones = "  " };

        Assert.False(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Equal("Zones must name at least one thermal zone", error);
    }

    [Fact]
    public void TryNormalize_WithoutCapabilities_KeepsTheSuppliedValues()
    {
        var candidate = new CpuSchedulerOptions { MinFrequencyKHz = 500000, MaxFrequencyKHz = 1500000, MaxOnlineCores = 2 };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, CpuCapabilities.Empty, ThermalCapabilities.Empty, out var normalized, out _, out _));

        Assert.Equal(500000, normalized.MinFrequencyKHz);
        Assert.Equal(1500000, normalized.MaxFrequencyKHz);
        Assert.Equal(2, normalized.MaxOnlineCores);
    }

    [Fact]
    public void TryNormalize_EmptyCoreCurve_IsAccepted()
    {
        var candidate = new CpuSchedulerOptions { ThermalCoreCurve = string.Empty };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void TryNormalize_DisabledThermalManagement_SkipsTheCurveChecks()
    {
        var candidate = new CpuSchedulerOptions
        {
            ThermalEnabled = false,
            KernelThermal = KernelThermalMode.Keep,
            ThermalCurve = "nonsense",
        };

        Assert.True(CpuSchedulerOptionsValidator.TryNormalize(candidate, s_capabilities, s_thermal, out _, out _, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void TryNormalize_NullArguments_Throw()
    {
        Assert.Throws<System.ArgumentNullException>(() => CpuSchedulerOptionsValidator.TryNormalize(
            null!,
            s_capabilities,
            s_thermal,
            out _,
            out IReadOnlyList<string> _,
            out _));
    }
}
