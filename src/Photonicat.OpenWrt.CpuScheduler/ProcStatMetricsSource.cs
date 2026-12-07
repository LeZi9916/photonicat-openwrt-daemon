using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Reads the CPU time counters from <c>/proc/stat</c>.
/// </summary>
public sealed class ProcStatMetricsSource : ICpuMetricsSource
{
    private readonly string _path;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcStatMetricsSource"/> class.
    /// </summary>
    /// <param name="path">Path of the statistics file.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is empty.</exception>
    public ProcStatMetricsSource(string path = "/proc/stat")
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = path;
    }

    /// <inheritdoc />
    public CpuMetricsSample Read()
    {
        var cpus = new List<CpuTimeCounters>();
        var running = 0;

        foreach (var line in File.ReadAllLines(_path))
        {
            if (line.StartsWith("procs_running", StringComparison.Ordinal))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (fields.Length >= 2 && int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    running = parsed;
                }

                continue;
            }

            if (!line.StartsWith("cpu", StringComparison.Ordinal) || line.Length < 4 || !char.IsDigit(line[3]))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 5 ||
                !int.TryParse(parts[0].AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                continue;
            }

            cpus.Add(new CpuTimeCounters(
                index,
                ReadField(parts, 1),
                ReadField(parts, 2),
                ReadField(parts, 3),
                ReadField(parts, 4),
                ReadField(parts, 5),
                ReadField(parts, 6),
                ReadField(parts, 7),
                ReadField(parts, 8)));
        }

        return new CpuMetricsSample(cpus, running);
    }

    private static long ReadField(string[] parts, int index)
    {
        if (index >= parts.Length)
        {
            return 0;
        }

        return long.TryParse(parts[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }
}
