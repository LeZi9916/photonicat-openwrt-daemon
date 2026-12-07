using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Drives the CPU frequency domain through the sysfs attributes of the kernel.
/// </summary>
public sealed class SysfsCpuFrequencyControl : ICpuFrequencyControl
{
    private readonly string _policyPath;
    private readonly string _cpuRootPath;
    private readonly string _oppDebugPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="SysfsCpuFrequencyControl"/> class.
    /// </summary>
    /// <param name="policyPath">Directory of the cpufreq policy.</param>
    /// <param name="cpuRootPath">Directory that holds the per CPU attributes.</param>
    /// <param name="oppDebugPath">Debugfs directory that exposes the operating points.</param>
    /// <exception cref="ArgumentException">Thrown when a path is empty.</exception>
    public SysfsCpuFrequencyControl(
        string policyPath = "/sys/devices/system/cpu/cpufreq/policy0",
        string cpuRootPath = "/sys/devices/system/cpu",
        string oppDebugPath = "/sys/kernel/debug/opp")
    {
        ArgumentException.ThrowIfNullOrEmpty(policyPath);
        ArgumentException.ThrowIfNullOrEmpty(cpuRootPath);
        ArgumentException.ThrowIfNullOrEmpty(oppDebugPath);

        _policyPath = policyPath;
        _cpuRootPath = cpuRootPath;
        _oppDebugPath = oppDebugPath;
    }

    /// <inheritdoc />
    public CpuCapabilities ReadCapabilities()
    {
        var present = CpuRangeParser.Parse(TryReadText(Path.Combine(_cpuRootPath, "present")));
        var frequencies = ParseIntegers(TryReadText(Path.Combine(_policyPath, "scaling_available_frequencies")));
        var governors = ParseStrings(TryReadText(Path.Combine(_policyPath, "scaling_available_governors")));
        var minimum = TryReadInteger(Path.Combine(_policyPath, "cpuinfo_min_freq"));
        var maximum = TryReadInteger(Path.Combine(_policyPath, "cpuinfo_max_freq"));
        var latency = TryReadInteger(Path.Combine(_policyPath, "cpuinfo_transition_latency"));

        if (frequencies.Count == 0 && minimum > 0 && maximum > 0)
        {
            frequencies = [minimum, maximum];
        }

        if (minimum <= 0 && frequencies.Count > 0)
        {
            minimum = frequencies[0];
        }

        if (maximum <= 0 && frequencies.Count > 0)
        {
            maximum = frequencies[^1];
        }

        var opPoints = new List<OpPoint>(frequencies.Count);

        foreach (var frequency in frequencies)
        {
            opPoints.Add(new OpPoint(frequency, ReadVoltageMicrovolts(frequency, present)));
        }

        var canHotplug = present.Count > 0;

        foreach (var cpu in present)
        {
            if (!IsWritable(Path.Combine(_cpuRootPath, $"cpu{cpu}", "online")))
            {
                canHotplug = false;
                break;
            }
        }

        return new CpuCapabilities(
            frequencies,
            governors,
            minimum,
            maximum,
            latency,
            present,
            opPoints,
            EfficiencyModel.ComputeSweetSpot(opPoints),
            IsWritable(Path.Combine(_policyPath, "scaling_governor")),
            File.Exists(Path.Combine(_policyPath, "scaling_setspeed")),
            canHotplug);
    }

    /// <inheritdoc />
    public string? ReadGovernor()
    {
        var value = TryReadText(Path.Combine(_policyPath, "scaling_governor"));
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <inheritdoc />
    public bool TryWriteGovernor(string governor)
    {
        ArgumentException.ThrowIfNullOrEmpty(governor);
        return TryWriteText(Path.Combine(_policyPath, "scaling_governor"), governor);
    }

    /// <inheritdoc />
    public int ReadCurrentFrequencyKHz()
    {
        return TryReadInteger(Path.Combine(_policyPath, "scaling_cur_freq"));
    }

    /// <inheritdoc />
    public int ReadMinimumFrequencyKHz()
    {
        return TryReadInteger(Path.Combine(_policyPath, "scaling_min_freq"));
    }

    /// <inheritdoc />
    public int ReadMaximumFrequencyKHz()
    {
        return TryReadInteger(Path.Combine(_policyPath, "scaling_max_freq"));
    }

    /// <inheritdoc />
    public bool TryWriteMinimumFrequencyKHz(int frequencyKHz)
    {
        return TryWriteText(Path.Combine(_policyPath, "scaling_min_freq"), Format(frequencyKHz));
    }

    /// <inheritdoc />
    public bool TryWriteMaximumFrequencyKHz(int frequencyKHz)
    {
        return TryWriteText(Path.Combine(_policyPath, "scaling_max_freq"), Format(frequencyKHz));
    }

    /// <inheritdoc />
    public bool TryWriteSetSpeedKHz(int frequencyKHz)
    {
        return TryWriteText(Path.Combine(_policyPath, "scaling_setspeed"), Format(frequencyKHz));
    }

    /// <inheritdoc />
    public IReadOnlyList<int> ReadOnlineCpus()
    {
        return CpuRangeParser.Parse(TryReadText(Path.Combine(_cpuRootPath, "online")));
    }

    /// <inheritdoc />
    public IReadOnlyList<int> ReadPresentCpus()
    {
        return CpuRangeParser.Parse(TryReadText(Path.Combine(_cpuRootPath, "present")));
    }

    /// <inheritdoc />
    public bool TrySetCpuOnline(int cpuIndex, bool online)
    {
        return TryWriteText(Path.Combine(_cpuRootPath, $"cpu{cpuIndex}", "online"), online ? "1" : "0");
    }

    private static string Format(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<int> ParseIntegers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var values = new SortedSet<int>();

        foreach (var token in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            {
                values.Add(parsed);
            }
        }

        return [.. values];
    }

    private static IReadOnlyList<string> ParseStrings(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var values = new List<string>();

        foreach (var token in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            values.Add(token);
        }

        return values;
    }

    private static string? TryReadText(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static int TryReadInteger(string path)
    {
        var text = TryReadText(path);

        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static bool TryWriteText(string path, string value)
    {
        try
        {
            File.WriteAllText(path, value);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsWritable(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private int ReadVoltageMicrovolts(int frequencyKHz, IReadOnlyList<int> present)
    {
        if (present.Count == 0)
        {
            return 0;
        }

        var hertz = (long)frequencyKHz * 1000;
        var path = Path.Combine(
            _oppDebugPath,
            $"cpu{present[0]}",
            $"opp:{hertz.ToString(CultureInfo.InvariantCulture)}",
            "supply-0",
            "u_volt_target");

        return TryReadInteger(path);
    }
}
