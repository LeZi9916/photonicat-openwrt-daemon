namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Tunable parameters of the CPU scheduler and of its thermal management.
/// </summary>
/// <remarks>
/// A value of zero for the frequency and core limits means "use what the device offers". The
/// defaults keep the scheduler disabled and leave every decision to the kernel until it is enabled.
/// </remarks>
public sealed record CpuSchedulerOptions
{
    /// <summary>Default path of the scheduler configuration file.</summary>
    public const string DefaultPath = "/etc/pcat-manager-cpu.conf";

    /// <summary>Gets a value indicating whether the scheduler drives the CPU when the daemon starts.</summary>
    public bool Enabled { get; init; }

    /// <summary>Gets the lowest frequency the scheduler may select, in kilohertz; zero means the device minimum.</summary>
    public int MinFrequencyKHz { get; init; }

    /// <summary>Gets the highest frequency the scheduler may select, in kilohertz; zero means the device maximum.</summary>
    public int MaxFrequencyKHz { get; init; }

    /// <summary>Gets the lowest number of online cores the scheduler may leave; zero means one.</summary>
    public int MinOnlineCores { get; init; } = 1;

    /// <summary>Gets the highest number of online cores the scheduler may use; zero means every present core.</summary>
    public int MaxOnlineCores { get; init; }

    /// <summary>Gets a value indicating whether the scheduler may take CPU0 offline.</summary>
    public bool AllowCpu0Offline { get; init; }

    /// <summary>Gets the interval between two control iterations in milliseconds.</summary>
    public int SampleIntervalMs { get; init; } = 100;

    /// <summary>Gets the utilization the scheduler aims for at the selected frequency, in percent.</summary>
    public int TargetUtilization { get; init; } = 75;

    /// <summary>Gets the utilization below which the scheduler stays at the lowest step, in percent.</summary>
    public int IdleUtilization { get; init; } = 10;

    /// <summary>Gets the time a lower step must stay sufficient before it is taken, in milliseconds.</summary>
    public int DownHoldMs { get; init; } = 2000;

    /// <summary>Gets the time demand must stay high before adding an online core, in milliseconds.</summary>
    public int CoreUpHoldMs { get; init; } = 500;

    /// <summary>Gets the time demand must stay low before removing an online core, in milliseconds.</summary>
    public int CoreDownHoldMs { get; init; } = 15000;

    /// <summary>Gets the minimum time between two core online or offline changes, in milliseconds.</summary>
    public int CoreCooldownMs { get; init; } = 3000;

    /// <summary>Gets how far ahead the load predictor looks, in milliseconds.</summary>
    public int PredictionHorizonMs { get; init; } = 200;

    /// <summary>Gets the smoothing factor of the load level, between zero and one.</summary>
    public double EwmaAlpha { get; init; } = 0.5;

    /// <summary>Gets the smoothing factor of the load trend, between zero and one.</summary>
    public double TrendBeta { get; init; } = 0.2;

    /// <summary>Gets the utilization overshoot that bypasses the hold times, in percentage points.</summary>
    public int SpikeThreshold { get; init; } = 25;

    /// <summary>
    /// Gets a value indicating whether frequencies between the sweet spot and the maximum are skipped.
    /// </summary>
    public bool SkipInefficientFrequencies { get; init; } = true;

    /// <summary>Gets the supply voltages in microvolts as <c>frequencyHz:microvolts</c> pairs; empty uses the device.</summary>
    public string VoltageTableMicrovolts { get; init; } = string.Empty;

    /// <summary>Gets the frequency cap while the device runs on battery, in kilohertz; zero disables the cap.</summary>
    public int OnBatteryMaxFrequencyKHz { get; init; }

    /// <summary>Gets a value indicating whether the scheduler applies its own thermal curve.</summary>
    public bool ThermalEnabled { get; init; } = true;

    /// <summary>Gets the thermal zones the scheduler reads, separated by semicolons.</summary>
    public string ThermalZones { get; init; } = "cpu-thermal;gpu-thermal";

    /// <summary>Gets the interval between two temperature readings in milliseconds.</summary>
    public int ThermalIntervalMs { get; init; } = 1000;

    /// <summary>Gets the temperature to frequency curve as <c>celsius:kilohertz</c> pairs.</summary>
    public string ThermalCurve { get; init; } = "55:1992000;62:1416000;68:1104000;72:816000;76:600000;80:408000";

    /// <summary>Gets the temperature to core count curve as <c>celsius:cores</c> pairs.</summary>
    public string ThermalCoreCurve { get; init; } = "78:2;84:1";

    /// <summary>Gets the temperature a limit must fall below before it is relaxed, in degrees Celsius.</summary>
    public int ThermalHysteresisCelsius { get; init; } = 3;

    /// <summary>Gets the temperature that hands the throttling back to the kernel, in degrees Celsius.</summary>
    public int ThermalEmergencyCelsius { get; init; } = 88;

    /// <summary>Gets how the scheduler treats the frequency throttling of the kernel thermal governor.</summary>
    public KernelThermalMode KernelThermal { get; init; } = KernelThermalMode.Raise;

    /// <summary>Gets the temperature the passive kernel trips are raised to, in degrees Celsius.</summary>
    public int KernelPassiveTripCelsius { get; init; } = 90;
}
