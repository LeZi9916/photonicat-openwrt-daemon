using System.Collections.Generic;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// One temperature reading of a thermal zone.
/// </summary>
/// <param name="Type">Type of the zone, for example <c>cpu-thermal</c>.</param>
/// <param name="TemperatureCelsius">Temperature in degrees Celsius.</param>
public readonly record struct ThermalZoneReading(string Type, int TemperatureCelsius);

/// <summary>
/// One trip point of a thermal zone.
/// </summary>
/// <param name="Index">Index of the trip point.</param>
/// <param name="Type">Type of the trip point, for example <c>passive</c> or <c>critical</c>.</param>
/// <param name="TemperatureCelsius">Temperature of the trip point in degrees Celsius.</param>
/// <param name="Writable">Whether the kernel allows writing the temperature.</param>
public readonly record struct ThermalTrip(int Index, string Type, int TemperatureCelsius, bool Writable);

/// <summary>
/// Reads the thermal zones of the device and adjusts their trip points.
/// </summary>
public interface IThermalControl
{
    /// <summary>
    /// Reads what the thermal subsystem offers for a zone.
    /// </summary>
    /// <param name="zoneType">Type of the zone the scheduler manages.</param>
    /// <returns>The capabilities of the thermal subsystem.</returns>
    ThermalCapabilities ReadCapabilities(string zoneType);

    /// <summary>
    /// Reads the temperature of every zone.
    /// </summary>
    /// <returns>The readings of every zone the device exposes.</returns>
    IReadOnlyList<ThermalZoneReading> ReadTemperatures();

    /// <summary>
    /// Reads the trip points of a zone.
    /// </summary>
    /// <param name="zoneType">Type of the zone.</param>
    /// <returns>The trip points in index order.</returns>
    IReadOnlyList<ThermalTrip> ReadTrips(string zoneType);

    /// <summary>
    /// Writes the temperature of a trip point and verifies the result.
    /// </summary>
    /// <param name="zoneType">Type of the zone.</param>
    /// <param name="tripIndex">Index of the trip point.</param>
    /// <param name="temperatureCelsius">Temperature in degrees Celsius.</param>
    /// <returns>
    /// <see langword="true"/> when the temperature was written and read back. A critical trip point
    /// is never written and always reports <see langword="false"/>.
    /// </returns>
    bool TryWriteTripTemperatureCelsius(string zoneType, int tripIndex, int temperatureCelsius);

    /// <summary>
    /// Reads the thermal governor of a zone.
    /// </summary>
    /// <param name="zoneType">Type of the zone.</param>
    /// <returns>The policy name, or <see langword="null"/> when it cannot be read.</returns>
    string? ReadPolicy(string zoneType);

    /// <summary>
    /// Selects the thermal governor of a zone.
    /// </summary>
    /// <param name="zoneType">Type of the zone.</param>
    /// <param name="policy">Policy name to select.</param>
    /// <returns><see langword="true"/> when the policy was written.</returns>
    bool TryWritePolicy(string zoneType, string policy);
}
