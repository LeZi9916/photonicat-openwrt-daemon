using System;

namespace Photonicat.OpenWrt.Pmu;

/// <summary>
/// Snapshot of the last PMU status report.
/// </summary>
public readonly struct PmuStatus
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PmuStatus"/> struct.
    /// </summary>
    /// <param name="batteryVoltageMillivolts">Raw battery voltage in millivolts.</param>
    /// <param name="chargerVoltageMillivolts">Charger voltage in millivolts.</param>
    /// <param name="onBattery">Whether the device runs on battery.</param>
    /// <param name="scaledChargePercentage">Charge percentage scaled by one hundred.</param>
    /// <param name="boardTemperatureCelsius">Board temperature in degrees Celsius.</param>
    public PmuStatus(
        int batteryVoltageMillivolts,
        int chargerVoltageMillivolts,
        bool onBattery,
        int scaledChargePercentage,
        int boardTemperatureCelsius)
    {
        BatteryVoltageMillivolts = batteryVoltageMillivolts;
        ChargerVoltageMillivolts = chargerVoltageMillivolts;
        OnBattery = onBattery;
        ScaledChargePercentage = scaledChargePercentage;
        BoardTemperatureCelsius = boardTemperatureCelsius;
    }

    /// <summary>Gets the raw battery voltage in millivolts.</summary>
    public int BatteryVoltageMillivolts { get; }

    /// <summary>Gets the charger voltage in millivolts.</summary>
    public int ChargerVoltageMillivolts { get; }

    /// <summary>Gets a value indicating whether the device runs on battery.</summary>
    public bool OnBattery { get; }

    /// <summary>Gets the charge percentage scaled by one hundred, so 8500 means 85.00 percent.</summary>
    public int ScaledChargePercentage { get; }

    /// <summary>Gets the board temperature in degrees Celsius.</summary>
    public int BoardTemperatureCelsius { get; }
}
