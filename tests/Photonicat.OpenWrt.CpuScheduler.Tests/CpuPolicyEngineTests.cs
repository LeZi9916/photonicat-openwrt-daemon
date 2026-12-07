using System;
using System.Collections.Generic;
using Xunit;

namespace Photonicat.OpenWrt.CpuScheduler.Tests;

/// <summary>
/// Tests for <see cref="CpuPolicyEngine"/>.
/// </summary>
public sealed class CpuPolicyEngineTests
{
    private static readonly IReadOnlyList<PolicyCandidate> s_ladder =
    [
        new PolicyCandidate(408000, 1),
        new PolicyCandidate(1416000, 1),
        new PolicyCandidate(1416000, 2),
        new PolicyCandidate(1416000, 4),
        new PolicyCandidate(1992000, 4),
    ];

    [Fact]
    public void Decide_EmptyLadder_KeepsTheCurrentState()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context([], 1416000, 4, 0.0, 0.0, TimeSpan.Zero));

        Assert.False(decision.Changed);
        Assert.Equal("no-candidates", decision.Reason);
        Assert.Equal(1416000, decision.FrequencyKHz);
    }

    [Fact]
    public void Decide_DemandAboveTheTarget_EscalatesImmediately()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(s_ladder, 1416000, 4, 6000000.0, 6000000.0, TimeSpan.Zero));

        Assert.True(decision.Changed);
        Assert.Equal("escalate", decision.Reason);
        Assert.Equal(1992000, decision.FrequencyKHz);
        Assert.Equal(4, decision.OnlineCores);
    }

    [Fact]
    public void Decide_IdleLoad_HoldsBeforeItDowngrades()
    {
        var engine = new CpuPolicyEngine();

        var first = engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 1000.0, TimeSpan.Zero));

        Assert.False(first.Changed);
        Assert.Equal("hold", first.Reason);

        var second = engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 1000.0, TimeSpan.FromMilliseconds(2500)));

        Assert.True(second.Changed);
        Assert.Equal("downgrade", second.Reason);
        Assert.Equal(1416000, second.FrequencyKHz);
        Assert.Equal(2, second.OnlineCores);
    }

    [Fact]
    public void Decide_Spike_BlocksTheDowngrade()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 1000.0, TimeSpan.Zero, spike: true));

        Assert.False(decision.Changed);
        Assert.Equal("spike", decision.Reason);
    }

    [Fact]
    public void Decide_MeasuredLoadAboveTheTarget_BlocksTheDowngrade()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 3000000.0, TimeSpan.Zero));

        Assert.False(decision.Changed);
        Assert.Equal("measured-load", decision.Reason);
    }

    [Fact]
    public void Decide_CoreCooldown_KeepsTheCoresButStillMovesTheFrequency()
    {
        var engine = new CpuPolicyEngine();

        engine.Decide(Context(s_ladder, 1416000, 1, 6000000.0, 6000000.0, TimeSpan.Zero));

        var decision = engine.Decide(Context(
            s_ladder,
            408000,
            1,
            6000000.0,
            6000000.0,
            TimeSpan.FromMilliseconds(500),
            cooldown: TimeSpan.FromSeconds(3)));

        Assert.True(decision.Changed);
        Assert.Equal("escalate", decision.Reason);
        Assert.Equal(1, decision.OnlineCores);
        Assert.Equal(1416000, decision.FrequencyKHz);
    }

    [Fact]
    public void Decide_StateOutsideTheLadder_ClampsImmediately()
    {
        var engine = new CpuPolicyEngine();
        var capped = new List<PolicyCandidate> { new(408000, 1), new(1416000, 1) };

        var decision = engine.Decide(Context(capped, 1992000, 4, 1000.0, 1000.0, TimeSpan.Zero));

        Assert.True(decision.Changed);
        Assert.Equal("clamp", decision.Reason);
        Assert.Equal(1416000, decision.FrequencyKHz);
        Assert.Equal(1, decision.OnlineCores);
    }

    [Fact]
    public void Decide_SufficientState_StaysSteady()
    {
        var engine = new CpuPolicyEngine();

        var decision = engine.Decide(Context(s_ladder, 1416000, 1, 1000000.0, 1000000.0, TimeSpan.Zero));

        Assert.False(decision.Changed);
        Assert.Equal("steady", decision.Reason);
    }

    [Fact]
    public void Reset_ForgetsTheHoldState()
    {
        var engine = new CpuPolicyEngine();

        engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 1000.0, TimeSpan.Zero));
        engine.Reset();

        var decision = engine.Decide(Context(s_ladder, 1416000, 4, 1000.0, 1000.0, TimeSpan.FromMilliseconds(2500)));

        Assert.False(decision.Changed);
        Assert.Equal("hold", decision.Reason);
    }

    private static PolicyContext Context(
        IReadOnlyList<PolicyCandidate> ladder,
        int currentFrequencyKHz,
        int currentOnlineCores,
        double predictedWorkRateKHz,
        double measuredWorkRateKHz,
        TimeSpan now,
        bool spike = false,
        TimeSpan? cooldown = null)
    {
        return new PolicyContext(
            ladder,
            currentFrequencyKHz,
            currentOnlineCores,
            predictedWorkRateKHz,
            measuredWorkRateKHz,
            0.75,
            0.10,
            TimeSpan.FromMilliseconds(2000),
            cooldown ?? TimeSpan.Zero,
            spike,
            now);
    }
}
