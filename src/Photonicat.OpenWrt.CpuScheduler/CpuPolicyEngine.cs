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

    /// <summary>
    /// Gets whether the metric window that produced the work rates is complete. An incomplete
    /// window suspends core changes and lets the engine raise the frequency from the instantaneous
    /// reading instead of waiting for a hold time.
    /// </summary>
    public bool LoadWindowReady { get; init; } = true;

    /// <summary>
    /// Gets the work rate measured over a complete window in kilohertz, or <see langword="null"/>
    /// when only the instantaneous <see cref="MeasuredWorkRateKHz"/> is available. The window rate
    /// drives the core-up threshold and the core-up size; the instantaneous rate stays the raw
    /// per-sample value.
    /// </summary>
    public double? WindowWorkRateKHz { get; init; }

    /// <summary>
    /// Gets the work rate of the busiest core over the current window in kilohertz, or zero when the
    /// signal is unavailable. A non-finite or negative value is ignored. Every frequency the engine
    /// selects must let that core run, so the shared frequency serves a hot single core as well as
    /// the aggregate.
    /// </summary>
    public double HottestWorkRateKHz { get; init; }

    /// <summary>
    /// Gets whether one core is hot enough that the scheduler should add a core when only one is
    /// online and must not drop from two cores to one. Above two cores the aggregate rules decide,
    /// and the caller decides when the signal applies at all.
    /// </summary>
    public bool HotCore { get; init; }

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
            !double.IsFinite(context.PredictedWorkRateKHz) || context.PredictedWorkRateKHz < 0 ||
            !IsUsableWorkRate(context.WindowWorkRateKHz))
        {
            ResetPending();
            return BuildDecision(context, currentFrequency, currentCores, "invalid-metrics");
        }

        if (maximumFrequency == 0)
        {
            ResetPending();
            return BuildDecision(context, currentFrequency, currentCores, "no-candidates");
        }

        var workRate = EffectiveWorkRate(context);
        var demand = Math.Max(Math.Max(context.MeasuredWorkRateKHz, workRate), context.PredictedWorkRateKHz);
        var windowReady = context.LoadWindowReady;
        var overloaded = workRate > WorkCapacity(currentCores, maximumFrequency, context.TargetUtilization);
        var hotSingleCore = context.HotCore && currentCores == 1;
        var coreUpRequired = windowReady && currentCores < maximumCores &&
            (overloaded || hotSingleCore || context.SaturatedAndQueued);
        var coreDownPossible = windowReady && currentCores > minimumCores &&
            !context.SaturatedAndQueued && (currentCores != 2 || !context.HotCore) &&
            demand < WorkCapacity(currentCores - 1, knee, context.TargetUtilization) * CoreDownUtilizationFactor;
        var coreUpReady = Held(ref _coreUpSince, coreUpRequired, context.Now, context.CoreUpHold);
        var coreDownReady = Held(ref _coreDownSince, coreDownPossible, context.Now, context.CoreDownHold);
        var cooldownActive = _lastCoreChange is { } last && context.Now - last < context.CoreCooldown;

        if (coreUpReady && !cooldownActive)
        {
            // The prediction may raise the frequency, but it never decides how many cores are needed:
            // only the measured overload is allowed to size the increase, and a single hot core or a
            // sustained queue adds exactly one.
            var desiredCores = overloaded
                ? Math.Clamp(
                    RequiredCoreCount(workRate, maximumFrequency, context.TargetUtilization),
                    currentCores + 1,
                    maximumCores)
                : Math.Min(currentCores + 1, maximumCores);
            // The core count follows the actual rate, but the frequency shared by the new core count
            // must also serve the prediction and the instantaneous reading.
            var neededFrequency = FindAdequateFrequency(context, frequencies, desiredCores, demand, maximumFrequency);

            _frequencyDownSince = null;
            return BuildDecision(context, Math.Max(currentFrequency, neededFrequency), desiredCores, "core-up");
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

        return DecideFrequency(context, frequencies, maximumFrequency, demand, cooldownActive);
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

    /// <summary>Checks whether a core count at a frequency can serve the aggregate and the hot core.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="cores">Number of online cores the frequency would be shared by.</param>
    /// <param name="frequency">Frequency in kilohertz.</param>
    /// <param name="demand">Aggregate work rate to serve in kilohertz.</param>
    /// <returns>
    /// <see langword="true"/> when the aggregate fits the target utilization and the busiest core
    /// still fits a single core at that frequency and the same target utilization.
    /// </returns>
    private static bool ServesDemand(PolicyContext context, int cores, int frequency, double demand)
    {
        return demand <= WorkCapacity(cores, frequency, context.TargetUtilization) &&
            UsableHotWorkRate(context) <= WorkCapacity(1, frequency, context.TargetUtilization);
    }

    /// <summary>Returns the work rate the core-up rules must use.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <returns>The window rate when the caller supplied one, otherwise the instantaneous rate.</returns>
    private static double EffectiveWorkRate(PolicyContext context)
    {
        return context.WindowWorkRateKHz ?? context.MeasuredWorkRateKHz;
    }

    /// <summary>Checks whether an optional work rate can be used.</summary>
    /// <param name="workRate">Work rate to check, or <see langword="null"/> when it is absent.</param>
    /// <returns><see langword="true"/> when the rate is absent or a finite non-negative number.</returns>
    private static bool IsUsableWorkRate(double? workRate)
    {
        return workRate is not { } value || (double.IsFinite(value) && value >= 0.0);
    }

    /// <summary>Returns the hot-core rate when the caller supplied a usable value.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <returns>The hot-core rate in kilohertz, or zero when it is unavailable.</returns>
    private static double UsableHotWorkRate(PolicyContext context)
    {
        var workRate = context.HottestWorkRateKHz;

        return double.IsFinite(workRate) && workRate > 0.0 ? workRate : 0.0;
    }

    /// <summary>Calculates how many cores are needed to serve a work rate at the target utilization.</summary>
    /// <param name="workRate">Measured work rate in kilohertz.</param>
    /// <param name="frequency">Highest allowed frequency in kilohertz.</param>
    /// <param name="utilization">Fraction of total capacity available at the target utilization.</param>
    /// <returns>The smallest whole core count that serves the work rate, never below one.</returns>
    private static int RequiredCoreCount(double workRate, int frequency, double utilization)
    {
        var perCore = WorkCapacity(1, frequency, utilization);

        if (perCore <= 0.0)
        {
            return 1;
        }

        var required = Math.Ceiling(workRate / perCore);

        // Clamp in the floating point domain so a huge finite rate cannot overflow the cast.
        if (!double.IsFinite(required) || required >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return Math.Max(1, (int)required);
    }

    /// <summary>Checks a frequency against the effective hard bounds.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequency">Frequency in kilohertz.</param>
    /// <returns>Whether the frequency is within the bounds.</returns>
    private static bool IsWithinFrequencyLimits(PolicyContext context, int frequency)
    {
        return frequency > 0 && frequency >= context.MinFrequencyKHz && frequency <= context.MaxFrequencyKHz;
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
                ServesDemand(context, cores, frequency, demand))
            {
                best = frequency;
            }
        }

        return best;
    }

    /// <summary>Chooses a frequency without changing the observed core count.</summary>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Available frequency settings.</param>
    /// <param name="maximumFrequency">Highest allowed frequency in kilohertz.</param>
    /// <param name="demand">Work rate to serve in kilohertz.</param>
    /// <param name="cooldownActive">Whether core changes are temporarily suppressed.</param>
    /// <returns>The state to apply.</returns>
    private PolicyDecision DecideFrequency(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int maximumFrequency,
        double demand,
        bool cooldownActive)
    {
        var currentFrequency = context.CurrentFrequencyKHz;
        var currentCores = context.CurrentOnlineCores;

        if (!context.LoadWindowReady)
        {
            return DecideFrequencyWithoutWindow(context, frequencies, maximumFrequency);
        }

        var target = FindAdequateFrequency(context, frequencies, currentCores, demand, maximumFrequency);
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

    /// <summary>Raises the frequency from the instantaneous reading while no complete window exists.</summary>
    /// <remarks>
    /// Without a complete window there is no reliable history, so the engine never lowers the
    /// frequency, never keeps a lower-frequency hold armed and never sizes a core change from it. It
    /// only reacts to the instantaneous rate and to the optional hot-core rate, which the caller
    /// supplies before the window becomes ready.
    /// </remarks>
    /// <param name="context">State and limits of the iteration.</param>
    /// <param name="frequencies">Available frequency settings.</param>
    /// <param name="maximumFrequency">Highest allowed frequency in kilohertz.</param>
    /// <returns>The state to apply.</returns>
    private PolicyDecision DecideFrequencyWithoutWindow(
        PolicyContext context,
        IReadOnlyList<int> frequencies,
        int maximumFrequency)
    {
        _frequencyDownSince = null;
        _pendingFrequencyDownKHz = 0;

        var currentFrequency = context.CurrentFrequencyKHz;
        var currentCores = context.CurrentOnlineCores;
        var workRate = Math.Max(context.MeasuredWorkRateKHz, UsableHotWorkRate(context));
        var target = FindAdequateFrequency(context, frequencies, currentCores, workRate, maximumFrequency);

        if (target > currentFrequency)
        {
            return BuildDecision(context, target, currentCores, "escalate");
        }

        return BuildDecision(context, currentFrequency, currentCores, "hold");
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
