using System;
using System.Collections.Generic;
using System.Linq;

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
/// <param name="CurrentFrequencyKHz">Observed CPU frequency in kilohertz.</param>
/// <param name="CurrentOnlineCores">Number of cores that are currently online, or zero when unknown.</param>
/// <param name="PredictedWorkRateKHz">Work rate the predictor expects, in kilohertz.</param>
/// <param name="MeasuredWorkRateKHz">Work rate the last reading measured, in kilohertz.</param>
/// <param name="TargetUtilization">Utilization the scheduler aims for, between zero and one.</param>
/// <param name="IdleUtilization">Utilization below which the lowest step is enough, between zero and one.</param>
/// <param name="DownHold">Time a lower frequency must stay sufficient before it is selected.</param>
/// <param name="CoreCooldown">Minimum time between confirmed normal core changes.</param>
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
    TimeSpan Now)
{
    /// <summary>Gets all allowed frequencies in kilohertz, or <see langword="null"/> to use the ladder frequencies.</summary>
    public IReadOnlyList<int>? AllowedFrequenciesKHz { get; init; }

    /// <summary>Gets the effective minimum number of online cores.</summary>
    public int MinOnlineCores { get; init; } = 1;

    /// <summary>Gets the effective maximum number of online cores.</summary>
    public int MaxOnlineCores { get; init; } = int.MaxValue;

    /// <summary>Gets the effective minimum frequency in kilohertz.</summary>
    public int MinFrequencyKHz { get; init; } = 1;

    /// <summary>Gets the effective maximum frequency in kilohertz.</summary>
    public int MaxFrequencyKHz { get; init; } = int.MaxValue;

    /// <summary>Gets the efficiency knee frequency in kilohertz, or zero to infer it from the ladder.</summary>
    public int KneeFrequencyKHz { get; init; }

    /// <summary>Gets whether emergency thermal limits replace demand-based decisions.</summary>
    public bool ThermalEmergency { get; init; }

    /// <summary>Gets whether the current observations can be used for demand-based decisions.</summary>
    public bool MetricsValid { get; init; } = true;

    /// <summary>Gets whether measured saturation coincides with runnable tasks waiting for an online core.</summary>
    public bool SaturatedAndQueued { get; init; }

    /// <summary>Gets how long the core-up condition must remain true.</summary>
    public TimeSpan CoreUpHold { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Gets how long the core-down condition must remain true.</summary>
    public TimeSpan CoreDownHold { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// The frequency and core count the policy engine selected.
/// </summary>
/// <param name="FrequencyKHz">Frequency to select, in kilohertz.</param>
/// <param name="OnlineCores">Number of cores to keep online, or zero when unknown.</param>
/// <param name="Reason">Short description of why the state was selected.</param>
/// <param name="Changed">Whether the selection differs from the current state.</param>
public readonly record struct PolicyDecision(int FrequencyKHz, int OnlineCores, string Reason, bool Changed);

/// <summary>
/// Selects a frequency and confirms core changes using separate demand windows.
/// </summary>
public sealed class CpuPolicyEngine
{
    /// <summary>The factor applied to the utilization target before permitting core removal.</summary>
    private const double CoreDownUtilizationFactor = 0.8;

    /// <summary>The timestamp when the pending lower frequency first became sufficient.</summary>
    private TimeSpan? _frequencyDownSince;

    /// <summary>The lower frequency that is being confirmed.</summary>
    private int _pendingFrequencyDownKHz;

    /// <summary>The timestamp when sustained demand for more cores was first detected.</summary>
    private TimeSpan? _coreUpSince;

    /// <summary>The timestamp when the remaining cores first had sufficient spare capacity.</summary>
    private TimeSpan? _coreDownSince;

    /// <summary>The timestamp of the last observed change to the online mask.</summary>
    private TimeSpan? _lastCoreChange;

    /// <summary>The effective limits and demand thresholds last seen by the engine.</summary>
    private (int MinCores, int MaxCores, int MinFrequency, int MaxFrequency, int Knee, double Target)? _lastLimits;

    /// <summary>
    /// Forgets the hold and cooldown state for a new control session.
    /// </summary>
    public void Reset()
    {
        ResetPending();
        _lastLimits = null;
        _lastCoreChange = null;
    }

    /// <summary>
    /// Clears all confirmation windows while preserving the timestamp of the last observed core change.
    /// </summary>
    public void ResetPending()
    {
        _frequencyDownSince = null;
        _pendingFrequencyDownKHz = 0;
        _coreUpSince = null;
        _coreDownSince = null;
    }

    /// <summary>
    /// Starts the cooldown once a changed online mask has been observed.
    /// </summary>
    /// <param name="now">Monotonic timestamp of the observation.</param>
    public void ObserveCoreChange(TimeSpan now)
    {
        ResetPending();
        _lastCoreChange = now;
    }

    /// <summary>
    /// Selects the frequency and core count for one control iteration.
    /// </summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <returns>The state to apply.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the ladder is <see langword="null"/>.</exception>
    public PolicyDecision Decide(PolicyContext context)
    {
        ArgumentNullException.ThrowIfNull(context.Ladder);

        var frequencies = context.AllowedFrequenciesKHz ?? context.Ladder.Select(static step => step.FrequencyKHz).ToArray();
        var minimumCores = Math.Max(1, Math.Min(context.MinOnlineCores, context.MaxOnlineCores));
        var maximumCores = Math.Max(minimumCores, context.MaxOnlineCores);
        var kneeLimit = context.KneeFrequencyKHz > 0 ? context.KneeFrequencyKHz : InferKnee(context, maximumCores);
        var (minimumFrequency, maximumFrequency, knee) = GetFrequencyLimits(context, frequencies, kneeLimit);
        var limits = (minimumCores, maximumCores, minimumFrequency, maximumFrequency, knee, context.TargetUtilization);

        if (_lastLimits is not { } lastLimits || lastLimits != limits)
        {
            ResetPending();
            _lastLimits = limits;
        }

        var currentCores = context.CurrentOnlineCores;
        var currentFrequency = context.CurrentFrequencyKHz;
        var limitedCores = currentCores > 0 ? Math.Clamp(currentCores, minimumCores, maximumCores) : currentCores;
        var limitedFrequency = currentFrequency;

        if (currentFrequency < context.MinFrequencyKHz)
        {
            limitedFrequency = minimumFrequency > 0 ? minimumFrequency : context.MinFrequencyKHz;
        }
        else if (currentFrequency > context.MaxFrequencyKHz)
        {
            limitedFrequency = maximumFrequency > 0 ? maximumFrequency : context.MaxFrequencyKHz;
        }

        if (context.ThermalEmergency || limitedCores != currentCores || limitedFrequency != currentFrequency)
        {
            ResetPending();
            var reason = context.ThermalEmergency ? "thermal-emergency" : limitedCores != currentCores ? "core-limit" : "frequency-limit";
            return BuildDecision(context, limitedFrequency, limitedCores, reason);
        }

        if (!context.MetricsValid || currentCores <= 0 || currentFrequency <= 0 ||
            !double.IsFinite(context.MeasuredWorkRateKHz) || context.MeasuredWorkRateKHz < 0 ||
            !double.IsFinite(context.PredictedWorkRateKHz) || context.PredictedWorkRateKHz < 0)
        {
            ResetPending();
            return BuildDecision(context, currentFrequency, currentCores, "invalid-metrics");
        }

        if (maximumFrequency == 0)
        {
            ResetPending();
            return BuildDecision(context, currentFrequency, currentCores, "no-candidates");
        }

        var demand = Math.Max(context.MeasuredWorkRateKHz, context.PredictedWorkRateKHz);
        var coreUpRequired = currentCores < maximumCores && (context.SaturatedAndQueued ||
            context.MeasuredWorkRateKHz > WorkCapacity(currentCores, maximumFrequency, context.TargetUtilization));
        var coreDownPossible = currentCores > minimumCores && !context.SaturatedAndQueued &&
            demand < WorkCapacity(currentCores - 1, knee, context.TargetUtilization) * CoreDownUtilizationFactor;
        var coreUpReady = Held(ref _coreUpSince, coreUpRequired, context.Now, context.CoreUpHold);
        var coreDownReady = Held(ref _coreDownSince, coreDownPossible, context.Now, context.CoreDownHold);
        var cooldownActive = _lastCoreChange is { } last && context.Now - last < context.CoreCooldown;

        if (coreUpReady && !cooldownActive &&
            SelectLadderStep(context, frequencies, currentCores + 1, maximumCores, demand) is { } increase)
        {
            _frequencyDownSince = null;
            return BuildDecision(context, Math.Max(currentFrequency, increase.FrequencyKHz), increase.OnlineCores, "core-up");
        }

        if (coreDownReady && !cooldownActive)
        {
            _frequencyDownSince = null;
            var remainingCores = currentCores - 1;
            var safeFrequency = FindAdequateFrequency(context, frequencies, remainingCores, demand, maximumFrequency);

            if (currentFrequency < safeFrequency)
            {
                return BuildDecision(context, safeFrequency, currentCores, "prepare-core-down");
            }

            return BuildDecision(context, currentFrequency, remainingCores, "core-down");
        }

        return DecideFrequency(context, frequencies, minimumCores, maximumCores, maximumFrequency, demand, cooldownActive);
    }

    /// <summary>Returns the greatest permitted setting within the knee or the minimum permitted setting.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Available frequency settings.</param>
    /// <param name="kneeLimit">Unrounded efficiency knee in kilohertz.</param>
    /// <returns>The minimum, maximum and knee frequencies in kilohertz, or zeros when none are allowed.</returns>
    private static (int Minimum, int Maximum, int Knee) GetFrequencyLimits(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int kneeLimit)
    {
        var minimum = 0;
        var maximum = 0;
        var knee = 0;

        foreach (var frequency in frequencies)
        {
            if (!IsWithinFrequencyLimits(context, frequency))
            {
                continue;
            }

            minimum = minimum == 0 ? frequency : Math.Min(minimum, frequency);
            maximum = Math.Max(maximum, frequency);

            if (frequency <= kneeLimit)
            {
                knee = Math.Max(knee, frequency);
            }
        }

        return (minimum, maximum, knee == 0 ? minimum : knee);
    }

    /// <summary>Infers the knee as the first frequency used at the largest ladder core count.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="maximumCores">Highest allowed core count.</param>
    /// <returns>The inferred knee in kilohertz.</returns>
    private static int InferKnee(PolicyContext context, int maximumCores)
    {
        var knee = 0;
        var largestCount = 0;

        foreach (var step in context.Ladder)
        {
            if (step.OnlineCores > largestCount && step.OnlineCores <= maximumCores && IsWithinFrequencyLimits(context, step.FrequencyKHz))
            {
                largestCount = step.OnlineCores;
                knee = step.FrequencyKHz;
            }
        }

        return knee;
    }

    /// <summary>Determines whether a demand condition has held continuously for the configured duration.</summary>
    /// <param name="since">Timestamp of the first eligible sample, updated when the condition changes.</param>
    /// <param name="eligible">Whether the condition is met in the current sample.</param>
    /// <param name="now">Monotonic timestamp of the sample.</param>
    /// <param name="duration">Required hold time.</param>
    /// <returns>Whether the condition has met the hold time.</returns>
    private static bool Held(ref TimeSpan? since, bool eligible, TimeSpan now, TimeSpan duration)
    {
        if (!eligible)
        {
            since = null;
            return false;
        }

        since ??= now;
        return now - since.Value >= duration;
    }

    /// <summary>Calculates usable work capacity from the frequency, cores and utilization.</summary>
    /// <param name="cores">Number of online cores.</param>
    /// <param name="frequency">Frequency in kilohertz.</param>
    /// <param name="utilization">Fraction of total capacity available at the target utilization.</param>
    /// <returns>Usable CPU work rate in kilohertz.</returns>
    private static double WorkCapacity(int cores, int frequency, double utilization)
    {
        return (double)cores * frequency * utilization;
    }

    /// <summary>Checks a frequency against the effective hard bounds.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequency">Frequency in kilohertz.</param>
    /// <returns>Whether the frequency is within the bounds.</returns>
    private static bool IsWithinFrequencyLimits(PolicyContext context, int frequency)
    {
        return frequency > 0 && frequency >= context.MinFrequencyKHz && frequency <= context.MaxFrequencyKHz;
    }

    /// <summary>Chooses the first sufficient permitted ladder step, falling back to the greatest usable capacity.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Allowed frequency settings.</param>
    /// <param name="minimumCores">Lowest permissible candidate count for this decision.</param>
    /// <param name="maximumCores">Highest permissible candidate count for this decision.</param>
    /// <param name="demand">Work rate to serve in kilohertz.</param>
    /// <returns>The selected step, or <see langword="null"/> when there is no permitted step.</returns>
    private static PolicyCandidate? SelectLadderStep(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int minimumCores,
        int maximumCores,
        double demand)
    {
        PolicyCandidate? largest = null;
        var largestCapacity = 0.0;

        foreach (var step in context.Ladder)
        {
            if (step.OnlineCores < minimumCores || step.OnlineCores > maximumCores ||
                !IsWithinFrequencyLimits(context, step.FrequencyKHz) || !frequencies.Contains(step.FrequencyKHz))
            {
                continue;
            }

            var capacity = WorkCapacity(step.OnlineCores, step.FrequencyKHz, context.TargetUtilization);

            if (demand <= capacity)
            {
                return step;
            }

            if (largest is null || capacity > largestCapacity)
            {
                largest = step;
                largestCapacity = capacity;
            }
        }

        return largest;
    }

    /// <summary>Finds the lowest allowed frequency sufficient for a fixed core count.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Available frequency settings.</param>
    /// <param name="cores">Number of online cores.</param>
    /// <param name="demand">Work rate to serve in kilohertz.</param>
    /// <param name="maximumFrequency">Highest allowed frequency in kilohertz.</param>
    /// <returns>The lowest adequate frequency, or the highest allowed frequency when demand exceeds capacity.</returns>
    private static int FindAdequateFrequency(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int cores,
        double demand,
        int maximumFrequency)
    {
        var best = maximumFrequency;

        foreach (var frequency in frequencies)
        {
            if (frequency < best && IsWithinFrequencyLimits(context, frequency) &&
                demand <= WorkCapacity(cores, frequency, context.TargetUtilization))
            {
                best = frequency;
            }
        }

        return best;
    }

    /// <summary>Chooses a frequency without changing the observed core count.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Available frequency settings.</param>
    /// <param name="minimumCores">Lowest allowable core count.</param>
    /// <param name="maximumCores">Highest allowable core count.</param>
    /// <param name="maximumFrequency">Highest allowed frequency in kilohertz.</param>
    /// <param name="demand">Work rate to serve in kilohertz.</param>
    /// <param name="cooldownActive">Whether core changes are temporarily suppressed.</param>
    /// <returns>The state to apply.</returns>
    private PolicyDecision DecideFrequency(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int minimumCores,
        int maximumCores,
        int maximumFrequency,
        double demand,
        bool cooldownActive)
    {
        var currentFrequency = context.CurrentFrequencyKHz;
        var currentCores = context.CurrentOnlineCores;
        var step = SelectLadderStep(context, frequencies, minimumCores, maximumCores, demand);
        var target = step is { } selected && selected.OnlineCores == currentCores &&
            demand <= WorkCapacity(currentCores, selected.FrequencyKHz, context.TargetUtilization)
            ? selected.FrequencyKHz
            : FindAdequateFrequency(context, frequencies, currentCores, demand, maximumFrequency);
        var down = 0;

        if (target < currentFrequency && !context.Spike && !context.SaturatedAndQueued)
        {
            foreach (var frequency in frequencies)
            {
                if (frequency < currentFrequency && frequency >= target && IsWithinFrequencyLimits(context, frequency))
                {
                    down = Math.Max(down, frequency);
                }
            }
        }

        if (_pendingFrequencyDownKHz != down)
        {
            _frequencyDownSince = null;
            _pendingFrequencyDownKHz = down;
        }

        if (Held(ref _frequencyDownSince, down > 0, context.Now, context.DownHold))
        {
            _frequencyDownSince = null;
            return BuildDecision(context, down, currentCores, "downgrade");
        }

        if (target > currentFrequency)
        {
            return BuildDecision(context, target, currentCores, "escalate");
        }

        if (down > 0)
        {
            return BuildDecision(context, currentFrequency, currentCores, "hold");
        }

        if (context.Spike || context.SaturatedAndQueued)
        {
            return BuildDecision(context, currentFrequency, currentCores, "spike");
        }

        if (_coreUpSince is not null || _coreDownSince is not null)
        {
            return BuildDecision(context, currentFrequency, currentCores, cooldownActive ? "core-cooldown" : "core-hold");
        }

        return BuildDecision(context, currentFrequency, currentCores, "steady");
    }

    /// <summary>Builds a decision relative to the latest observations without updating hold or cooldown state.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequency">Selected frequency in kilohertz.</param>
    /// <param name="cores">Selected online core count.</param>
    /// <param name="reason">Short description of why the state was selected.</param>
    /// <returns>The state to apply.</returns>
    private static PolicyDecision BuildDecision(PolicyContext context, int frequency, int cores, string reason)
    {
        var changed = frequency != context.CurrentFrequencyKHz || cores != context.CurrentOnlineCores;
        return new PolicyDecision(frequency, cores, reason, changed);
    }
}
