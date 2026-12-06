using System;
using System.Collections.Generic;
using System.IO;

namespace Photonicat.OpenWrt.Config;

/// <summary>
/// Contents of <c>/etc/pcat-manager.conf</c>.
/// </summary>
/// <remarks>
/// Only the keys the daemon still uses are read. Keys of the removed modem and routing features
/// and unknown keys are ignored, so an existing configuration file keeps working.
/// </remarks>
public sealed class MainConfig
{
    /// <summary>Default path of the configuration file.</summary>
    public const string DefaultPath = "/etc/pcat-manager.conf";

    /// <summary>Charger voltage threshold used when the configuration does not override it.</summary>
    public const int DefaultChargeDetectionThreshold = 4200;

    /// <summary>Gets the serial device connected to the PMU, or <see langword="null"/> when unset.</summary>
    public string? SerialDevice { get; init; }

    /// <summary>Gets the configured baud rate of the PMU serial port.</summary>
    public int SerialBaud { get; init; }

    /// <summary>Gets the battery voltage below which the PMU shuts the host down when no modem class applies.</summary>
    public int AutoShutdownVoltageGeneral { get; init; }

    /// <summary>Gets the shutdown voltage used for the LTE modem power class.</summary>
    public int AutoShutdownVoltageLte { get; init; }

    /// <summary>Gets the shutdown voltage used for the 5G modem power class.</summary>
    public int AutoShutdownVoltage5G { get; init; }

    /// <summary>Gets the battery voltage above which the LED shows the high level.</summary>
    public int LedHighVoltage { get; init; }

    /// <summary>Gets the battery voltage above which the LED shows the medium level.</summary>
    public int LedMediumVoltage { get; init; }

    /// <summary>Gets the battery voltage above which the LED shows the low level.</summary>
    public int LedLowVoltage { get; init; }

    /// <summary>Gets the battery voltage below which the LED shows the working low level.</summary>
    public int LedWorkLowVoltage { get; init; }

    /// <summary>Gets the minimum battery voltage required to start the host.</summary>
    public int StartupVoltage { get; init; }

    /// <summary>Gets the charger input voltage limit.</summary>
    public int ChargerLimitVoltage { get; init; }

    /// <summary>Gets the charger voltage above which fast charging is used.</summary>
    public int ChargerFastVoltage { get; init; }

    /// <summary>Gets the battery voltage treated as a full battery.</summary>
    public int BatteryFullThreshold { get; init; }

    /// <summary>Gets the charger voltage below which the device counts as running on battery.</summary>
    public int BatteryChargeDetectionThreshold { get; init; }

    /// <summary>
    /// Gets the modem power class used to pick the discharge curve and the shutdown voltage.
    /// </summary>
    /// <remarks>
    /// The baseline daemon derived this value from the USB modem. Because modem management moved
    /// to LuCI and mwan3, the class is configured explicitly: 0 for no modem or a generic modem,
    /// 1 for LTE and 2 for 5G.
    /// </remarks>
    public int ModemPowerClass { get; init; }

    /// <summary>Gets a value indicating whether the daemon writes its log to a file.</summary>
    public bool OutputLog { get; init; }

    /// <summary>Gets the configured discharge curve, or <see langword="null"/> when unset or invalid.</summary>
    public IReadOnlyList<int>? BatteryDischargeTableNormal { get; init; }

    /// <summary>Gets the configured 5G discharge curve, or <see langword="null"/> when unset or invalid.</summary>
    public IReadOnlyList<int>? BatteryDischargeTable5G { get; init; }

    /// <summary>Gets the configured charge curve, or <see langword="null"/> when unset or invalid.</summary>
    public IReadOnlyList<int>? BatteryChargeTable { get; init; }

    /// <summary>Gets the charger voltage threshold that is actually used.</summary>
    public int EffectiveChargeDetectionThreshold =>
        BatteryChargeDetectionThreshold > 0 ? BatteryChargeDetectionThreshold : DefaultChargeDetectionThreshold;

    /// <summary>
    /// Reads the configuration from disk.
    /// </summary>
    /// <param name="path">Path of the configuration file.</param>
    /// <returns>The parsed configuration.</returns>
    /// <exception cref="IOException">Thrown when the file cannot be read; the daemon must exit.</exception>
    public static MainConfig Load(string path)
    {
        return FromKeyFile(KeyFile.Load(path));
    }

    /// <summary>
    /// Builds the configuration from an already parsed key file.
    /// </summary>
    /// <param name="keyFile">Key file holding the configuration.</param>
    /// <returns>The parsed configuration.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyFile"/> is <see langword="null"/>.</exception>
    public static MainConfig FromKeyFile(KeyFile keyFile)
    {
        ArgumentNullException.ThrowIfNull(keyFile);

        const string PowerManagerSection = "PowerManager";

        return new MainConfig
        {
            SerialDevice = keyFile.GetString(PowerManagerSection, "SerialDevice"),
            SerialBaud = keyFile.GetInteger(PowerManagerSection, "SerialBaud"),
            AutoShutdownVoltageGeneral = ReadAutoShutdownVoltage(keyFile, "AutoShutdownVoltageGeneral"),
            AutoShutdownVoltageLte = ReadAutoShutdownVoltage(keyFile, "AutoShutdownVoltageLTE"),
            AutoShutdownVoltage5G = ReadAutoShutdownVoltage(keyFile, "AutoShutdownVoltage5G"),
            LedHighVoltage = keyFile.GetInteger(PowerManagerSection, "LEDHighVoltage"),
            LedMediumVoltage = keyFile.GetInteger(PowerManagerSection, "LEDMediumVoltage"),
            LedLowVoltage = keyFile.GetInteger(PowerManagerSection, "LEDLowVoltage"),
            LedWorkLowVoltage = keyFile.GetInteger(PowerManagerSection, "LEDWorkLowVoltage"),
            StartupVoltage = keyFile.GetInteger(PowerManagerSection, "StartupVoltage"),
            ChargerLimitVoltage = keyFile.GetInteger(PowerManagerSection, "ChargerLimitVoltage"),
            ChargerFastVoltage = keyFile.GetInteger(PowerManagerSection, "ChargerFastVoltage"),
            BatteryFullThreshold = keyFile.GetInteger(PowerManagerSection, "BatteryFullThreshold"),
            BatteryChargeDetectionThreshold = keyFile.GetInteger(PowerManagerSection, "BatteryChargeDetectionThreshold"),
            ModemPowerClass = ReadModemPowerClass(keyFile),
            OutputLog = keyFile.GetInteger("Debug", "OutputLog") != 0,
            BatteryDischargeTableNormal = keyFile.GetIntegerList(PowerManagerSection, "BatteryDischargeTableNormal"),
            BatteryDischargeTable5G = keyFile.GetIntegerList(PowerManagerSection, "BatteryDischargeTable5G"),
            BatteryChargeTable = keyFile.GetIntegerList(PowerManagerSection, "BatteryChargeTable"),
        };
    }

    private static int ReadAutoShutdownVoltage(KeyFile keyFile, string key)
    {
        var value = keyFile.GetInteger("PowerManager", key);
        return value >= 3000 && value < 3700 ? value : 0;
    }

    private static int ReadModemPowerClass(KeyFile keyFile)
    {
        var value = keyFile.GetInteger("PowerManager", "ModemPowerClass");
        return value is >= 0 and <= 2 ? value : 0;
    }
}
