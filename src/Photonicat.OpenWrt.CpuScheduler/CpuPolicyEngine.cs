using System;
using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// One step of the ladder the scheduler walks.
/// </summary>
/// <param name="FrequencyKHz">Frequency of the step in kilohertz.</param>
/// <param name="OnlineCores">Number of online cores of the step.</param>
public readonly record struct PolicyCandidate(int FrequencyKHz, int OnlineCores);

/// <summary>
/// Everything the policy engine needs for one decision.
/// </summary>
/// <param name="Ladder">Candidate steps ordered by ascending cost.</param>
/// <param name="CurrentFrequencyKHz">Frequency the cores currently run at, in kilohertz.</param>
/// <param name="CurrentOnlineCores">Number of cores that are currently online.</param>
/// <param name="PredictedWorkRateKHz">Work rate the predictor expects, in kilohertz.</param>
/// <param name="MeasuredWorkRateKHz">Work rate the last reading measured, in kilohertz.</param>
/// <param name="TargetUtilization">Utilization the scheduler aims for, between zero and one.</param>
/// <param name="IdleUtilization">Utilization below which the lowest step is enough, between zero and one.</param>
/// <param name="DownHold">Time a lower step must stay sufficient before it is taken.</param>
/// <param name="CoreCooldown">Minimum time between two core changes.</param>
/// <param name="Spike">Whether the last reading overshot the target by more than the spike threshold.</param>
/// <param name="Now">Monotonic timestamp of the decision.</param>
public readonly record struct PolicyContext(
    IReadOnlyList<PolicyCandidate> Ladder,
    int CurrentFrequencyKHz,
    int CurrentOnlineCores,
    double PredictedWorkRateKHz,
    double MeasuredWorkRateKHz,
    double TargetUtilization,
    double IdleUtilization,
    TimeSpan DownHold,
    TimeSpan CoreCooldown,
    bool Spike,
    TimeSpan Now);

/// <summary>
/// The step the policy engine selected.
/// </summary>
/// <param name="FrequencyKHz">Frequency to select, in kilohertz.</param>
/// <param name="OnlineCores">Number of cores to keep online.</param>
/// <param name="Reason">Short description of why the step was selected.</param>
/// <param name="Changed">Whether the step differs from the current state.</param>
public readonly record struct PolicyDecision(int FrequencyKHz, int OnlineCores, string Reason, bool Changed);

/// <summary>
/// Selects the cheapest step of the ladder that serves the predicted demand.
/// </summary>
/// <remarks>
/// The engine escalates immediately, because a missed demand costs latency, and de-escalates only
/// after a lower step stayed sufficient for the hold time, because an unnecessary step costs
/// energy. Core changes respect their own cooldown, so a core is never toggled in a burst.
/// </remarks>
public sealed class CpuPolicyEngine
{
    private TimeSpan? _downgradeSince;
    private TimeSpan? _lastCoreChange;

    /// <summary>
    /// Forgets the hold and cooldown state.
    /// </summary>
    public void Reset()
    {
        _downgradeSince = null;
        _lastCoreChange = null;
    }

    /// <summary>
    /// Selects the step for one control iteration.
    /// </summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <returns>The step to apply.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the ladder is <see langword="null"/>.</exception>
    public PolicyDecision Decide(PolicyContext context)
    {
        ArgumentNullException.ThrowIfNull(context.Ladder);

        if (context.Ladder.Count == 0)
        {
            return new PolicyDecision(context.CurrentFrequencyKHz, context.CurrentOnlineCores, "no-candidates", false);
        }

        var exactIndex = FindExactIndex(context);

        if (exactIndex < 0)
        {
            var clamped = FindClampedIndex(context);
            _downgradeSince = null;
            return BuildDecision(context, clamped, "clamp");
        }

        var requiredIndex = FindRequiredIndex(context);

        if (requiredIndex > exactIndex)
        {
            var target = SelectEscalation(context, exactIndex, requiredIndex);
            _downgradeSince = null;
            return BuildDecision(context, target, "escalate");
        }

        if (requiredIndex < exactIndex)
        {
            if (context.Spike)
            {
                _downgradeSince = null;
                return BuildDecision(context, exactIndex, "spike");
            }

            var target = exactIndex - 1;

            if (context.Ladder[target].OnlineCores != context.CurrentOnlineCores && IsCoreCooldownActive(context))
            {
                var sameCores = FindSameCoreIndex(context, exactIndex - 1);

                if (sameCores < 0)
                {
                    _downgradeSince = null;
                    return BuildDecision(context, exactIndex, "core-cooldown");
                }

                target = sameCores;
            }

            if (!Satisfies(context.Ladder[target], context.MeasuredWorkRateKHz, context.TargetUtilization))
            {
                _downgradeSince = null;
                return BuildDecision(context, exactIndex, "measured-load");
            }

            if (_downgradeSince is null)
            {
                _downgradeSince = context.Now;
                return BuildDecision(context, exactIndex, "hold");
            }

            if (context.Now - _downgradeSince.Value < context.DownHold)
            {
                return BuildDecision(context, exactIndex, "hold");
            }

            _downgradeSince = null;
            return BuildDecision(context, target, "downgrade");
        }

        _downgradeSince = null;
        return BuildDecision(context, exactIndex, "steady");
    }

    private static bool Satisfies(PolicyCandidate candidate, double workRateKHz, double targetUtilization)
    {
        var capacity = (double)candidate.FrequencyKHz * candidate.OnlineCores;

        if (capacity <= 0.0)
        {
            return false;
        }

        return workRateKHz / capacity <= targetUtilization;
    }

    private static int FindExactIndex(PolicyContext context)
    {
        for (var index = 0; index < context.Ladder.Count; index++)
        {
            var candidate = context.Ladder[index];

            if (candidate.FrequencyKHz == context.CurrentFrequencyKHz &&
                candidate.OnlineCores == context.CurrentOnlineCores)
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindClampedIndex(PolicyContext context)
    {
        var best = 0;

        for (var index = 0; index < context.Ladder.Count; index++)
        {
            var candidate = context.Ladder[index];

            if (candidate.FrequencyKHz <= context.CurrentFrequencyKHz &&
                candidate.OnlineCores <= context.CurrentOnlineCores)
            {
                best = index;
            }
        }

        return best;
    }

    private static int FindSameCoreIndex(PolicyContext context, int startIndex)
    {
        for (var index = startIndex; index >= 0; index--)
        {
            if (context.Ladder[index].OnlineCores == context.CurrentOnlineCores)
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindRequiredIndex(PolicyContext context)
    {
        if (Satisfies(context.Ladder[0], context.PredictedWorkRateKHz, context.IdleUtilization))
        {
            return 0;
        }

        for (var index = 0; index < context.Ladder.Count; index++)
        {
            if (Satisfies(context.Ladder[index], context.PredictedWorkRateKHz, context.TargetUtilization))
            {
                return index;
            }
        }

        return context.Ladder.Count - 1;
    }

    private int SelectEscalation(PolicyContext context, int currentIndex, int requiredIndex)
    {
        if (context.Ladder[requiredIndex].OnlineCores == context.CurrentOnlineCores)
        {
            return requiredIndex;
        }

        if (!IsCoreCooldownActive(context))
        {
            return requiredIndex;
        }

        var sameCores = FindSameCoreIndex(context, requiredIndex);
        return sameCores > currentIndex ? sameCores : currentIndex;
    }

    private bool IsCoreCooldownActive(PolicyContext context)
    {
        if (context.CoreCooldown <= TimeSpan.Zero)
        {
            return false;
        }

        var last = _lastCoreChange;
        return last is not null && context.Now - last.Value < context.CoreCooldown;
    }

    private PolicyDecision BuildDecision(PolicyContext context, int index, string reason)
    {
        var candidate = context.Ladder[index];
        var changed = candidate.FrequencyKHz != context.CurrentFrequencyKHz ||
            candidate.OnlineCores != context.CurrentOnlineCores;

        if (changed && candidate.OnlineCores != context.CurrentOnlineCores)
        {
            _lastCoreChange = context.Now;
        }

        return new PolicyDecision(candidate.FrequencyKHz, candidate.OnlineCores, reason, changed);
    }
}
