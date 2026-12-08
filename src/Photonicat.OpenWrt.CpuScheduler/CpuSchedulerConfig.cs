using Photonicat.OpenWrt.Config;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Reads and writes the configuration file of the CPU scheduler.
/// </summary>
/// <remarks>
/// A missing file, an unreadable file and every invalid value fall back to the defaults, and the
/// reason is reported through <see cref="Warnings"/> instead of an exception, so that a broken
/// configuration can never keep the daemon from starting.
/// </remarks>
public sealed class CpuSchedulerConfig
{
    /// <summary>Name of the section that holds the scheduler parameters.</summary>
    public const string SchedulerSection = "Scheduler";

    /// <summary>Name of the section that holds the thermal parameters.</summary>
    public const string ThermalSection = "Thermal";

    private CpuSchedulerConfig(CpuSchedulerOptions options, IReadOnlyList<string> warnings)
    {
        Options = options;
        Warnings = warnings;
    }

    /// <summary>Gets the options the configuration describes.</summary>
    public CpuSchedulerOptions Options { get; }

    /// <summary>Gets the reasons why a value was replaced by its default.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Reads the configuration from disk.
    /// </summary>
    /// <param name="path">Path of the configuration file.</param>
    /// <returns>The parsed configuration, or the defaults when the file cannot be read.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    public static CpuSchedulerConfig Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            return FromKeyFile(KeyFile.Load(path), path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var warnings = new List<string>
            {
                $"{path} could not be read ({exception.Message}); the defaults are used",
            };

            return new CpuSchedulerConfig(new CpuSchedulerOptions(), warnings);
        }
    }

    /// <summary>
    /// Builds the configuration from an already parsed key file.
    /// </summary>
    /// <param name="keyFile">Key file holding the configuration.</param>
    /// <param name="path">Path the key file came from; used in the warnings.</param>
    /// <returns>The parsed configuration.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="keyFile"/> is <see langword="null"/>.</exception>
    public static CpuSchedulerConfig FromKeyFile(KeyFile keyFile, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(keyFile);

        var defaults = new CpuSchedulerOptions();
        var warnings = new List<string>();
        var origin = string.IsNullOrEmpty(path) ? "the configuration" : path;

        var options = defaults with
        {
            Enabled = ReadBoolean(keyFile, SchedulerSection, "Enable", defaults.Enabled, warnings, origin),
            MinFrequencyKHz = ReadInt32(keyFile, SchedulerSection, "MinFreqKHz", defaults.MinFrequencyKHz, warnings, origin),
            MaxFrequencyKHz = ReadInt32(keyFile, SchedulerSection, "MaxFreqKHz", defaults.MaxFrequencyKHz, warnings, origin),
            MinOnlineCores = ReadInt32(keyFile, SchedulerSection, "MinOnlineCores", defaults.MinOnlineCores, warnings, origin),
            MaxOnlineCores = ReadInt32(keyFile, SchedulerSection, "MaxOnlineCores", defaults.MaxOnlineCores, warnings, origin),
            AllowCpu0Offline = ReadBoolean(keyFile, SchedulerSection, "AllowCpu0Offline", defaults.AllowCpu0Offline, warnings, origin),
            SampleIntervalMs = ReadInt32(keyFile, SchedulerSection, "SampleIntervalMs", defaults.SampleIntervalMs, warnings, origin),
            TargetUtilization = ReadInt32(keyFile, SchedulerSection, "TargetUtilization", defaults.TargetUtilization, warnings, origin),
            IdleUtilization = ReadInt32(keyFile, SchedulerSection, "IdleUtilization", defaults.IdleUtilization, warnings, origin),
            DownHoldMs = ReadInt32(keyFile, SchedulerSection, "DownHoldMs", defaults.DownHoldMs, warnings, origin),
            CoreUpHoldMs = ReadInt32(keyFile, SchedulerSection, "CoreUpHoldMs", defaults.CoreUpHoldMs, warnings, origin),
            CoreDownHoldMs = ReadInt32(keyFile, SchedulerSection, "CoreDownHoldMs", defaults.CoreDownHoldMs, warnings, origin),
            CoreCooldownMs = ReadInt32(keyFile, SchedulerSection, "CoreCooldownMs", defaults.CoreCooldownMs, warnings, origin),
            PredictionHorizonMs = ReadInt32(keyFile, SchedulerSection, "PredictionHorizonMs", defaults.PredictionHorizonMs, warnings, origin),
            EwmaAlpha = ReadDouble(keyFile, SchedulerSection, "EwmaAlpha", defaults.EwmaAlpha, warnings, origin),
            TrendBeta = ReadDouble(keyFile, SchedulerSection, "TrendBeta", defaults.TrendBeta, warnings, origin),
            SpikeThreshold = ReadInt32(keyFile, SchedulerSection, "SpikeThreshold", defaults.SpikeThreshold, warnings, origin),
            SkipInefficientFrequencies = ReadBoolean(keyFile, SchedulerSection, "SkipInefficientFrequencies", defaults.SkipInefficientFrequencies, warnings, origin),
            VoltageTableMicrovolts = ReadString(keyFile, SchedulerSection, "VoltageTableMicrovolts", defaults.VoltageTableMicrovolts),
            OnBatteryMaxFrequencyKHz = ReadInt32(keyFile, SchedulerSection, "OnBatteryMaxFreqKHz", defaults.OnBatteryMaxFrequencyKHz, warnings, origin),
            ThermalEnabled = ReadBoolean(keyFile, ThermalSection, "Enabled", defaults.ThermalEnabled, warnings, origin),
            ThermalZones = ReadString(keyFile, ThermalSection, "Zones", defaults.ThermalZones),
            ThermalIntervalMs = ReadInt32(keyFile, ThermalSection, "IntervalMs", defaults.ThermalIntervalMs, warnings, origin),
            ThermalCurve = ReadString(keyFile, ThermalSection, "Curve", defaults.ThermalCurve),
            ThermalCoreCurve = ReadString(keyFile, ThermalSection, "CoreCurve", defaults.ThermalCoreCurve),
            ThermalHysteresisCelsius = ReadInt32(keyFile, ThermalSection, "HysteresisCelsius", defaults.ThermalHysteresisCelsius, warnings, origin),
            ThermalEmergencyCelsius = ReadInt32(keyFile, ThermalSection, "EmergencyCelsius", defaults.ThermalEmergencyCelsius, warnings, origin),
            KernelThermal = ReadKernelThermalMode(keyFile, ThermalSection, "KernelThermal", defaults.KernelThermal, warnings, origin),
            KernelPassiveTripCelsius = ReadInt32(keyFile, ThermalSection, "KernelPassiveTripCelsius", defaults.KernelPassiveTripCelsius, warnings, origin),
        };

        return new CpuSchedulerConfig(options, warnings);
    }

    /// <summary>
    /// Renders options as a key file.
    /// </summary>
    /// <param name="options">Options to render.</param>
    /// <returns>The key file holding the options.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    public static KeyFile ToKeyFile(CpuSchedulerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var keyFile = new KeyFile();

        keyFile.SetInteger(SchedulerSection, "Enable", options.Enabled ? 1 : 0);
        keyFile.SetInteger(SchedulerSection, "MinFreqKHz", options.MinFrequencyKHz);
        keyFile.SetInteger(SchedulerSection, "MaxFreqKHz", options.MaxFrequencyKHz);
        keyFile.SetInteger(SchedulerSection, "MinOnlineCores", options.MinOnlineCores);
        keyFile.SetInteger(SchedulerSection, "MaxOnlineCores", options.MaxOnlineCores);
        keyFile.SetInteger(SchedulerSection, "AllowCpu0Offline", options.AllowCpu0Offline ? 1 : 0);
        keyFile.SetInteger(SchedulerSection, "SampleIntervalMs", options.SampleIntervalMs);
        keyFile.SetInteger(SchedulerSection, "TargetUtilization", options.TargetUtilization);
        keyFile.SetInteger(SchedulerSection, "IdleUtilization", options.IdleUtilization);
        keyFile.SetInteger(SchedulerSection, "DownHoldMs", options.DownHoldMs);
        keyFile.SetInteger(SchedulerSection, "CoreUpHoldMs", options.CoreUpHoldMs);
        keyFile.SetInteger(SchedulerSection, "CoreDownHoldMs", options.CoreDownHoldMs);
        keyFile.SetInteger(SchedulerSection, "CoreCooldownMs", options.CoreCooldownMs);
        keyFile.SetInteger(SchedulerSection, "PredictionHorizonMs", options.PredictionHorizonMs);
        keyFile.SetString(SchedulerSection, "EwmaAlpha", options.EwmaAlpha.ToString(CultureInfo.InvariantCulture));
        keyFile.SetString(SchedulerSection, "TrendBeta", options.TrendBeta.ToString(CultureInfo.InvariantCulture));
        keyFile.SetInteger(SchedulerSection, "SpikeThreshold", options.SpikeThreshold);
        keyFile.SetInteger(SchedulerSection, "SkipInefficientFrequencies", options.SkipInefficientFrequencies ? 1 : 0);
        keyFile.SetString(SchedulerSection, "VoltageTableMicrovolts", options.VoltageTableMicrovolts);
        keyFile.SetInteger(SchedulerSection, "OnBatteryMaxFreqKHz", options.OnBatteryMaxFrequencyKHz);

        keyFile.SetInteger(ThermalSection, "Enabled", options.ThermalEnabled ? 1 : 0);
        keyFile.SetString(ThermalSection, "Zones", options.ThermalZones);
        keyFile.SetInteger(ThermalSection, "IntervalMs", options.ThermalIntervalMs);
        keyFile.SetString(ThermalSection, "Curve", options.ThermalCurve);
        keyFile.SetString(ThermalSection, "CoreCurve", options.ThermalCoreCurve);
        keyFile.SetInteger(ThermalSection, "HysteresisCelsius", options.ThermalHysteresisCelsius);
        keyFile.SetInteger(ThermalSection, "EmergencyCelsius", options.ThermalEmergencyCelsius);
        keyFile.SetString(ThermalSection, "KernelThermal", options.KernelThermal == KernelThermalMode.Raise ? "Raise" : "Keep");
        keyFile.SetInteger(ThermalSection, "KernelPassiveTripCelsius", options.KernelPassiveTripCelsius);

        return keyFile;
    }

    /// <summary>
    /// Writes options to disk, replacing the file in one step.
    /// </summary>
    /// <param name="path">Path of the configuration file.</param>
    /// <param name="options">Options to write.</param>
    /// <param name="error">Receives the reason when the file cannot be written.</param>
    /// <returns><see langword="true"/> when the file was written.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    public static bool TrySave(string path, CpuSchedulerOptions options, out string? error)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);

        error = null;
        var temporary = path + ".tmp";

        try
        {
            File.WriteAllText(temporary, ToKeyFile(options).ToText());
            File.Move(temporary, path, true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;

            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The temporary file is left behind; nothing else can be done here.
            }

            return false;
        }
    }

    private static string ReadString(KeyFile keyFile, string section, string key, string fallback)
    {
        return keyFile.HasKey(section, key) ? keyFile.GetString(section, key) ?? fallback : fallback;
    }

    private static bool ReadBoolean(KeyFile keyFile, string section, string key, bool fallback, List<string> warnings, string origin)
    {
        if (!keyFile.HasKey(section, key))
        {
            return fallback;
        }

        var value = keyFile.GetString(section, key);

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed != 0;
        }

        if (bool.TryParse(value, out var boolean))
        {
            return boolean;
        }

        warnings.Add($"[{section}] {key} in {origin} is not a boolean; {fallback} is used");
        return fallback;
    }

    private static int ReadInt32(KeyFile keyFile, string section, string key, int fallback, List<string> warnings, string origin)
    {
        if (!keyFile.HasKey(section, key))
        {
            return fallback;
        }

        var value = keyFile.GetString(section, key);

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        warnings.Add($"[{section}] {key} in {origin} is not an integer; {fallback} is used");
        return fallback;
    }

    private static double ReadDouble(KeyFile keyFile, string section, string key, double fallback, List<string> warnings, string origin)
    {
        if (!keyFile.HasKey(section, key))
        {
            return fallback;
        }

        var value = keyFile.GetString(section, key);

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        warnings.Add($"[{section}] {key} in {origin} is not a number; {fallback} is used");
        return fallback;
    }

    private static KernelThermalMode ReadKernelThermalMode(
        KeyFile keyFile,
        string section,
        string key,
        KernelThermalMode fallback,
        List<string> warnings,
        string origin)
    {
        if (!keyFile.HasKey(section, key))
        {
            return fallback;
        }

        var value = keyFile.GetString(section, key);

        if (string.Equals(value, "Raise", StringComparison.OrdinalIgnoreCase))
        {
            return KernelThermalMode.Raise;
        }

        if (string.Equals(value, "Keep", StringComparison.OrdinalIgnoreCase))
        {
            return KernelThermalMode.Keep;
        }

        warnings.Add($"[{section}] {key} in {origin} is neither Raise nor Keep; {fallback} is used");
        return fallback;
    }
}
