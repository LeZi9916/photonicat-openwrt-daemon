namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// One operating point of the CPU frequency domain.
/// </summary>
/// <param name="FrequencyKHz">Frequency of the operating point in kilohertz.</param>
/// <param name="VoltageMicrovolts">
/// Supply voltage of the operating point in microvolts, or zero when the voltage is unknown.
/// </param>
public readonly record struct OpPoint(int FrequencyKHz, int VoltageMicrovolts);
