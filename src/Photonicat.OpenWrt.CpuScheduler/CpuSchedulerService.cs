using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Owns the CPU frequency domain, the online state of the cores and the thermal management of the
/// daemon.
/// </summary>
/// <remarks>
/// The service takes the frequency domain away from the kernel governor, drives it from a predicted
/// work rate and hands it back the way it found it. Every decision is taken inside
/// <see cref="Tick"/>, which the loop calls on its own task and which the tests drive directly.
/// </remarks>
public sealed class CpuSchedulerService : ICpuScheduler, IAsyncDisposable
{
    /// <summary>Default path of the file that remembers the state to restore after a crash.</summary>
    public const string DefaultStatePath = "/tmp/pcat-cpu-scheduler-state.json";

    /// <summary>Default path of the file the watchdog watches.</summary>
    public const string DefaultHeartbeatPath = "/tmp/pcat-cpu-scheduler.heartbeat";

    /// <summary>Utilization of a core above which it counts as saturated.</summary>
    private const double SaturationThreshold = 0.95;

    private readonly ICpuFrequencyControl _frequency;
    private readonly IThermalControl _thermal;
    private readonly ICpuMetricsSource _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CpuSchedulerService> _logger;
    private readonly string _configPath;
    private readonly string _statePath;
    private readonly string _heartbeatPath;
    private readonly object _sync = new();
    private readonly CpuLoadCalculator _load = new();
    private readonly CpuPolicyEngine _engine = new();
    private readonly HashSet<int> _failedCpus = [];
    private readonly long _startTimestamp;

    private CpuSchedulerOptions _options;
    private CpuCapabilities _capabilities = CpuCapabilities.Empty;
    private ThermalCapabilities _thermalCapabilities = ThermalCapabilities.Empty;
    private IReadOnlyList<OpPoint> _opPoints = [];
    private CpuSchedulerRestorePoint? _restorePoint;
    private CpuSchedulerStatus _status = CpuSchedulerStatus.Disabled;
    private LoadPredictor? _predictor;
    private ThermalGovernor? _thermalGovernor;
    private ThermalLimit _thermalLimit = new(int.MaxValue, int.MaxValue, false, "no-limit");
    private IReadOnlyList<double> _lastUtilization = [];
    private CancellationTokenSource? _loopCancellation;
    private Task? _loopTask;

    private bool _enabled;
    private bool _onBattery;
    private bool _kernelThermalRaised;
    private bool _kernelThermalRestoredByEmergency;
    private long _tickCount;
    private TimeSpan _lastThermalRead;
    private int _appliedFrequencyKHz;
    private int _targetOnlineCores;
    private int _temperatureCelsius;
    private double _measuredWorkRateKHz;
    private double _predictedWorkRateKHz;
    private string _lastReason = "disabled";
    private string? _lastError;

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuSchedulerService"/> class.
    /// </summary>
    /// <param name="frequency">Access to the CPU frequency domain and to the core online state.</param>
    /// <param name="thermal">Access to the thermal zones.</param>
    /// <param name="metrics">Source of the CPU time counters.</param>
    /// <param name="options">Options the scheduler starts with.</param>
    /// <param name="configPath">Path of the configuration file the options are stored in.</param>
    /// <param name="timeProvider">Clock used for the monotonic timing and the wall clock reads.</param>
    /// <param name="logger">Logger used for diagnostics.</param>
    /// <param name="statePath">Path of the file that remembers the state to restore after a crash.</param>
    /// <param name="heartbeatPath">Path of the file the watchdog watches.</param>
    /// <exception cref="ArgumentNullException">Thrown when a required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when a path is empty.</exception>
    public CpuSchedulerService(
        ICpuFrequencyControl frequency,
        IThermalControl thermal,
        ICpuMetricsSource metrics,
        CpuSchedulerOptions options,
        string configPath,
        TimeProvider timeProvider,
        ILogger<CpuSchedulerService> logger,
        string statePath = DefaultStatePath,
        string heartbeatPath = DefaultHeartbeatPath)
    {
        ArgumentNullException.ThrowIfNull(frequency);
        ArgumentNullException.ThrowIfNull(thermal);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        ArgumentException.ThrowIfNullOrEmpty(statePath);
        ArgumentException.ThrowIfNullOrEmpty(heartbeatPath);

        _frequency = frequency;
        _thermal = thermal;
        _metrics = metrics;
        _options = options;
        _configPath = configPath;
        _statePath = statePath;
        _heartbeatPath = heartbeatPath;
        _timeProvider = timeProvider;
        _logger = logger;
        _startTimestamp = timeProvider.GetTimestamp();
    }

    /// <inheritdoc />
    public bool IsEnabled
    {
        get
        {
            lock (_sync)
            {
                return _enabled;
            }
        }
    }

    /// <inheritdoc />
    public CpuSchedulerStatus GetStatus()
    {
        lock (_sync)
        {
            return _status;
        }
    }

    /// <inheritdoc />
    public CpuSchedulerOptions GetOptions()
    {
        lock (_sync)
        {
            return _options;
        }
    }

    /// <inheritdoc />
    public CpuCapabilities GetCpuCapabilities()
    {
        lock (_sync)
        {
            _capabilities = ReadCapabilities();
            return _capabilities;
        }
    }

    /// <inheritdoc />
    public ThermalCapabilities GetThermalCapabilities()
    {
        lock (_sync)
        {
            _thermalCapabilities = ReadThermalCapabilities();
            return _thermalCapabilities;
        }
    }

    /// <summary>
    /// Restores the state of an earlier run when the daemon did not stop cleanly, enables the
    /// scheduler when the configuration asks for it and starts the control loop.
    /// </summary>
    /// <param name="cancellationToken">Token that stops the control loop.</param>
    /// <returns>A task that completes when the loop is running.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            RestoreAfterUncleanShutdown();

            if (_options.Enabled && !TryEnable(out var error))
            {
                _logger.LogWarning(
                    "The CPU scheduler is enabled in {Path} but could not start: {Message}",
                    _configPath,
                    error);
            }

            if (_loopCancellation is null)
            {
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _loopCancellation = cancellation;
                _loopTask = Task.Run(() => RunLoopAsync(cancellation.Token), CancellationToken.None);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops the control loop and restores the state the kernel was in before the takeover.
    /// </summary>
    /// <returns>A task that completes when the loop stopped and the state was restored.</returns>
    public async Task StopAsync()
    {
        CancellationTokenSource? cancellation;
        Task? loop;

        lock (_sync)
        {
            cancellation = _loopCancellation;
            loop = _loopTask;
            _loopCancellation = null;
            _loopTask = null;
        }

        if (cancellation is not null)
        {
            await cancellation.CancelAsync();

            if (loop is not null)
            {
                try
                {
                    await loop;
                }
                catch (OperationCanceledException)
                {
                    // Stopping is the expected way out of the loop.
                }
            }

            cancellation.Dispose();
        }

        TryDisable(out _);
    }

    /// <inheritdoc />
    public bool TryEnable(out string? error)
    {
        lock (_sync)
        {
            if (_enabled)
            {
                error = null;
                return true;
            }

            _capabilities = ReadCapabilities();

            if (!_capabilities.CanTakeOver(out var takeoverError))
            {
                error = takeoverError;
                _lastError = error;
                return false;
            }

            _thermalCapabilities = ReadThermalCapabilities();

            if (!CpuSchedulerOptionsValidator.TryNormalize(
                    _options,
                    _capabilities,
                    _thermalCapabilities,
                    out var normalized,
                    out var warnings,
                    out var validationError))
            {
                error = validationError;
                _lastError = error;
                return false;
            }

            LogWarnings(warnings);
            _options = normalized;
            _opPoints = ResolveOpPoints(normalized);

            var restorePoint = CaptureRestorePoint();

            if (!CpuSchedulerStateFile.TryWrite(_statePath, restorePoint, out var stateError))
            {
                _logger.LogWarning(
                    "Failed to write the scheduler state file {Path}: {Message}",
                    _statePath,
                    stateError);
            }

            _restorePoint = restorePoint;

            if (!_frequency.TryWriteGovernor("userspace"))
            {
                error = "the userspace governor could not be selected";
                _lastError = error;
                Restore(restorePoint);
                _restorePoint = null;
                CpuSchedulerStateFile.TryDelete(_statePath);
                return false;
            }

            _frequency.TryWriteMinimumFrequencyKHz(normalized.MinFrequencyKHz);
            _frequency.TryWriteMaximumFrequencyKHz(normalized.MaxFrequencyKHz);

            var current = _frequency.ReadCurrentFrequencyKHz();
            var initial = SnapFrequency(current > 0 ? current : normalized.MinFrequencyKHz);
            initial = Math.Clamp(initial, normalized.MinFrequencyKHz, normalized.MaxFrequencyKHz);

            if (!_frequency.TryWriteSetSpeedKHz(initial))
            {
                _logger.LogWarning("The initial frequency {Frequency} kHz could not be written.", initial);
            }

            _appliedFrequencyKHz = initial;
            _kernelThermalRaised = RaiseKernelTrips(normalized);
            _kernelThermalRestoredByEmergency = false;
            _predictor = new LoadPredictor(normalized.EwmaAlpha, normalized.TrendBeta);
            _thermalGovernor = BuildThermalGovernor(normalized);
            _thermalLimit = new ThermalLimit(int.MaxValue, int.MaxValue, false, "no-limit");
            _load.Reset();
            _engine.Reset();
            _failedCpus.Clear();
            _tickCount = 0;
            _lastThermalRead = TimeSpan.Zero;
            _measuredWorkRateKHz = 0.0;
            _predictedWorkRateKHz = 0.0;
            _lastUtilization = [];
            _targetOnlineCores = _frequency.ReadOnlineCpus().Count;
            _lastError = null;
            _lastReason = "enabled";
            _enabled = true;

            PublishStatus(normalized, initial, _frequency.ReadOnlineCpus());

            _logger.LogInformation(
                "CPU scheduler enabled: frequency {Min}-{Max} kHz, cores {Cores}-{MaxCores}, kernel thermal {Mode}.",
                normalized.MinFrequencyKHz,
                normalized.MaxFrequencyKHz,
                normalized.MinOnlineCores,
                normalized.MaxOnlineCores,
                normalized.KernelThermal);

            error = null;
            return true;
        }
    }

    /// <inheritdoc />
    public bool TryDisable(out string? error)
    {
        lock (_sync)
        {
            error = null;

            if (!_enabled)
            {
                return true;
            }

            var restorePoint = _restorePoint;
            _enabled = false;

            if (restorePoint is not null && !Restore(restorePoint))
            {
                error = "the kernel state could not be restored completely";
                _lastError = error;
            }

            _restorePoint = null;
            _kernelThermalRaised = false;
            _kernelThermalRestoredByEmergency = false;
            _predictor = null;
            _thermalGovernor = null;
            _lastReason = "disabled";
            CpuSchedulerStateFile.TryDelete(_statePath);
            TryDeleteHeartbeat();
            _status = CpuSchedulerStatus.Disabled with { UpdatedAt = _timeProvider.GetUtcNow() };

            _logger.LogInformation("CPU scheduler disabled; the kernel state was restored.");

            return error is null;
        }
    }

    /// <inheritdoc />
    public bool TryApplyOptions(CpuSchedulerOptions options, out string? error)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_sync)
        {
            _capabilities = ReadCapabilities();
            _thermalCapabilities = ReadThermalCapabilities();

            var candidate = options with { Enabled = _options.Enabled };

            if (!CpuSchedulerOptionsValidator.TryNormalize(
                    candidate,
                    _capabilities,
                    _thermalCapabilities,
                    out var normalized,
                    out var warnings,
                    out var validationError))
            {
                error = validationError;
                return false;
            }

            LogWarnings(warnings);
            _options = normalized;
            _opPoints = ResolveOpPoints(normalized);
            SaveOptions(normalized);

            if (_enabled)
            {
                ApplyRunningOptions(normalized);
            }

            error = null;
            return true;
        }
    }

    /// <summary>
    /// Enables or disables the scheduler and stores the choice in the configuration file.
    /// </summary>
    /// <param name="enabled">Whether the scheduler should drive the CPU.</param>
    /// <param name="error">Receives the reason when the state cannot be changed.</param>
    /// <returns><see langword="true"/> when the scheduler is in the requested state.</returns>
    public bool TrySetEnabled(bool enabled, out string? error)
    {
        lock (_sync)
        {
            if (enabled)
            {
                var previous = _options;
                _options = previous with { Enabled = true };

                if (!TryEnable(out error))
                {
                    _options = previous;
                    return false;
                }

                SaveOptions(_options);
                return true;
            }

            if (!TryDisable(out error))
            {
                return false;
            }

            _options = _options with { Enabled = false };
            SaveOptions(_options);
            return true;
        }
    }

    /// <inheritdoc />
    public void SetOnBattery(bool onBattery)
    {
        lock (_sync)
        {
            _onBattery = onBattery;
        }
    }

    /// <summary>
    /// Runs one control iteration.
    /// </summary>
    /// <remarks>
    /// The loop calls this method once per sample interval; the tests call it directly so that the
    /// behaviour stays deterministic.
    /// </remarks>
    public void Tick()
    {
        lock (_sync)
        {
            if (!_enabled)
            {
                return;
            }

            try
            {
                TickCore();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A control loop that dies would leave the device without thermal management, so
                // every failure is reported and the next iteration tries again.
                _lastError = exception.Message;
                _logger.LogWarning("The CPU scheduler iteration failed: {Message}", exception.Message);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Tick();

                var interval = Math.Max(50, _options.SampleIntervalMs);
                await Task.Delay(TimeSpan.FromMilliseconds(interval), _timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping is the expected way out of the loop.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The CPU scheduler loop stopped with an error.");
        }
    }

    private void TickCore()
    {
        var options = _options;
        var now = _timeProvider.GetElapsedTime(_startTimestamp);

        var currentFrequency = _frequency.ReadCurrentFrequencyKHz();

        if (currentFrequency <= 0)
        {
            currentFrequency = _appliedFrequencyKHz;
        }

        var online = _frequency.ReadOnlineCpus();

        if (online.Count == 0)
        {
            online = _capabilities.PresentCpus;
        }

        var sample = _metrics.Read();

        if (sample.Cpus is null || sample.Cpus.Count == 0)
        {
            _lastError = "the counter source returned no CPU";
            PublishStatus(options, currentFrequency, online);
            return;
        }

        var load = _load.Update(sample, online, currentFrequency);
        _tickCount++;
        _lastUtilization = load.CpuUtilization;
        _measuredWorkRateKHz = EffectiveWorkRate(load, online, currentFrequency);

        if (load.HasDelta && _predictor is not null)
        {
            _predictor.Update(_measuredWorkRateKHz);

            var horizon = Math.Max(1, (int)Math.Round(options.PredictionHorizonMs / (double)Math.Max(1, options.SampleIntervalMs)));
            _predictedWorkRateKHz = _predictor.Predict(horizon);
        }
        else
        {
            _predictedWorkRateKHz = _measuredWorkRateKHz;
        }

        UpdateThermal(options, now);

        var ladder = BuildLadder(options);
        var targetUtilization = options.TargetUtilization / 100.0;
        var idleUtilization = options.IdleUtilization / 100.0;
        var capacity = (double)Math.Max(1, currentFrequency) * Math.Max(1, online.Count);
        var measuredUtilization = _measuredWorkRateKHz / capacity;
        var spike = measuredUtilization > targetUtilization + (options.SpikeThreshold / 100.0);

        var decision = _engine.Decide(new PolicyContext(
            ladder,
            currentFrequency,
            online.Count,
            _predictedWorkRateKHz,
            _measuredWorkRateKHz,
            targetUtilization,
            idleUtilization,
            TimeSpan.FromMilliseconds(options.DownHoldMs),
            TimeSpan.FromMilliseconds(options.CoreCooldownMs),
            spike,
            now));

        _lastReason = decision.Reason;
        _targetOnlineCores = decision.OnlineCores;

        online = ApplyDecision(decision, online, currentFrequency, options);
        PublishStatus(options, currentFrequency, online);
        WriteHeartbeat();
    }

    private IReadOnlyList<int> ApplyDecision(
        PolicyDecision decision,
        IReadOnlyList<int> online,
        int currentFrequency,
        CpuSchedulerOptions options)
    {
        var desiredCores = Math.Max(1, decision.OnlineCores);
        var result = online;

        if (desiredCores != online.Count)
        {
            result = AdjustCores(online, desiredCores, options);
        }

        if (decision.FrequencyKHz > 0 && decision.FrequencyKHz != currentFrequency)
        {
            if (_frequency.TryWriteSetSpeedKHz(decision.FrequencyKHz))
            {
                _appliedFrequencyKHz = decision.FrequencyKHz;
            }
            else
            {
                _lastError = $"the frequency {decision.FrequencyKHz} kHz could not be written";
                _logger.LogWarning("The frequency {Frequency} kHz could not be written.", decision.FrequencyKHz);
            }
        }

        return result;
    }

    private IReadOnlyList<int> AdjustCores(IReadOnlyList<int> online, int desired, CpuSchedulerOptions options)
    {
        var current = new List<int>(online);

        if (desired > current.Count)
        {
            foreach (var cpu in _capabilities.PresentCpus)
            {
                if (current.Count >= desired)
                {
                    break;
                }

                if (current.Contains(cpu) || _failedCpus.Contains(cpu))
                {
                    continue;
                }

                if (_frequency.TrySetCpuOnline(cpu, true))
                {
                    current.Add(cpu);
                    current.Sort();
                }
                else
                {
                    _failedCpus.Add(cpu);
                    _logger.LogWarning("CPU {Cpu} could not be brought online.", cpu);
                }
            }
        }
        else if (desired < current.Count)
        {
            for (var index = current.Count - 1; index >= 0 && current.Count > desired; index--)
            {
                var cpu = current[index];

                if (cpu == 0 && !options.AllowCpu0Offline)
                {
                    continue;
                }

                if (_frequency.TrySetCpuOnline(cpu, false))
                {
                    current.RemoveAt(index);
                }
                else
                {
                    _failedCpus.Add(cpu);
                    _logger.LogWarning("CPU {Cpu} could not be taken offline.", cpu);
                }
            }
        }

        return current;
    }

    private double EffectiveWorkRate(CpuLoadSnapshot load, IReadOnlyList<int> online, int currentFrequencyKHz)
    {
        var workRate = load.WorkRateKHz;

        if (!load.HasDelta || online.Count == 0)
        {
            return workRate;
        }

        var saturated = false;

        foreach (var utilization in load.CpuUtilization)
        {
            if (utilization >= SaturationThreshold)
            {
                saturated = true;
                break;
            }
        }

        if (!saturated || load.RunningProcesses <= online.Count)
        {
            return workRate;
        }

        // Cores that are pegged hide the work of the processes that wait for a core, so the
        // demand is raised to the number of runnable processes the device could serve.
        var queuedCores = Math.Min(load.RunningProcesses, Math.Max(1, _capabilities.PresentCpus.Count));
        return Math.Max(workRate, (double)queuedCores * currentFrequencyKHz);
    }

    private IReadOnlyList<PolicyCandidate> BuildLadder(CpuSchedulerOptions options)
    {
        var candidates = EfficiencyModel.SelectCandidateFrequencies(
            _opPoints,
            options.MinFrequencyKHz,
            options.MaxFrequencyKHz,
            options.SkipInefficientFrequencies);

        if (candidates.Count == 0)
        {
            var fallback = options.MinFrequencyKHz > 0 ? options.MinFrequencyKHz : _capabilities.MinimumFrequencyKHz;
            candidates = [fallback > 0 ? fallback : 1];
        }

        var frequencyCap = Math.Min(options.MaxFrequencyKHz, _thermalLimit.MaxFrequencyKHz);

        if (_onBattery && options.OnBatteryMaxFrequencyKHz > 0)
        {
            frequencyCap = Math.Min(frequencyCap, options.OnBatteryMaxFrequencyKHz);
        }

        if (frequencyCap <= 0)
        {
            frequencyCap = candidates[^1];
        }

        var effective = new List<int>();

        foreach (var frequency in candidates)
        {
            if (frequency <= frequencyCap)
            {
                effective.Add(frequency);
            }
        }

        if (effective.Count == 0)
        {
            effective.Add(candidates[0]);
        }

        var knee = EfficiencyModel.ComputeSweetSpot(_opPoints);
        var kneeFrequency = effective[0];

        foreach (var frequency in effective)
        {
            if (frequency <= knee)
            {
                kneeFrequency = frequency;
            }
        }

        var presentCores = Math.Max(1, _capabilities.PresentCpus.Count);
        var coresCap = Math.Clamp(Math.Min(options.MaxOnlineCores, _thermalLimit.MaxOnlineCores), 1, presentCores);
        var coresFloor = Math.Clamp(Math.Min(options.MinOnlineCores, coresCap), 1, coresCap);

        var ladder = new List<PolicyCandidate>();

        foreach (var frequency in effective)
        {
            if (frequency <= kneeFrequency)
            {
                ladder.Add(new PolicyCandidate(frequency, coresFloor));
            }
        }

        for (var cores = coresFloor + 1; cores <= coresCap; cores++)
        {
            ladder.Add(new PolicyCandidate(kneeFrequency, cores));
        }

        foreach (var frequency in effective)
        {
            if (frequency > kneeFrequency)
            {
                ladder.Add(new PolicyCandidate(frequency, coresCap));
            }
        }

        var result = new List<PolicyCandidate>();

        foreach (var candidate in ladder)
        {
            if (result.Count == 0 || result[^1] != candidate)
            {
                result.Add(candidate);
            }
        }

        return result;
    }

    private void UpdateThermal(CpuSchedulerOptions options, TimeSpan now)
    {
        if (!options.ThermalEnabled)
        {
            _thermalLimit = new ThermalLimit(int.MaxValue, int.MaxValue, false, "disabled");
            return;
        }

        if (now - _lastThermalRead < TimeSpan.FromMilliseconds(options.ThermalIntervalMs))
        {
            return;
        }

        _lastThermalRead = now;

        var zones = ParseZones(options.ThermalZones);
        var temperature = int.MinValue;

        foreach (var reading in _thermal.ReadTemperatures())
        {
            if (zones.Contains(reading.Type) && reading.TemperatureCelsius > temperature)
            {
                temperature = reading.TemperatureCelsius;
            }
        }

        if (temperature == int.MinValue || _thermalGovernor is null)
        {
            _thermalLimit = new ThermalLimit(int.MaxValue, int.MaxValue, false, "no-reading");
            return;
        }

        _temperatureCelsius = temperature;
        _thermalLimit = _thermalGovernor.Evaluate(temperature);

        if (_thermalLimit.Emergency && _kernelThermalRaised)
        {
            _logger.LogError(
                "Thermal emergency at {Temperature} C; the kernel thermal trips are restored.",
                temperature);

            RestoreTrips();
            _kernelThermalRaised = false;
            _kernelThermalRestoredByEmergency = true;
            return;
        }

        if (_kernelThermalRestoredByEmergency &&
            temperature <= options.ThermalEmergencyCelsius - options.ThermalHysteresisCelsius)
        {
            _kernelThermalRaised = RaiseKernelTrips(options);
            _kernelThermalRestoredByEmergency = false;

            _logger.LogInformation(
                "The temperature fell to {Temperature} C; the scheduler owns the throttling again.",
                temperature);
        }
    }

    private CpuSchedulerRestorePoint CaptureRestorePoint()
    {
        var trips = new List<ThermalTripRestore>();

        foreach (var zone in ParseZones(_options.ThermalZones))
        {
            foreach (var trip in _thermal.ReadTrips(zone))
            {
                if (trip.Writable && !string.Equals(trip.Type, "critical", StringComparison.Ordinal))
                {
                    trips.Add(new ThermalTripRestore(zone, trip.Index, trip.TemperatureCelsius));
                }
            }
        }

        return new CpuSchedulerRestorePoint(
            _frequency.ReadGovernor() ?? string.Empty,
            _frequency.ReadMinimumFrequencyKHz(),
            _frequency.ReadMaximumFrequencyKHz(),
            _frequency.ReadOnlineCpus(),
            trips);
    }

    private bool RaiseKernelTrips(CpuSchedulerOptions options)
    {
        if (options.KernelThermal != KernelThermalMode.Raise || !options.ThermalEnabled)
        {
            return false;
        }

        var failed = 0;

        foreach (var zone in ParseZones(options.ThermalZones))
        {
            foreach (var trip in _thermal.ReadTrips(zone))
            {
                if (!trip.Writable ||
                    string.Equals(trip.Type, "critical", StringComparison.Ordinal) ||
                    trip.TemperatureCelsius >= options.KernelPassiveTripCelsius)
                {
                    continue;
                }

                if (_thermal.TryWriteTripTemperatureCelsius(zone, trip.Index, options.KernelPassiveTripCelsius))
                {
                    _logger.LogInformation(
                        "Raised the {Type} trip {Index} of thermal zone {Zone} from {Old} C to {New} C.",
                        trip.Type,
                        trip.Index,
                        zone,
                        trip.TemperatureCelsius,
                        options.KernelPassiveTripCelsius);
                }
                else
                {
                    failed++;
                    _logger.LogWarning(
                        "The {Type} trip {Index} of thermal zone {Zone} could not be raised; the kernel keeps throttling.",
                        trip.Type,
                        trip.Index,
                        zone);
                }
            }
        }

        return failed == 0;
    }

    private void RestoreTrips()
    {
        if (_restorePoint is null)
        {
            return;
        }

        foreach (var trip in _restorePoint.Trips)
        {
            _thermal.TryWriteTripTemperatureCelsius(trip.ZoneType, trip.Index, trip.TemperatureCelsius);
        }
    }

    private bool Restore(CpuSchedulerRestorePoint point)
    {
        var restored = true;

        foreach (var trip in point.Trips)
        {
            if (!_thermal.TryWriteTripTemperatureCelsius(trip.ZoneType, trip.Index, trip.TemperatureCelsius))
            {
                restored = false;
            }
        }

        if (!string.IsNullOrEmpty(point.Governor) && !_frequency.TryWriteGovernor(point.Governor))
        {
            restored = false;
        }

        if (point.MinimumFrequencyKHz > 0 && !_frequency.TryWriteMinimumFrequencyKHz(point.MinimumFrequencyKHz))
        {
            restored = false;
        }

        if (point.MaximumFrequencyKHz > 0 && !_frequency.TryWriteMaximumFrequencyKHz(point.MaximumFrequencyKHz))
        {
            restored = false;
        }

        var online = new HashSet<int>(point.OnlineCpus);

        foreach (var cpu in _frequency.ReadPresentCpus())
        {
            if (!_frequency.TrySetCpuOnline(cpu, online.Contains(cpu)))
            {
                restored = false;
            }
        }

        return restored;
    }

    private void RestoreAfterUncleanShutdown()
    {
        var point = CpuSchedulerStateFile.TryRead(_statePath);

        if (point is null)
        {
            return;
        }

        _logger.LogWarning(
            "Found the scheduler state file {Path}; restoring the kernel state of the previous run.",
            _statePath);

        Restore(point);
        CpuSchedulerStateFile.TryDelete(_statePath);
        TryDeleteHeartbeat();
    }

    private void ApplyRunningOptions(CpuSchedulerOptions options)
    {
        _frequency.TryWriteMinimumFrequencyKHz(options.MinFrequencyKHz);
        _frequency.TryWriteMaximumFrequencyKHz(options.MaxFrequencyKHz);

        var current = _frequency.ReadCurrentFrequencyKHz();
        var clamped = Math.Clamp(
            current > 0 ? current : _appliedFrequencyKHz,
            options.MinFrequencyKHz,
            options.MaxFrequencyKHz);

        if (clamped != current && _frequency.TryWriteSetSpeedKHz(clamped))
        {
            _appliedFrequencyKHz = clamped;
        }

        _predictor = new LoadPredictor(options.EwmaAlpha, options.TrendBeta);
        _thermalGovernor = BuildThermalGovernor(options);
        _engine.Reset();
        SyncKernelThermal(options);
    }

    private void SyncKernelThermal(CpuSchedulerOptions options)
    {
        if (options.KernelThermal == KernelThermalMode.Raise && options.ThermalEnabled)
        {
            if (!_kernelThermalRaised)
            {
                _kernelThermalRaised = RaiseKernelTrips(options);
            }

            return;
        }

        if (_kernelThermalRaised)
        {
            RestoreTrips();
            _kernelThermalRaised = false;
        }
    }

    private ThermalGovernor BuildThermalGovernor(CpuSchedulerOptions options)
    {
        var presentCores = Math.Max(1, _capabilities.PresentCpus.Count);
        var maxCores = Math.Clamp(options.MaxOnlineCores, 1, presentCores);

        if (!options.ThermalEnabled)
        {
            return new ThermalGovernor(
                null,
                null,
                options.ThermalHysteresisCelsius,
                options.ThermalEmergencyCelsius,
                options.MinFrequencyKHz,
                options.MaxFrequencyKHz,
                maxCores);
        }

        if (!ThermalCurve.TryParse(
                options.ThermalCurve,
                options.MinFrequencyKHz,
                options.MaxFrequencyKHz,
                SnapFrequency,
                out var frequencyCurve,
                out var curveError))
        {
            _logger.LogWarning("The thermal frequency curve is ignored: {Message}", curveError);
        }

        ThermalCurve.TryParse(options.ThermalCoreCurve, 1, maxCores, null, out var coreCurve, out _);

        return new ThermalGovernor(
            frequencyCurve,
            coreCurve,
            options.ThermalHysteresisCelsius,
            options.ThermalEmergencyCelsius,
            options.MinFrequencyKHz,
            options.MaxFrequencyKHz,
            maxCores);
    }

    private void PublishStatus(CpuSchedulerOptions options, int currentFrequencyKHz, IReadOnlyList<int> online)
    {
        var utilization = new List<double>(_lastUtilization.Count);

        foreach (var value in _lastUtilization)
        {
            utilization.Add(Math.Round(value * 100.0, 1));
        }

        _status = new CpuSchedulerStatus(
            _enabled,
            _frequency.ReadGovernor() ?? string.Empty,
            options.KernelThermal,
            _kernelThermalRaised,
            currentFrequencyKHz,
            _appliedFrequencyKHz,
            options.MinFrequencyKHz,
            options.MaxFrequencyKHz,
            EfficiencyModel.ComputeSweetSpot(_opPoints),
            online,
            _targetOnlineCores,
            utilization,
            _measuredWorkRateKHz,
            _predictedWorkRateKHz,
            _temperatureCelsius,
            _thermalLimit.MaxFrequencyKHz == int.MaxValue ? 0 : _thermalLimit.MaxFrequencyKHz,
            _thermalLimit.MaxOnlineCores == int.MaxValue ? 0 : _thermalLimit.MaxOnlineCores,
            _thermalLimit.Emergency,
            _lastReason,
            _lastError,
            _tickCount,
            _timeProvider.GetUtcNow());
    }

    private CpuCapabilities ReadCapabilities()
    {
        try
        {
            return _frequency.ReadCapabilities();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The CPU capabilities could not be read: {Message}", exception.Message);
            return CpuCapabilities.Empty;
        }
    }

    private ThermalCapabilities ReadThermalCapabilities()
    {
        try
        {
            return _thermal.ReadCapabilities(FirstZone(_options.ThermalZones));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The thermal capabilities could not be read: {Message}", exception.Message);
            return ThermalCapabilities.Empty;
        }
    }

    private IReadOnlyList<OpPoint> ResolveOpPoints(CpuSchedulerOptions options)
    {
        if (EfficiencyModel.TryParseVoltageTable(options.VoltageTableMicrovolts, out var voltages, out var error) &&
            voltages.Count > 0)
        {
            return EfficiencyModel.ApplyVoltages(_capabilities.OpPoints, voltages);
        }

        if (!string.IsNullOrWhiteSpace(options.VoltageTableMicrovolts))
        {
            _logger.LogWarning("The voltage table is ignored: {Message}", error);
        }

        return _capabilities.OpPoints;
    }

    private int SnapFrequency(int frequencyKHz)
    {
        var best = 0;

        foreach (var point in _opPoints)
        {
            if (point.FrequencyKHz <= frequencyKHz && point.FrequencyKHz > best)
            {
                best = point.FrequencyKHz;
            }
        }

        if (best == 0 && _opPoints.Count > 0)
        {
            best = _opPoints[0].FrequencyKHz;
        }

        return best == 0 ? frequencyKHz : best;
    }

    private void SaveOptions(CpuSchedulerOptions options)
    {
        if (!CpuSchedulerConfig.TrySave(_configPath, options, out var error))
        {
            _logger.LogWarning(
                "Failed to save the scheduler configuration to {Path}: {Message}",
                _configPath,
                error);
        }
    }

    private void LogWarnings(IReadOnlyList<string> warnings)
    {
        foreach (var warning in warnings)
        {
            _logger.LogWarning("CPU scheduler option adjusted: {Warning}", warning);
        }
    }

    private void WriteHeartbeat()
    {
        try
        {
            File.WriteAllText(
                _heartbeatPath,
                _timeProvider.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("The scheduler heartbeat could not be written: {Message}", exception.Message);
        }
    }

    private void TryDeleteHeartbeat()
    {
        try
        {
            if (File.Exists(_heartbeatPath))
            {
                File.Delete(_heartbeatPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale heartbeat only makes the watchdog restore the state once more.
        }
    }

    private static HashSet<string> ParseZones(string? text)
    {
        var zones = new HashSet<string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(text))
        {
            return zones;
        }

        foreach (var zone in text.Split([';', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            zones.Add(zone);
        }

        return zones;
    }

    private static string FirstZone(string? text)
    {
        foreach (var zone in ParseZones(text))
        {
            return zone;
        }

        return string.Empty;
    }
}
