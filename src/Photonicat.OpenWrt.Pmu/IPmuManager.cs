using Photonicat.OpenWrt.Pmu.Protocol;
using System;

namespace Photonicat.OpenWrt.Pmu;

/// <summary>
/// Operations the control socket needs from the PMU manager.
/// </summary>
public interface IPmuManager
{
    /// <summary>
    /// Returns the last status reported by the PMU.
    /// </summary>
    /// <returns>The status snapshot.</returns>
    PmuStatus GetStatus();

    /// <summary>Gets the PMU firmware version, or <see langword="null"/> while it is unknown.</summary>
    string? FirmwareVersion { get; }

    /// <summary>Gets the time that passed since a charger was last detected.</summary>
    TimeSpan ChargerOnAutoStartElapsed { get; }

    /// <summary>
    /// Pushes the power-on entries of the user schedule to the PMU.
    /// </summary>
    void UpdateSchedule();

    /// <summary>
    /// Enables or disables the charger-on auto start feature in the PMU.
    /// </summary>
    /// <param name="state">New state of the feature.</param>
    void SetChargerOnAutoStart(bool state);

    /// <summary>
    /// Applies a blink pattern to the network status LED.
    /// </summary>
    /// <param name="pattern">Pattern to apply.</param>
    void SetNetStatusLed(NetStatusLedPattern pattern);
}
