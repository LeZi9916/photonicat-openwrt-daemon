using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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

    /// <summary>Window utilization required to corroborate a runnable surplus.</summary>
    private const double SaturationThreshold = 0.95;

    /// <summary>Window utilization at which one online core can benefit from spare capacity.</summary>
    private const double HotCoreThreshold = 0.90;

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

    /// <summary>Recent contiguous load observations for decisions that need confirmation.</summary>
    private readonly CpuLoadWindow _loadWindow = new();

    /// <summary>The frequency and topology bounds associated with the load observations.</summary>
    private (int MinFrequency, int MaxFrequency, int MinCores, int MaxCores, bool Emergency)? _loadWindowLimits;

    private readonly CpuPolicyEngine _engine = new();
    private static readonly TimeSpan s_writeRetryInterval = TimeSpan.FromSeconds(1);
    private const int MaxFrequencyWriteFailures = 3;

    private readonly Dictionary<(int Cpu, bool Online), TimeSpan> _coreWriteRetries = [];
    private IReadOnlyList<int> _observedCpus = [];
    private TimeSpan? _lastLoadSample;
    private TimeSpan _nextHeartbeat;
    private TimeSpan _lastHeartbeat;
    private TimeSpan _nextFrequencyWrite;
    private int _frequencyWriteFailures;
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
    private bool _temperatureAvailable;
    private long _tickCount;
    private TimeSpan _lastThermalRead;
    private int _targetFrequencyKHz;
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
            if (!_enabled && !_options.Enabled)
            {
                RestoreAfterUncleanShutdown();
            }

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

            if (!RestoreAfterUncleanShutdown())
            {
                error = "the previous CPU scheduler state could not be restored";
                _lastError = error;
                return false;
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

            if (string.IsNullOrEmpty(restorePoint.Governor) || restorePoint.OnlineCpus.Count == 0 ||
                restorePoint.MinimumFrequencyKHz <= 0 || restorePoint.MaximumFrequencyKHz <= 0)
            {
                error = "the current CPU state could not be captured";
                _lastError = error;
                return false;
            }

            if (!WriteHeartbeat())
            {
                error = "the initial CPU scheduler heartbeat could not be written";
                _lastError = error;
                return false;
            }

            if (!CpuSchedulerStateFile.TryWrite(_statePath, restorePoint, out var stateError))
            {
                TryDeleteHeartbeat();
                error = $"the CPU scheduler restore point could not be written: {stateError}";
                _lastError = error;
                return false;
            }

            _restorePoint = restorePoint;

            if (!_frequency.TryWriteGovernor("userspace") || !OwnsGovernor())
            {
                error = "the userspace governor could not be selected";
                StopControl("takeover-failed", error);
                return false;
            }

            var current = _frequency.ReadCurrentFrequencyKHz();
            var initial = SnapFrequency(current > 0 ? current : normalized.MinFrequencyKHz);
            initial = Math.Clamp(initial, normalized.MinFrequencyKHz, normalized.MaxFrequencyKHz);

            if (!WriteFrequencyLimits(normalized.MinFrequencyKHz, normalized.MaxFrequencyKHz) ||
                !_frequency.TryWriteSetSpeedKHz(initial) || !OwnsGovernor())
            {
                error = $"the initial frequency {initial} kHz could not be applied";
                StopControl("takeover-failed", error);
                return false;
            }

            _targetFrequencyKHz = initial;
            _kernelThermalRaised = false;
            _kernelThermalRestoredByEmergency = false;
            _temperatureAvailable = false;
            _predictor = new LoadPredictor(normalized.EwmaAlpha, normalized.TrendBeta);
            _thermalGovernor = BuildThermalGovernor(normalized);
            _thermalLimit = new ThermalLimit(int.MaxValue, int.MaxValue, false, "no-limit");
            var now = _timeProvider.GetElapsedTime(_startTimestamp);
            _lastThermalRead = now - TimeSpan.FromMilliseconds(normalized.ThermalIntervalMs);
            UpdateThermal(normalized, now);

            if (_temperatureAvailable && !_thermalLimit.Emergency)
            {
                _kernelThermalRaised = RaiseKernelTrips(normalized);
            }

            _load.Reset();
            _loadWindow.Reset();
            _loadWindowLimits = null;
            _engine.Reset();
            _coreWriteRetries.Clear();
            _observedCpus = _frequency.ReadOnlineCpus();
            _lastLoadSample = null;
            _nextHeartbeat = now + TimeSpan.FromSeconds(1);
            _lastHeartbeat = now;
            _nextFrequencyWrite = TimeSpan.Zero;
            _frequencyWriteFailures = 0;
            _tickCount = 0;
            _measuredWorkRateKHz = 0.0;
            _predictedWorkRateKHz = 0.0;
            _lastUtilization = [];
            _targetOnlineCores = _observedCpus.Count;
            _lastError = null;
            _lastReason = "enabled";
            _enabled = true;

            PublishStatus(normalized, _frequency.ReadCurrentFrequencyKHz(), _observedCpus);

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

            if (!_enabled && _restorePoint is null)
            {
                return true;
            }

            if (!StopControl("disabled", null))
            {
                error = _lastError;
                return false;
            }

            _logger.LogInformation("CPU scheduler disabled; the kernel state was restored.");
            return true;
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
            var previous = _options;
            _options = normalized;
            _opPoints = ResolveOpPoints(normalized);
            SaveOptions(normalized);

            if (_enabled)
            {
                ApplyRunningOptions(previous, normalized);
                if (!_enabled)
                {
                    error = _lastError;
                    return false;
                }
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
                _lastLoadSample = null;
                _load.Reset();
                _loadWindow.Reset();
                _predictor?.Reset();
                _engine.ResetPending();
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
        var governor = _frequency.ReadGovernor();

        if (governor != "userspace" || !File.Exists(_statePath))
        {
            var reason = governor != "userspace"
                ? "the userspace CPU governor is no longer active"
                : "the CPU scheduler restore point is missing";
            StopControl("control-lost", reason, governor is not (null or "userspace"));
            return;
        }

        _lastError = null;
        var currentFrequency = _frequency.ReadCurrentFrequencyKHz();
        var online = _frequency.ReadOnlineCpus();
        ObserveCpus(online, now);
        UpdateThermal(options, now);

        if (options.ThermalEnabled && !_temperatureAvailable)
        {
            _lastError = "the CPU scheduler has no temperature reading";
        }

        var (ladder, frequencies, knee, minCores, maxCores) = BuildLadder(options);
        var limits = (frequencies[0], frequencies[^1], minCores, maxCores, _thermalLimit.Emergency);
        var limitsChanged = _loadWindowLimits != limits;
        _loadWindowLimits = limits;

        var previousSample = _lastLoadSample;
        var load = SampleLoad(online, currentFrequency, options, now);
        var metricsValid = load is { HasDelta: true } && (!options.ThermalEnabled || _temperatureAvailable);
        var window = default(CpuLoadWindowSnapshot);

        if (!metricsValid || limitsChanged || previousSample is not { } previous || now <= previous)
        {
            _loadWindow.Reset();
            _predictor?.Reset();
        }
        else
        {
            window = _loadWindow.Observe(load!, currentFrequency, now - previous);
        }

        var work = load?.WorkRateKHz ?? 0.0;
        _lastUtilization = load?.CpuUtilization ?? [];
        _measuredWorkRateKHz = work;
        _predictedWorkRateKHz = work;

        if (metricsValid && _predictor is not null)
        {
            _predictor.Update(work);
            var horizon = Math.Max(1, (int)Math.Round(options.PredictionHorizonMs / (double)options.SampleIntervalMs));
            _predictedWorkRateKHz = _predictor.Predict(horizon);
        }

        var targetUtilization = options.TargetUtilization / 100.0;
        var queued = window.IsReady && window.HasPersistentQueue &&
            window.HottestUtilization >= SaturationThreshold && window.AverageUtilization >= targetUtilization;
        var spikeThreshold = Math.Min(100, options.TargetUtilization + options.SpikeThreshold) / 100.0;
        var spike = window.IsReady && window.HottestUtilization >= spikeThreshold;
        var hottestWork = window.IsReady
            ? window.HottestWorkRateKHz
            : _lastUtilization.DefaultIfEmpty().Max() * currentFrequency;
        var decision = _engine.Decide(new PolicyContext(
            ladder,
            currentFrequency,
            online.Count,
            _predictedWorkRateKHz,
            work,
            targetUtilization,
            options.IdleUtilization / 100.0,
            TimeSpan.FromMilliseconds(options.DownHoldMs),
            TimeSpan.FromMilliseconds(options.CoreCooldownMs),
            spike,
            now)
        {
            AllowedFrequenciesKHz = frequencies,
            MinFrequencyKHz = frequencies[0],
            MaxFrequencyKHz = frequencies[^1],
            KneeFrequencyKHz = knee,
            MinOnlineCores = minCores,
            MaxOnlineCores = maxCores,
            ThermalEmergency = _thermalLimit.Emergency,
            MetricsValid = metricsValid,
            LoadWindowReady = window.IsReady,
            WindowWorkRateKHz = window.IsReady ? window.WorkRateKHz : null,
            HottestWorkRateKHz = hottestWork,
            HotCore = window.IsReady && window.HottestUtilization >= HotCoreThreshold,
            SaturatedAndQueued = queued,
            CoreUpHold = TimeSpan.FromMilliseconds(options.CoreUpHoldMs),
            CoreDownHold = TimeSpan.FromMilliseconds(options.CoreDownHoldMs),
        });

        _tickCount++;
        _lastReason = decision.Reason;
        _targetOnlineCores = decision.OnlineCores;
        _targetFrequencyKHz = decision.FrequencyKHz;
        online = ApplyDecision(decision, online, currentFrequency, options, now);

        if (_enabled)
        {
            if (now >= _nextHeartbeat)
            {
                _nextHeartbeat = now + TimeSpan.FromSeconds(1);

                if (WriteHeartbeat())
                {
                    _lastHeartbeat = now;
                }
                else if (now - _lastHeartbeat >= TimeSpan.FromSeconds(5))
                {
                    StopControl("control-lost", "the CPU scheduler heartbeat could not be refreshed for five seconds");
                    return;
                }
                else
                {
                    _lastError ??= "the CPU scheduler heartbeat could not be refreshed";
                }
            }

            PublishStatus(options, _frequency.ReadCurrentFrequencyKHz(), online);
        }
    }

    /// <summary>Applies frequency and topology requests and returns the observed online CPUs.</summary>
    private IReadOnlyList<int> ApplyDecision(
        PolicyDecision decision,
        IReadOnlyList<int> online,
        int currentFrequency,
        CpuSchedulerOptions options,
        TimeSpan now)
    {
        if (decision.FrequencyKHz > 0 && decision.FrequencyKHz != currentFrequency)
        {
            if (now >= _nextFrequencyWrite)
            {
                if (_frequency.TryWriteSetSpeedKHz(decision.FrequencyKHz))
                {
                    _frequencyWriteFailures = 0;
                    _nextFrequencyWrite = TimeSpan.Zero;
                }
                else
                {
                    _frequencyWriteFailures++;
                    _nextFrequencyWrite = now + s_writeRetryInterval;
                    _logger.LogWarning("The frequency {Frequency} kHz could not be written.", decision.FrequencyKHz);
                }
            }

            if (_frequencyWriteFailures > 0)
            {
                _lastError = $"the frequency {decision.FrequencyKHz} kHz could not be applied";
            }

            if (_frequencyWriteFailures >= MaxFrequencyWriteFailures)
            {
                StopControl("control-lost", _lastError);
                return online;
            }
        }
        else if (currentFrequency > 0)
        {
            _frequencyWriteFailures = 0;
            _nextFrequencyWrite = TimeSpan.Zero;
        }

        var desiredCores = decision.OnlineCores;

        if (online.Count == 0 || desiredCores <= 0 || desiredCores == online.Count)
        {
            return online;
        }

        var coreCap = Math.Min(options.MaxOnlineCores, _thermalLimit.MaxOnlineCores);

        if (desiredCores < online.Count && online.Count <= coreCap && _frequencyWriteFailures > 0)
        {
            return online;
        }

        AdjustCores(online, desiredCores, options.AllowCpu0Offline, now);
        var observed = _frequency.ReadOnlineCpus();

        if (observed.Count == 0)
        {
            _lastError = "the CPU online state could not be read after a core request";
        }
        else if (!online.SequenceEqual(observed))
        {
            _logger.LogInformation(
                "CPU online cores changed from {Previous} to {Current} for {Reason} (target {Target}).",
                string.Join(',', online), string.Join(',', observed), decision.Reason, desiredCores);
        }

        ObserveCpus(observed, _timeProvider.GetElapsedTime(_startTimestamp));
        return observed;
    }

    /// <summary>Requests any needed core changes in the device's normal index order.</summary>
    private void AdjustCores(IReadOnlyList<int> online, int desired, bool allowCpu0Offline, TimeSpan now)
    {
        var count = online.Count;

        if (desired > count)
        {
            foreach (var cpu in _capabilities.PresentCpus)
            {
                if (count == desired)
                {
                    break;
                }

                if (!online.Contains(cpu) && TryChangeCore(cpu, true, now))
                {
                    count++;
                }
            }

            return;
        }

        for (var index = online.Count - 1; index >= 0 && count > desired; index--)
        {
            var cpu = online[index];

            if ((cpu != 0 || allowCpu0Offline) && TryChangeCore(cpu, false, now))
            {
                count--;
            }
        }
    }

    /// <summary>Requests one core change, with independent failure backoff for each core and direction.</summary>
    private bool TryChangeCore(int cpu, bool online, TimeSpan now)
    {
        var key = (cpu, online);

        if (_coreWriteRetries.TryGetValue(key, out var retryAt) && now < retryAt)
        {
            return false;
        }

        _coreWriteRetries[key] = now + s_writeRetryInterval;

        if (_frequency.TrySetCpuOnline(cpu, online))
        {
            return true;
        }

        _lastError = $"CPU {cpu} could not be brought {(online ? "online" : "offline")}";
        _logger.LogWarning("CPU {Cpu} could not be brought {State}.", cpu, online ? "online" : "offline");
        return false;
    }

    /// <summary>Starts cooldown and discards pre-change CPU metrics when an online mask changes.</summary>
    private void ObserveCpus(IReadOnlyList<int> online, TimeSpan now)
    {
        if (online.Count == 0)
        {
            return;
        }

        if (_coreWriteRetries.Count > 0)
        {
            foreach (var cpu in _capabilities.PresentCpus)
            {
                _coreWriteRetries.Remove((cpu, online.Contains(cpu)));
            }
        }

        if (_observedCpus.SequenceEqual(online))
        {
            return;
        }

        _observedCpus = online;
        _lastUtilization = [];
        _lastLoadSample = null;
        _load.Reset();
        _loadWindow.Reset();
        _predictor?.Reset();
        _engine.ObserveCoreChange(now);
    }

    /// <summary>Reads CPU counters and invalidates decisions that lack a continuous observation.</summary>
    private CpuLoadSnapshot? SampleLoad(
        IReadOnlyList<int> online, int frequency, CpuSchedulerOptions options, TimeSpan now)
    {
        if (online.Count == 0 || frequency <= 0)
        {
            _lastError = "the online CPUs or CPU frequency could not be read";
            _lastLoadSample = null;
            _load.Reset();
            _predictor?.Reset();
            return null;
        }

        if (_lastLoadSample is { } previous && now - previous > TimeSpan.FromMilliseconds(options.SampleIntervalMs * 2))
        {
            _load.Reset();
        }

        CpuMetricsSample sample;

        try
        {
            sample = _metrics.Read();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _lastError = $"the CPU counters could not be read: {exception.Message}";
            sample = default;
        }

        if (sample.Cpus is null || sample.Cpus.Count == 0)
        {
            _lastError ??= "the counter source returned no CPU";
            _lastLoadSample = null;
            _load.Reset();
            _predictor?.Reset();
            return null;
        }

        _lastLoadSample = now;
        var load = _load.Update(sample, online, frequency);

        if (!load.HasDelta)
        {
            _predictor?.Reset();
        }

        return load;
    }

    /// <summary>Resolves operating points and the independent frequency and core bounds.</summary>
    private (IReadOnlyList<PolicyCandidate> Ladder, IReadOnlyList<int> Frequencies, int Knee, int MinCores, int MaxCores)
        BuildLadder(CpuSchedulerOptions options)
    {
        var frequencyCap = Math.Min(options.MaxFrequencyKHz, _thermalLimit.MaxFrequencyKHz);

        if (_onBattery && options.OnBatteryMaxFrequencyKHz > 0)
        {
            frequencyCap = Math.Max(options.MinFrequencyKHz, Math.Min(frequencyCap, options.OnBatteryMaxFrequencyKHz));
        }

        var effective = EfficiencyModel.SelectCandidateFrequencies(
            _opPoints, options.MinFrequencyKHz, frequencyCap, options.SkipInefficientFrequencies);

        if (effective.Count == 0)
        {
            var fallback = _capabilities.MinimumFrequencyKHz;

            foreach (var frequency in _capabilities.AvailableFrequenciesKHz)
            {
                if (frequency <= frequencyCap)
                {
                    fallback = Math.Max(fallback, frequency);
                }
            }

            effective = [Math.Max(1, fallback)];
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

        return (result, effective, kneeFrequency, coresFloor, coresCap);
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

        _temperatureAvailable = temperature != int.MinValue && _thermalGovernor is not null;

        if (!_temperatureAvailable)
        {
            SuspendKernelTrips();
            return;
        }

        _temperatureCelsius = temperature;
        _thermalLimit = _thermalGovernor!.Evaluate(temperature);

        if (_thermalLimit.Emergency)
        {
            if (!_kernelThermalRestoredByEmergency)
            {
                _logger.LogError("CPU thermal emergency at {Temperature} C.", temperature);
            }

            SuspendKernelTrips();
            return;
        }

        if (_kernelThermalRestoredByEmergency &&
            temperature <= options.ThermalEmergencyCelsius - options.ThermalHysteresisCelsius)
        {
            SuspendKernelTrips();

            if (!_kernelThermalRaised)
            {
                _kernelThermalRestoredByEmergency = false;
                _kernelThermalRaised = RaiseKernelTrips(options);
            }
        }
    }

    private CpuSchedulerRestorePoint CaptureRestorePoint()
    {
        return new CpuSchedulerRestorePoint(
            _frequency.ReadGovernor() ?? string.Empty,
            _frequency.ReadMinimumFrequencyKHz(),
            _frequency.ReadMaximumFrequencyKHz(),
            _frequency.ReadOnlineCpus(),
            CaptureThermalTrips(_options.ThermalZones));
    }

    /// <summary>Captures the writable thermal thresholds before they can be changed.</summary>
    private IReadOnlyList<ThermalTripRestore> CaptureThermalTrips(string thermalZones)
    {
        var trips = new List<ThermalTripRestore>();

        foreach (var zone in ParseZones(thermalZones))
        {
            foreach (var trip in _thermal.ReadTrips(zone))
            {
                if (trip.Writable && !string.Equals(trip.Type, "critical", StringComparison.Ordinal))
                {
                    trips.Add(new ThermalTripRestore(zone, trip.Index, trip.TemperatureCelsius));
                }
            }
        }

        return trips;
    }

    private bool RaiseKernelTrips(CpuSchedulerOptions options)
    {
        if (_restorePoint is not { } point || options.KernelThermal != KernelThermalMode.Raise || !options.ThermalEnabled)
        {
            return false;
        }

        var failed = 0;
        var changed = 0;

        foreach (var zone in ParseZones(options.ThermalZones))
        {
            foreach (var trip in _thermal.ReadTrips(zone))
            {
                if (!trip.Writable ||
                    string.Equals(trip.Type, "critical", StringComparison.Ordinal) ||
                    trip.TemperatureCelsius >= options.KernelPassiveTripCelsius ||
                    !point.Trips.Any(saved => saved.ZoneType == zone && saved.Index == trip.Index))
                {
                    continue;
                }

                if (_thermal.TryWriteTripTemperatureCelsius(zone, trip.Index, options.KernelPassiveTripCelsius) &&
                    ThermalTripMatches(new ThermalTripRestore(zone, trip.Index, options.KernelPassiveTripCelsius)))
                {
                    changed++;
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

        if (failed != 0)
        {
            _kernelThermalRestoredByEmergency = !RestoreTrips(point.Trips);
            return _kernelThermalRestoredByEmergency;
        }

        return changed > 0;
    }

    /// <summary>Hands thermal throttling back to the kernel and retains any incomplete recovery.</summary>
    private void SuspendKernelTrips()
    {
        _kernelThermalRestoredByEmergency = true;

        if (_kernelThermalRaised)
        {
            _kernelThermalRaised = !RestoreTrips(_restorePoint?.Trips ?? []);
        }
    }

    /// <summary>Restores thermal thresholds whose observed value differs from the saved value.</summary>
    private bool RestoreTrips(IReadOnlyList<ThermalTripRestore> trips)
    {
        var restored = true;

        foreach (var trip in trips)
        {
            if (!ThermalTripMatches(trip))
            {
                restored &= _thermal.TryWriteTripTemperatureCelsius(trip.ZoneType, trip.Index, trip.TemperatureCelsius) &&
                    ThermalTripMatches(trip);
            }
        }

        return restored;
    }

    /// <summary>Checks the current value of a thermal threshold against an expected value.</summary>
    private bool ThermalTripMatches(ThermalTripRestore trip) => _thermal.ReadTrips(trip.ZoneType).Any(current =>
        current.Index == trip.Index && current.TemperatureCelsius == trip.TemperatureCelsius);

    /// <summary>Restores changed settings, leaving an incomplete restore point available for retry.</summary>
    private bool Restore(CpuSchedulerRestorePoint point)
    {
        var restored = RestoreTrips(point.Trips);

        if (point.Governor.Length > 0 && _frequency.ReadGovernor() != point.Governor)
        {
            restored &= _frequency.TryWriteGovernor(point.Governor);
        }

        restored &= WriteFrequencyLimits(point.MinimumFrequencyKHz, point.MaximumFrequencyKHz);
        var online = _frequency.ReadOnlineCpus();

        if (online.Count == 0 || point.OnlineCpus.Count == 0)
        {
            return false;
        }

        foreach (var cpu in point.OnlineCpus)
        {
            if (!online.Contains(cpu))
            {
                restored &= _frequency.TrySetCpuOnline(cpu, true);
            }
        }

        online = _frequency.ReadOnlineCpus();

        if (!point.OnlineCpus.All(online.Contains))
        {
            return false;
        }

        foreach (var cpu in online)
        {
            if (!point.OnlineCpus.Contains(cpu))
            {
                restored &= _frequency.TrySetCpuOnline(cpu, false);
            }
        }

        return restored && point.OnlineCpus.SequenceEqual(_frequency.ReadOnlineCpus());
    }

    /// <summary>Writes a frequency range in an order that keeps its intermediate bounds valid.</summary>
    private bool WriteFrequencyLimits(int minimum, int maximum)
    {
        var previousMinimum = _frequency.ReadMinimumFrequencyKHz();
        var previousMaximum = _frequency.ReadMaximumFrequencyKHz();

        if (maximum > 0 && minimum > previousMaximum)
        {
            return _frequency.TryWriteMaximumFrequencyKHz(maximum) &&
                (minimum == previousMinimum || _frequency.TryWriteMinimumFrequencyKHz(minimum));
        }

        return (minimum <= 0 || minimum == previousMinimum || _frequency.TryWriteMinimumFrequencyKHz(minimum)) &&
            (maximum <= 0 || maximum == previousMaximum || _frequency.TryWriteMaximumFrequencyKHz(maximum));
    }

    /// <summary>Checks whether the governor still accepts userspace speed requests.</summary>
    private bool OwnsGovernor() => _frequency.ReadGovernor() == "userspace";

    /// <summary>Stops the policy and restores the saved state, optionally keeping an external governor.</summary>
    private bool StopControl(string reason, string? error, bool preserveGovernor = false)
    {
        _enabled = false;
        _lastReason = reason;
        var point = _restorePoint;

        if (preserveGovernor && point is not null)
        {
            point = point with { Governor = string.Empty };
            _restorePoint = point;

            if (!CpuSchedulerStateFile.TryWrite(_statePath, point, out var stateError))
            {
                _logger.LogWarning("The external governor could not be recorded in the restore point: {Message}", stateError);
            }
        }

        var restored = point is null || Restore(point);

        if (restored)
        {
            CpuSchedulerStateFile.TryDelete(_statePath);
            restored = !File.Exists(_statePath);
        }
        else if (point is not null && !File.Exists(_statePath) &&
            !CpuSchedulerStateFile.TryWrite(_statePath, point, out var persistenceError))
        {
            _logger.LogError("The CPU scheduler restore point could not be recovered: {Message}", persistenceError);
        }

        if (restored)
        {
            _restorePoint = null;
            _kernelThermalRaised = false;
        }
        else
        {
            error = error is null
                ? "the kernel state could not be restored completely"
                : $"{error}. The kernel state could not be restored completely";
        }

        TryDeleteHeartbeat();
        _kernelThermalRestoredByEmergency = false;
        _predictor = null;
        _thermalGovernor = null;
        _lastError = error;
        _status = CpuSchedulerStatus.Disabled with
        {
            Governor = _frequency.ReadGovernor() ?? string.Empty,
            KernelThermalRaised = _kernelThermalRaised,
            CurrentFrequencyKHz = _frequency.ReadCurrentFrequencyKHz(),
            OnlineCpus = _frequency.ReadOnlineCpus(),
            LastDecisionReason = reason,
            LastError = error,
            UpdatedAt = _timeProvider.GetUtcNow(),
        };

        if (error is not null)
        {
            _logger.LogWarning("CPU scheduler stopped: {Message}.", error);
        }

        return restored;
    }

    /// <summary>Attempts recovery of saved kernel state before enabling the scheduler.</summary>
    private bool RestoreAfterUncleanShutdown()
    {
        if (!File.Exists(_statePath))
        {
            return _restorePoint is null || StopControl("restore-pending", null);
        }

        var point = CpuSchedulerStateFile.TryRead(_statePath);

        if (point is null)
        {
            return false;
        }

        _logger.LogWarning("Found the scheduler state file {Path}; restoring the kernel state of the previous run.", _statePath);
        _restorePoint = point;
        return StopControl("restore-pending", null);
    }

    /// <summary>Applies configuration to an owned policy while keeping its recovery data current.</summary>
    private void ApplyRunningOptions(CpuSchedulerOptions previous, CpuSchedulerOptions options)
    {
        var governor = _frequency.ReadGovernor();

        if (governor != "userspace" || !File.Exists(_statePath))
        {
            StopControl("control-lost", "the CPU scheduler no longer owns the policy", governor is not (null or "userspace"));
            return;
        }

        if (!WriteFrequencyLimits(options.MinFrequencyKHz, options.MaxFrequencyKHz))
        {
            StopControl("control-lost", "the CPU scheduler frequency limits could not be applied");
            return;
        }

        if (_restorePoint is { } point &&
            (previous.ThermalZones != options.ThermalZones || previous.KernelThermal != options.KernelThermal ||
             previous.ThermalEnabled != options.ThermalEnabled ||
             previous.KernelPassiveTripCelsius != options.KernelPassiveTripCelsius))
        {
            if (!RestoreTrips(point.Trips))
            {
                StopControl("control-lost", "the previous thermal thresholds could not be restored");
                return;
            }

            _kernelThermalRaised = false;
            if (previous.ThermalZones != options.ThermalZones)
            {
                var updatedPoint = point with { Trips = CaptureThermalTrips(options.ThermalZones) };
                if (!CpuSchedulerStateFile.TryWrite(_statePath, updatedPoint, out var error))
                {
                    StopControl("control-lost", $"the new thermal thresholds could not be saved: {error}");
                    return;
                }

                _restorePoint = updatedPoint;
            }
        }

        _predictor = new LoadPredictor(options.EwmaAlpha, options.TrendBeta);
        _load.Reset();
        _loadWindow.Reset();
        _lastLoadSample = null;
        _thermalGovernor = BuildThermalGovernor(options);
        var now = _timeProvider.GetElapsedTime(_startTimestamp);
        _lastThermalRead = now - TimeSpan.FromMilliseconds(options.ThermalIntervalMs);
        _engine.ResetPending();
        UpdateThermal(options, now);
        SyncKernelThermal(options);
    }

    private void SyncKernelThermal(CpuSchedulerOptions options)
    {
        if (options.KernelThermal == KernelThermalMode.Raise && options.ThermalEnabled)
        {
            if (!_kernelThermalRaised && _temperatureAvailable && !_thermalLimit.Emergency &&
                !_kernelThermalRestoredByEmergency)
            {
                _kernelThermalRaised = RaiseKernelTrips(options);
            }

            return;
        }

        if (_kernelThermalRaised)
        {
            _kernelThermalRaised = !RestoreTrips(_restorePoint?.Trips ?? []);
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
            _targetFrequencyKHz,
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

    /// <summary>Publishes a complete heartbeat for the watchdog and reports write failures.</summary>
    private bool WriteHeartbeat()
    {
        try
        {
            CpuSchedulerStateFile.WriteAtomic(
                _heartbeatPath,
                _timeProvider.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("The scheduler heartbeat could not be written: {Message}", exception.Message);
            return false;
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
