using System.Globalization;

namespace DSViewMCP.Engine;

public static class SiUnits
{
    private static readonly (double Factor, string Suffix)[] FrequencyUnits =
    [
        (1e9, "GHz"),
        (1e6, "MHz"),
        (1e3, "kHz"),
        (1, "Hz"),
    ];

    private static readonly (double Factor, string Suffix)[] TimeUnits =
    [
        (86400, "d"),
        (3600, "h"),
        (60, "min"),
        (1, "s"),
        (1e-3, "ms"),
        (1e-6, "us"),
        (1e-9, "ns"),
    ];

    public static string FormatFrequency(double hz)
    {
        foreach (var (factor, suffix) in FrequencyUnits)
        {
            if (hz >= factor * 0.999)
            {
                return (hz / factor).ToString(factor == 1 ? "0" : "0.##", CultureInfo.InvariantCulture) + " " + suffix;
            }
        }
        return hz.ToString("0.##", CultureInfo.InvariantCulture) + " Hz";
    }

    /// <summary>
    /// Formats a capture-window value exactly as DSView's time-span selector does: two decimal
    /// places with a compact unit suffix ("100.00 ms", "1.00 s", "5.73 min").
    /// </summary>
    public static string DsViewTimeSpanLabel(double seconds)
    {
        if (seconds <= 0)
        {
            return "0.00 s";
        }

        foreach (var (factor, suffix) in TimeUnits)
        {
            if (seconds >= factor * 0.999)
            {
                return (seconds / factor).ToString("0.00", CultureInfo.InvariantCulture) + " " + suffix;
            }
        }

        return (seconds * 1e9).ToString("0.00", CultureInfo.InvariantCulture) + " ns";
    }

    public static string FormatTimeSpan(double seconds)
    {
        if (seconds <= 0)
        {
            return "0 s";
        }

        foreach (var (factor, suffix) in TimeUnits)
        {
            if (seconds >= factor * 0.999)
            {
                var value = seconds / factor;
                return value.ToString(value >= 10 ? "0.##" : "0.00", CultureInfo.InvariantCulture) + " " + suffix;
            }
        }

        return (seconds * 1e9).ToString("0.##", CultureInfo.InvariantCulture) + " ns";
    }

    /// <summary>Parses strings such as "50 MHz", "1.00 ms" or "3.72 K Samples".</summary>
    public static double? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = 0.0;
        var unit = "";
        var digits = new System.Text.StringBuilder();
        foreach (var ch in text.Trim())
        {
            if (char.IsDigit(ch) || ch is '.' or ',' or '+' or '-')
            {
                if (unit.Length == 0)
                {
                    digits.Append(ch == ',' ? '.' : ch);
                }
            }
            else if (!char.IsWhiteSpace(ch))
            {
                unit += ch;
            }
        }

        if (!double.TryParse(digits.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return null;
        }

        unit = unit.ToLowerInvariant();
        var factor = unit switch
        {
            "t" => 1e12,
            "g" or "ghz" => 1e9,
            "m" or "mhz" => 1e6,
            "k" or "khz" => 1e3,
            "h" or "hr" or "hour" or "hours" => 3600,
            "min" or "mins" or "minute" or "minutes" => 60,
            "s" or "sec" or "secs" or "second" or "seconds" => 1,
            "ms" => 1e-3,
            "u" or "us" or "µs" => 1e-6,
            "n" or "ns" => 1e-9,
            "p" or "ps" => 1e-12,
            "f" or "fs" => 1e-15,
            "d" or "day" or "days" => 86400,
            _ => 1,
        };
        return value * factor;
    }

    /// <summary>Formats a frequency with DSView's label vocabulary ("50 MHz", "100 kHz").</summary>
    public static string DsViewFrequencyLabel(long hz)
    {
        if (hz >= 1_000_000)
        {
            return Trim(hz / 1_000_000.0) + " MHz";
        }

        if (hz >= 1_000)
        {
            return Trim(hz / 1_000.0) + " kHz";
        }

        return hz.ToString(CultureInfo.InvariantCulture) + " Hz";

        static string Trim(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static long NearestSupportedSampleRate(long requested, int channelMode, string? operationMode = "buffer")
    {
        // DSLogic Plus offers different channel/rate combinations in buffer and stream mode.
        // The runtime rejects combinations that do not apply, so the nearest supported rate is chosen first.
        var streamMode = string.Equals(operationMode, "stream", StringComparison.OrdinalIgnoreCase);
        var max = streamMode
            ? channelMode switch
            {
                <= 3 => 100_000_000L,
                <= 6 => 50_000_000L,
                <= 12 => 25_000_000L,
                _ => 20_000_000L,
            }
            : channelMode switch
            {
                <= 4 => 400_000_000L,
                <= 8 => 200_000_000L,
                _ => 100_000_000L,
            };

        long[] rates =
        [
            400_000_000, 200_000_000, 100_000_000, 50_000_000, 25_000_000, 20_000_000,
            10_000_000, 5_000_000, 4_000_000, 2_000_000, 1_000_000, 500_000, 400_000,
            200_000, 100_000, 50_000,
        ];

        foreach (var rate in rates)
        {
            if (rate <= requested && rate <= max)
            {
                return rate;
            }
        }

        return Math.Min(rates[^1], max);
    }
}

