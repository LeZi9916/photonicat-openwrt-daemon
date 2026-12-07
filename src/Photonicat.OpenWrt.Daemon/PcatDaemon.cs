using Microsoft.Extensions.Logging;
using Photonicat.OpenWrt.Config;
using Photonicat.OpenWrt.Control;
using Photonicat.OpenWrt.CpuScheduler;
using Photonicat.OpenWrt.Pmu;
using Photonicat.OpenWrt.Pmu.Transport;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Photonicat.OpenWrt.Daemon;

/// <summary>
/// Composition root of the daemon: wires the PMU link, the PMU manager and the control socket, and
/// owns the once-per-second tick, the signal handling and the shutdown and reboot sequences.
/// </summary>
public sealed class PcatDaemon : IAsyncDisposable
{
    /// <summary>File whose presence makes SIGTERM start the shutdown handshake.</summary>
    public const string ShutdownFlagPath = "/tmp/pcat-shutdown.tmp";

    private const int SequenceWaitSeconds = 30;

    private readonly MainConfig _mainConfig;
    private readonly UserConfig _userConfig;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PcatDaemon> _logger;
    private readonly IPmuHost _host = new SystemPmuHost();

    private PosixSerialPort? _port;
    private PmuLink? _link;
    private PmuManager? _pmu;
    private ControlServer? _control;
    private CpuSchedulerService? _scheduler;
    private CancellationTokenSource? _stopping;
    private PosixSignalRegistration? _sigTerm;
    private PosixSignalRegistration? _sigUsr1;

    private bool _shutdownRequested;
    private bool _sendPmuRequest;
    private bool _watchdogDisabled;
    private bool _sequenceRunning;

    /// <summary>
    /// Initializes a new instance of the <see cref="PcatDaemon"/> class.
    /// </summary>
    /// <param name="mainConfig">Main configuration.</param>
    /// <param name="userConfig">User configuration.</param>
    /// <param name="loggerFactory">Factory used to create loggers.</param>
    /// <param name="timeProvider">Clock used for protocol timing and wall clock reads.</param>
    /// <exception cref="ArgumentNullException">Thrown when one of the arguments is <see langword="null"/>.</exception>
    public PcatDaemon(
        MainConfig mainConfig,
        UserConfig userConfig,
        ILoggerFactory loggerFactory,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(mainConfig);
        ArgumentNullException.ThrowIfNull(userConfig);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _mainConfig = mainConfig;
        _userConfig = userConfig;
        _loggerFactory = loggerFactory;
        _timeProvider = timeProvider;
        _logger = loggerFactory.CreateLogger<PcatDaemon>();
    }

    /// <summary>
    /// Runs the daemon until it is stopped.
    /// </summary>
    /// <param name="cancellationToken">Token that stops the daemon.</param>
    /// <returns>A task that completes when the daemon stopped.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _port = new PosixSerialPort();
        _link = new PmuLink(_port, _timeProvider, _loggerFactory.CreateLogger<PmuLink>());
        _pmu = new PmuManager(_link, _mainConfig, _userConfig, _host, _timeProvider, _loggerFactory.CreateLogger<PmuManager>());
        _pmu.ShutdownRequested += OnShutdownRequested;

        var schedulerConfig = CpuSchedulerConfig.Load(CpuSchedulerOptions.DefaultPath);

        foreach (var warning in schedulerConfig.Warnings)
        {
            _logger.LogWarning("CPU scheduler configuration: {Warning}", warning);
        }

        _scheduler = new CpuSchedulerService(
            new SysfsCpuFrequencyControl(),
            new SysfsThermalControl(),
            new ProcStatMetricsSource(),
            schedulerConfig.Options,
            CpuSchedulerOptions.DefaultPath,
            _timeProvider,
            _loggerFactory.CreateLogger<CpuSchedulerService>());

        var dispatcher = new ControlCommandDispatcher(
            _pmu,
            _userConfig,
            UserConfig.DefaultPath,
            _scheduler,
            _loggerFactory.CreateLogger<ControlCommandDispatcher>());

        _control = new ControlServer(
            ControlProtocol.DefaultSocketPath,
            dispatcher,
            _loggerFactory.CreateLogger<ControlServer>());

        RegisterSignals();
        _pmu.Initialize();

        try
        {
            _control.Start();
        }
        catch (Exception exception) when (exception is System.Net.Sockets.SocketException or System.IO.IOException)
        {
            _logger.LogWarning("Failed to open the control socket: {Message}", exception.Message);
        }

        var pump = new PmuLinkPump(_link, _port, _loggerFactory.CreateLogger<PmuLinkPump>());
        var pumpTask = pump.RunAsync(_stopping.Token);

        await _scheduler.StartAsync(_stopping.Token);

        await RunTickLoopAsync(_stopping.Token);

        await _stopping.CancelAsync();
        await pumpTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _sigTerm?.Dispose();
        _sigUsr1?.Dispose();

        if (_control is not null)
        {
            await _control.DisposeAsync();
        }

        await StopSchedulerAsync();

        _pmu?.Dispose();
        _port?.Dispose();
        _stopping?.Dispose();
    }

    private async Task RunTickLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _timeProvider);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                _pmu?.Tick();
                _scheduler?.SetOnBattery(_pmu?.GetStatus().OnBattery ?? false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping is the expected way out of the loop.
        }
    }

    private void RegisterSignals()
    {
        try
        {
            _sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                _ = Task.Run(HandleSigTermAsync);
            });
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or ArgumentException)
        {
            _logger.LogWarning("SIGTERM handling is not available: {Message}", exception.Message);
        }

        try
        {
            _sigUsr1 = PosixSignalRegistration.Create((PosixSignal)10, context =>
            {
                context.Cancel = true;
                _watchdogDisabled = true;
                _pmu?.SetWatchdogTimeout(0);
            });
        }
        catch (Exception exception) when (exception is PlatformNotSupportedException or ArgumentException)
        {
            _logger.LogWarning("SIGUSR1 handling is not available: {Message}", exception.Message);
        }
    }

    private void OnShutdownRequested(bool sendPmuRequest)
    {
        _shutdownRequested = true;
        _sendPmuRequest = sendPmuRequest;

        if (!_host.StartProcess("poweroff"))
        {
            _logger.LogWarning("Failed to start poweroff.");
        }
    }

    private async Task HandleSigTermAsync()
    {
        // The scheduler owns sysfs state, so it is handed back before any PMU handshake starts.
        await StopSchedulerAsync();

        if (_shutdownRequested || _host.FileExists(ShutdownFlagPath))
        {
            await RunShutdownSequenceAsync(_sendPmuRequest);
            return;
        }

        if (!_watchdogDisabled)
        {
            await RunRebootSequenceAsync();
            return;
        }

        _logger.LogInformation("SIGTERM detected; stopping without a PMU handshake.");
        _stopping?.Cancel();
    }

    private async Task RunShutdownSequenceAsync(bool sendPmuRequest)
    {
        if (_sequenceRunning)
        {
            return;
        }

        _sequenceRunning = true;
        _logger.LogInformation("SIGTERM detected; starting the shutdown sequence.");

        if (sendPmuRequest)
        {
            _pmu?.RequestShutdown();
            await WaitForAsync(() => _pmu?.IsShutdownCompleted ?? false, "PMU shutdown request timeout!");
        }

        _stopping?.Cancel();
    }

    private async Task RunRebootSequenceAsync()
    {
        if (_sequenceRunning)
        {
            return;
        }

        _sequenceRunning = true;
        _logger.LogInformation("SIGTERM detected; starting the reboot sequence.");

        _pmu?.RequestReboot();
        await WaitForAsync(() => _pmu?.IsRebootCompleted ?? false, "PMU reboot request timeout!");

        _stopping?.Cancel();
    }

    private async Task StopSchedulerAsync()
    {
        if (_scheduler is null)
        {
            return;
        }

        await _scheduler.StopAsync();
    }

    private async Task WaitForAsync(Func<bool> completed, string timeoutMessage)
    {
        for (var attempt = 0; attempt <= SequenceWaitSeconds; attempt++)
        {
            if (completed())
            {
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _timeProvider);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        _logger.LogWarning("{Message}", timeoutMessage);
    }
}
