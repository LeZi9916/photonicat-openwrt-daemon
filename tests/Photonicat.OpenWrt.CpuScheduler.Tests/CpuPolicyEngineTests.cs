using System;
using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuPolicyEngine"/>.
/// </summary>
public sealed class CpuPolicyEngineTests
{
    /// <summary>Cost-ordered steps that omit some allowed frequencies and core counts.</summary>
    private static readonly IReadOnlyList<PolicyCandidate> s_ladder =
    [
        new PolicyCandidate(408000, 1),
        new PolicyCandidate(1416000, 1),
        new PolicyCandidate(1416000, 2),
        new PolicyCandidate(1416000, 4),
        new PolicyCandidate(1992000, 4),
    ];

    /// <summary>Allowed settings that can be used at any actual online core count.</summary>
    private static readonly IReadOnlyList<int> s_frequencies = [408000, 1008000, 1416000, 1992000];

    /// <summary>An empty ladder and unavailable frequencies leave an in-range state alone.</summary>
    [Fact]
    public void Decide_WithoutCandidates_KeepsCurrentState()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(1416000, 4) with { Ladder = [], AllowedFrequenciesKHz = null });

        Assert.False(decision.Changed);
        Assert.Equal("no-candidates", decision.Reason);
    }

    /// <summary>Frequency can increase immediately with the same core count.</summary>
    [Fact]
    public void Decide_DemandAboveCurrentFrequencyCapacity_EscalatesImmediately()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(1416000, 4, predicted: 6000000, measured: 6000000));

        Assert.Equal(new PolicyDecision(1992000, 4, "escalate", true), decision);
    }

    /// <summary>A count and frequency absent from the ladder can still use the allowed frequency settings.</summary>
    [Fact]
    public void Decide_OutsideTheLadder_DowngradesFrequencyAtTheActualCoreCount()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1200000, 3, predicted: 1000, measured: 1000);

        Assert.False(engine.Decide(context).Changed);

        var decision = engine.Decide(context with { Now = TimeSpan.FromSeconds(2) });

        Assert.Equal(new PolicyDecision(1008000, 3, "downgrade", true), decision);
    }

    /// <summary>Predicted demand can raise frequency but does not start a core-up hold on its own.</summary>
    [Fact]
    public void Decide_PredictionAlone_DoesNotAddCores()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 1, predicted: 7000000, measured: 100000);

        Assert.Equal(new PolicyDecision(1992000, 1, "escalate", true), engine.Decide(context));

        var decision = engine.Decide(context with { CurrentFrequencyKHz = 1992000, Now = TimeSpan.FromSeconds(2) });

        Assert.False(decision.Changed);
        Assert.Equal(1, decision.OnlineCores);
    }

    /// <summary>Core-up demand must exceed the capacity at the full allowed maximum for 500 milliseconds.</summary>
    [Fact]
    public void Decide_SustainedMeasuredOverload_StartsAtStrictMaxFrequencyThreshold()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 1, predicted: 6000000, measured: 1494000);

        Assert.False(engine.Decide(context).Changed);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) }).Changed);

        context = context with { MeasuredWorkRateKHz = 1494001 };
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1000) }).Changed);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1499) }).Changed);

        var decision = engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1500) });

        Assert.Equal(new PolicyDecision(1992000, 4, "core-up", true), decision);
    }

    /// <summary>A slow frequency ramp does not contribute time toward a measured core-up hold.</summary>
    [Fact]
    public void Decide_FrequencyRamp_DoesNotStartCoreUpBeforeMeasuredOverload()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(408000, 1, predicted: 2050000, measured: 350000);

        Assert.Equal(new PolicyDecision(1992000, 1, "escalate", true), engine.Decide(context));
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromSeconds(1) }).OnlineCores);

        context = context with { CurrentFrequencyKHz = 1992000, MeasuredWorkRateKHz = 1500000 };
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromSeconds(2) }).OnlineCores);
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(2499) }).OnlineCores);
        Assert.Equal(2, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(2500) }).OnlineCores);
    }

    /// <summary>A confirmed overload uses the first ladder step that can serve the forecast within the hard bounds.</summary>
    [Fact]
    public void Decide_ConfirmedCoreUp_UsesTheLadderToSizeTheIncrease()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 1, predicted: 2050000, measured: 1300000) with { MaxFrequencyKHz = 1416000 };

        Assert.Equal(1, engine.Decide(context).OnlineCores);

        var decision = engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) });

        Assert.Equal(new PolicyDecision(1416000, 2, "core-up", true), decision);
    }

    /// <summary>Queue-based core-up evidence must stay present throughout its hold window.</summary>
    [Fact]
    public void Decide_SaturationWithQueue_ConfirmsCoreUpAfterAnUninterruptedHold()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 1, predicted: 1000000, measured: 900000) with { SaturatedAndQueued = true };

        Assert.False(engine.Decide(context).Changed);
        Assert.Equal(1, engine.Decide(context with { SaturatedAndQueued = false, Now = TimeSpan.FromMilliseconds(499) }).OnlineCores);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) }).Changed);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(999) }).Changed);

        var decision = engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1000) });

        Assert.Equal(new PolicyDecision(1416000, 2, "core-up", true), decision);
    }

    /// <summary>A cheaper frequency on the chosen core-up step does not bypass the frequency-down policy.</summary>
    [Fact]
    public void Decide_ConfirmedCoreUp_PreservesAHandedInHigherFrequency()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 1, predicted: 1000000, measured: 900000) with { SaturatedAndQueued = true };

        Assert.False(engine.Decide(context).Changed);

        var decision = engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) });

        Assert.Equal(new PolicyDecision(1992000, 2, "core-up", true), decision);
    }

    /// <summary>Frequency decreases can complete while a core-down hold continues across frequency changes.</summary>
    [Fact]
    public void Decide_FrequencyAndCoreDownHolds_AreIndependent()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 4, predicted: 1000, measured: 1000);

        Assert.False(engine.Decide(context).Changed);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1999) }).Changed);
        Assert.Equal(new PolicyDecision(1416000, 4, "downgrade", true), engine.Decide(context with { Now = TimeSpan.FromSeconds(2) }));

        context = context with { CurrentFrequencyKHz = 1416000, Now = TimeSpan.FromSeconds(3) };
        Assert.False(engine.Decide(context).Changed);
        Assert.Equal(new PolicyDecision(1008000, 4, "downgrade", true), engine.Decide(context with { Now = TimeSpan.FromSeconds(5) }));
        Assert.Equal(4, engine.Decide(context with { CurrentFrequencyKHz = 1008000, Now = TimeSpan.FromMilliseconds(14999) }).OnlineCores);

        var decision = engine.Decide(context with { CurrentFrequencyKHz = 1008000, Now = TimeSpan.FromSeconds(15) });

        Assert.Equal(new PolicyDecision(1008000, 3, "core-down", true), decision);
    }

    /// <summary>Any reading at the core-down threshold interrupts the low demand confirmation.</summary>
    /// <param name="predicted">Predicted work rate at the interruption.</param>
    /// <param name="measured">Measured work rate at the interruption.</param>
    [Theory]
    [InlineData(2548800, 1000)]
    [InlineData(1000, 2548800)]
    public void Decide_CoreDown_RequiresBothRatesStrictlyBelowTheThreshold(double predicted, double measured)
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 4, predicted: 1000, measured: 1000);

        engine.Decide(context);
        engine.Decide(context with { PredictedWorkRateKHz = predicted, MeasuredWorkRateKHz = measured, Now = TimeSpan.FromSeconds(14) });
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromSeconds(15) }).OnlineCores);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(29999) }).OnlineCores);
        Assert.Equal(3, engine.Decide(context with { Now = TimeSpan.FromSeconds(30) }).OnlineCores);
    }

    /// <summary>Saturation with queued work invalidates core-down evidence even at a low reported work rate.</summary>
    [Fact]
    public void Decide_CoreDown_SaturationWithQueueResetsTheWindow()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(408000, 4, predicted: 1000, measured: 1000);

        engine.Decide(context);
        engine.Decide(context with { SaturatedAndQueued = true, Now = TimeSpan.FromSeconds(14) });
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromSeconds(15) }).OnlineCores);
        Assert.Equal(3, engine.Decide(context with { Now = TimeSpan.FromSeconds(30) }).OnlineCores);
    }

    /// <summary>Removing one core waits until the observed frequency can support demand with the remaining cores.</summary>
    [Fact]
    public void Decide_CoreDown_WaitsForFrequencyReadbackBeforeRemovingOneCore()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(408000, 2, predicted: 600000, measured: 600000);

        Assert.False(engine.Decide(context).Changed);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromMilliseconds(14999) }).Changed);

        var prepare = engine.Decide(context with { Now = TimeSpan.FromSeconds(15) });
        var unconfirmed = engine.Decide(context with { Now = TimeSpan.FromSeconds(16) });
        var confirmed = engine.Decide(context with { CurrentFrequencyKHz = 1008000, Now = TimeSpan.FromSeconds(17) });

        Assert.Equal(new PolicyDecision(1008000, 2, "prepare-core-down", true), prepare);
        Assert.Equal(prepare, unconfirmed);
        Assert.Equal(new PolicyDecision(1008000, 1, "core-down", true), confirmed);
    }

    /// <summary>A frequency cap limits the knee that is used to calculate spare capacity.</summary>
    [Fact]
    public void Decide_CoreDown_EvaluatesTheKneeWithinTheAllowedFrequencyRange()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1008000, 2, predicted: 700000, measured: 700000) with { MaxFrequencyKHz = 1008000 };

        engine.Decide(context);

        var decision = engine.Decide(context with { Now = TimeSpan.FromSeconds(15) });

        Assert.False(decision.Changed);
        Assert.Equal(2, decision.OnlineCores);
    }

    /// <summary>A rejected plan is retryable, while a partial observed change starts cooldown.</summary>
    [Fact]
    public void ObserveCoreChange_StartsCooldownOnlyAfterAnObservedMaskChange()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 1, predicted: 6000000, measured: 6000000) with { CoreCooldown = TimeSpan.FromSeconds(3) };

        engine.Decide(context);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) }).OnlineCores);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(600) }).OnlineCores);

        engine.ObserveCoreChange(TimeSpan.FromMilliseconds(600));
        context = context with { CurrentOnlineCores = 2 };
        Assert.Equal(2, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(600) }).OnlineCores);
        Assert.Equal(2, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(3599) }).OnlineCores);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(3600) }).OnlineCores);
    }

    /// <summary>Resetting the pending windows retains the cooldown from the observed change.</summary>
    [Fact]
    public void ResetPending_ClearsConfirmationWindowsAndPreservesCoreCooldown()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 4, predicted: 1000, measured: 1000) with { CoreCooldown = TimeSpan.FromSeconds(30) };

        engine.ObserveCoreChange(TimeSpan.Zero);
        engine.Decide(context);
        engine.ResetPending();
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromSeconds(2) }).Changed);
        Assert.Equal(1416000, engine.Decide(context with { Now = TimeSpan.FromSeconds(4) }).FrequencyKHz);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromSeconds(17) }).OnlineCores);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(29999) }).OnlineCores);
        Assert.Equal(3, engine.Decide(context with { Now = TimeSpan.FromSeconds(30) }).OnlineCores);
    }

    /// <summary>A change to effective capacity requires fresh core-up evidence.</summary>
    [Fact]
    public void Decide_ChangedFrequencyLimit_RestartsTheConfirmation()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 1, predicted: 1900000, measured: 1500000);

        engine.Decide(context);
        context = context with { MaxFrequencyKHz = 1416000 };
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(400) }).OnlineCores);
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) }).OnlineCores);
        Assert.Equal(2, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(900) }).OnlineCores);
    }

    /// <summary>Invalid metrics interrupt all demand windows and resume with fresh samples.</summary>
    [Fact]
    public void Decide_InvalidMetrics_ClearFrequencyAndCoreDownWindows()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 4, predicted: 1000, measured: 1000);

        engine.Decide(context);
        var invalid = engine.Decide(context with { MetricsValid = false, Now = TimeSpan.FromSeconds(1) });

        Assert.Equal(new PolicyDecision(1416000, 4, "invalid-metrics", false), invalid);
        Assert.False(engine.Decide(context with { Now = TimeSpan.FromSeconds(2) }).Changed);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromSeconds(15) }).OnlineCores);
        Assert.Equal(3, engine.Decide(context with { Now = TimeSpan.FromSeconds(17) }).OnlineCores);
    }

    /// <summary>An invalid numeric rate interrupts a pending core-up hold.</summary>
    [Fact]
    public void Decide_InvalidRate_ClearsCoreUpWindow()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 1, predicted: 6000000, measured: 6000000);

        engine.Decide(context);
        var invalid = engine.Decide(context with { MeasuredWorkRateKHz = double.NaN, Now = TimeSpan.FromMilliseconds(499) });

        Assert.False(invalid.Changed);
        Assert.Equal(1, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(500) }).OnlineCores);
        Assert.Equal(4, engine.Decide(context with { Now = TimeSpan.FromMilliseconds(1000) }).OnlineCores);
    }

    /// <summary>A frequency cap applies immediately to the actual count even when its pair is missing from the ladder.</summary>
    /// <param name="cores">Known core count, or zero when the mask is unavailable.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Decide_FrequencyHardLimit_PreservesCoreCountWithInvalidMetrics(int cores)
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, cores) with { MaxFrequencyKHz = 1008000, MetricsValid = false };

        var decision = engine.Decide(context);

        Assert.Equal(new PolicyDecision(1008000, cores, "frequency-limit", true), decision);
    }

    /// <summary>Hard core floors and caps apply immediately in either direction during cooldown.</summary>
    /// <param name="currentCores">Observed number of online cores.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Decide_HardCoreLimits_ApplyWithoutMetricsOrCooldown(int currentCores)
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1008000, currentCores) with
        {
            MinOnlineCores = 2,
            MaxOnlineCores = 2,
            MetricsValid = false,
            CoreCooldown = TimeSpan.FromSeconds(3),
        };

        engine.ObserveCoreChange(TimeSpan.Zero);
        var decision = engine.Decide(context);

        Assert.Equal(new PolicyDecision(1008000, 2, "core-limit", true), decision);
    }

    /// <summary>An emergency applies both effective thermal limits immediately despite invalid metrics.</summary>
    [Fact]
    public void Decide_ThermalEmergency_EnforcesTheHardLimitsDuringCooldown()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1992000, 4, predicted: 7000000, measured: 7000000) with
        {
            MaxOnlineCores = 1,
            MaxFrequencyKHz = 408000,
            MetricsValid = false,
            CoreCooldown = TimeSpan.FromSeconds(3),
            ThermalEmergency = true,
        };

        engine.ObserveCoreChange(TimeSpan.Zero);
        var decision = engine.Decide(context);

        Assert.Equal(new PolicyDecision(408000, 1, "thermal-emergency", true), decision);
    }

    /// <summary>Measured work and spikes protect against a lower frequency while the frequency hold is pending.</summary>
    [Fact]
    public void Decide_FrequencyDown_RequiresMeasuredHeadroomAndNoSpike()
    {
        var engine = new CpuPolicyEngine();
        var context = Context(1416000, 1, predicted: 1000, measured: 1000);

        Assert.False(engine.Decide(context).Changed);
        var spike = engine.Decide(context with { Spike = true, Now = TimeSpan.FromSeconds(2) });
        var measuredLoad = engine.Decide(context with { MeasuredWorkRateKHz = 1000000, Now = TimeSpan.FromSeconds(4) });
        var firstQuiet = engine.Decide(context with { Now = TimeSpan.FromSeconds(5) });
        var sustainedQuiet = engine.Decide(context with { Now = TimeSpan.FromSeconds(7) });

        Assert.False(spike.Changed);
        Assert.False(measuredLoad.Changed);
        Assert.False(firstQuiet.Changed);
        Assert.Equal(new PolicyDecision(1008000, 1, "downgrade", true), sustainedQuiet);
    }

    /// <summary>Builds a scheduler context with the RK3568 knee and representative allowable frequency steps.</summary>
    /// <param name="frequency">Observed frequency in kilohertz.</param>
    /// <param name="cores">Observed number of cores.</param>
    /// <param name="predicted">Predicted work in kilohertz.</param>
    /// <param name="measured">Measured work in kilohertz.</param>
    /// <returns>The test context.</returns>
    private static PolicyContext Context(int frequency, int cores, double predicted = 0, double measured = 0)
    {
        return new PolicyContext(
            s_ladder,
            frequency,
            cores,
            predicted,
            measured,
            0.75,
            0.10,
            TimeSpan.FromSeconds(2),
            TimeSpan.Zero,
            false,
            TimeSpan.Zero)
        {
            AllowedFrequenciesKHz = s_frequencies,
            MaxOnlineCores = 4,
            MinFrequencyKHz = 408000,
            MaxFrequencyKHz = 1992000,
            KneeFrequencyKHz = 1416000,
        };
    }
}
