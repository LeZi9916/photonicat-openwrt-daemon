using System;
using System.Collections.Generic;
using System.Globalization;

namespace Photonicat.OpenWrt.CpuScheduler;

/// <summary>
/// Parses the CPU list syntax the kernel uses in sysfs, for example <c>0-3</c> or <c>0 2 4</c>.
/// </summary>
public static class CpuRangeParser
{
    /// <summary>
    /// Parses a CPU list.
    /// </summary>
    /// <param name="text">Text to parse; may be <see langword="null"/> or empty.</param>
    /// <returns>The parsed CPU indexes in ascending order, without duplicates.</returns>
    public static IReadOnlyList<int> Parse(string? text)
    {
        var result = new SortedSet<int>();

        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var tokens = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var token in tokens)
        {
            var separator = token.IndexOf('-', StringComparison.Ordinal);

            if (separator < 0)
            {
                if (TryParseIndex(token, out var single))
                {
                    result.Add(single);
                }

                continue;
            }

            if (!TryParseIndex(token[..separator], out var first) ||
                !TryParseIndex(token[(separator + 1)..], out var last) ||
                last < first)
            {
                continue;
            }

            for (var index = first; index <= last; index++)
            {
                result.Add(index);
            }
        }

        var list = new List<int>(result);
        return list;
    }

    private static bool TryParseIndex(string token, out int index)
    {
        return int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out index) &&
            index >= 0;
    }
}
