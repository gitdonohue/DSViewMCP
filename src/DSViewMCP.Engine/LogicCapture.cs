using DSViewMCP.Contracts;
using System.Globalization;
using System.Text;

namespace DSViewMCP.Engine;

public sealed class CaptureFormatException(string message) : Exception(message);

public readonly record struct Transition(double TimeSeconds, int States);

public sealed class LogicCapture
{
    public const int MaxChannels = 16;
    private const int MaxRows = 20_000_000;

    private readonly double[][] _edgeTimes;
    private readonly bool[][] _edgeRising;
    private readonly int[] _edgeCounts;
    private readonly double[] _transitionTimes;

    private LogicCapture(
        long sampleRateHz,
        long sampleCount,
        string[] channelNames,
        Transition[] transitions,
        List<string> warnings)
    {
        SampleRateHz = sampleRateHz;
        SampleCount = sampleCount;
        ChannelNames = channelNames;
        Transitions = transitions;
        Warnings = warnings;

        var timeFromSamples = sampleRateHz > 0 && sampleCount > 0 ? (double)sampleCount / sampleRateHz : 0;
        var timeFromTransitions = transitions.Length > 0 ? transitions[^1].TimeSeconds : 0;
        DurationSeconds = Math.Max(timeFromSamples, timeFromTransitions);

        _transitionTimes = new double[transitions.Length];
        for (var i = 0; i < transitions.Length; i++)
        {
            _transitionTimes[i] = transitions[i].TimeSeconds;
        }

        var count = channelNames.Length;
        _edgeTimes = new double[count][];
        _edgeRising = new bool[count][];
        _edgeCounts = new int[count];

        var edgeTimes = new List<double>[count];
        var edgeRising = new List<bool>[count];
        for (var ch = 0; ch < count; ch++)
        {
            edgeTimes[ch] = [];
            edgeRising[ch] = [];
        }

        var previous = transitions.Length > 0 ? transitions[0].States : 0;
        for (var i = 1; i < transitions.Length; i++)
        {
            var current = transitions[i].States;
            var changed = previous ^ current;
            if (changed == 0)
            {
                previous = current;
                continue;
            }

            for (var ch = 0; ch < count; ch++)
            {
                var bit = 1 << ch;
                if ((changed & bit) != 0)
                {
                    edgeTimes[ch].Add(transitions[i].TimeSeconds);
                    edgeRising[ch].Add((current & bit) != 0);
                }
            }

            previous = current;
        }

        for (var ch = 0; ch < count; ch++)
        {
            _edgeTimes[ch] = [.. edgeTimes[ch]];
            _edgeRising[ch] = [.. edgeRising[ch]];
            _edgeCounts[ch] = _edgeTimes[ch].Length;
        }
    }

    public long SampleRateHz { get; }
    public long SampleCount { get; }
    public double DurationSeconds { get; }
    public string[] ChannelNames { get; }
    public int ChannelCount => ChannelNames.Length;
    public Transition[] Transitions { get; }
    public List<string> Warnings { get; }

    /// <summary>
    /// Builds a capture from a native acquisition's transition stream, without going through
    /// a CSV export. The first transition is forced to t=0 so flat captures still have a
    /// well-defined initial state.
    /// </summary>
    public static LogicCapture FromTransitions(
        long sampleRateHz,
        long sampleCount,
        int channelCount,
        IEnumerable<Transition> transitions,
        List<string>? warnings = null)
    {
        channelCount = Math.Clamp(channelCount, 1, MaxChannels);
        var names = Enumerable.Range(0, channelCount).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var ordered = transitions
            .OrderBy(t => t.TimeSeconds)
            .GroupBy(t => Math.Round(t.TimeSeconds, 12))
            .Select(g => g.Last())
            .ToList();

        if (ordered.Count == 0)
        {
            ordered.Add(new Transition(0, 0));
        }
        else if (ordered[0].TimeSeconds > 0)
        {
            ordered.Insert(0, new Transition(0, ordered[0].States));
        }

        return new LogicCapture(sampleRateHz, sampleCount, names, [.. ordered], warnings ?? []);
    }

    public static LogicCapture ParseCsv(string path, long? fallbackSampleRate = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);

        var warnings = new List<string>();
        double? headerRate = null;
        long headerSampleCount = 0;
        string? headerChannels = null;
        string[]? columnNames = null;
        var transitions = new List<Transition>(4096);
        var rowCount = 0;
        var channelCount = 0;
        var lastMask = -1;
        var lastTime = 0.0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0 || line[0] == ';')
            {
                if (line.StartsWith("; Sample rate:", StringComparison.OrdinalIgnoreCase))
                {
                    headerRate = SiUnits.Parse(line["; Sample rate:".Length..]);
                }
                else if (line.StartsWith("; Sample count:", StringComparison.OrdinalIgnoreCase))
                {
                    headerSampleCount = ParseSampleCount(line["; Sample count:".Length..]);
                }
                else if (line.StartsWith("; Channels", StringComparison.OrdinalIgnoreCase))
                {
                    headerChannels = line;
                }

                continue;
            }

            if (columnNames is null)
            {
                var header = SplitCsv(line);
                if (header.Length < 2)
                {
                    throw new CaptureFormatException("This CSV does not look like a DSView logic export: the header has no channel columns.");
                }

                channelCount = Math.Min(header.Length - 1, MaxChannels);
                if (header.Length - 1 > MaxChannels)
                {
                    warnings.Add($"The file contains {header.Length - 1} channels; only the first {MaxChannels} were imported.");
                }

                columnNames = new string[channelCount];
                for (var i = 0; i < channelCount; i++)
                {
                    var name = header[i + 1].Trim().Trim('"');
                    columnNames[i] = string.IsNullOrWhiteSpace(name) ? i.ToString(CultureInfo.InvariantCulture) : name;
                }

                if (!header[0].Contains("Time", StringComparison.OrdinalIgnoreCase) && !double.TryParse(header[0], out _))
                {
                    throw new CaptureFormatException($"Unexpected CSV header '{header[0]}'. Expected a Time(s) column.");
                }

                continue;
            }

            if (++rowCount > MaxRows)
            {
                throw new CaptureFormatException($"The CSV has more than {MaxRows:N0} rows, which is more than this app can safely load. Capture a shorter window or a lower sample rate.");
            }

            var parts = SplitCsv(line);
            if (parts.Length < 2)
            {
                continue;
            }

            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
            {
                continue;
            }

            var mask = 0;
            for (var i = 0; i < channelCount; i++)
            {
                var value = i + 1 < parts.Length ? parts[i + 1].Trim() : "0";
                if (value.Length > 0 && value[0] is '1' or 'h' or 'H' or 't' or 'T')
                {
                    mask |= 1 << i;
                }
            }

            if (lastMask < 0)
            {
                if (time > 0)
                {
                    transitions.Add(new Transition(0, mask));
                }

                transitions.Add(new Transition(time, mask));
                lastMask = mask;
                lastTime = time;
                continue;
            }

            if (mask == lastMask)
            {
                continue;
            }

            if (time < lastTime)
            {
                // Keep the file's order; a decreasing timestamp means the export is corrupt. Stop here
                // rather than fabricating a misleading waveform.
                warnings.Add($"Ignoring a row at {time}s because it is earlier than the previous row ({lastTime}s).");
                continue;
            }

            if (Math.Abs(time - lastTime) < 1e-15)
            {
                transitions[^1] = new Transition(time, mask);
            }
            else
            {
                transitions.Add(new Transition(time, mask));
            }

            lastMask = mask;
            lastTime = time;
        }

        if (columnNames is null)
        {
            throw new CaptureFormatException("The CSV file is empty.");
        }

        if (transitions.Count == 0)
        {
            // DSView can export a completely flat capture as a single line. If even that is missing,
            // there is nothing to analyze.
            throw new CaptureFormatException("The CSV file contains no samples.");
        }

        var rate = (long)Math.Round(headerRate ?? fallbackSampleRate ?? 0);
        if (rate <= 0)
        {
            warnings.Add("The sample rate was not present in the file. Timing-based analysis and decoding need a sample rate.");
        }

        _ = headerChannels;
        var sampleCount = headerSampleCount > 0
            ? headerSampleCount
            : (rate > 0 ? (long)Math.Round(transitions[^1].TimeSeconds * rate) : 0);

        return new LogicCapture(rate, sampleCount, columnNames, [.. transitions], warnings);
    }

    private static string[] SplitCsv(string line)
    {
        // DSView uses simple comma-separated values, but tolerate whitespace and quoted headers.
        if (!line.Contains('"'))
        {
            return line.Split(',');
        }

        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }

        result.Add(sb.ToString());
        return [.. result];
    }

    private static long ParseSampleCount(string text)
    {
        var trimmed = text.Trim();
        var end = 0;
        while (end < trimmed.Length && (char.IsDigit(trimmed[end]) || trimmed[end] is '.' or ','))
        {
            end++;
        }

        if (!double.TryParse(trimmed[..end].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return 0;
        }

        var multiplier = 1.0;
        var rest = trimmed[end..].Trim().ToLowerInvariant();
        if (rest.StartsWith('k'))
        {
            multiplier = 1e3;
        }
        else if (rest.StartsWith('m'))
        {
            multiplier = 1e6;
        }
        else if (rest.StartsWith('g'))
        {
            multiplier = 1e9;
        }

        return (long)Math.Round(value * multiplier);
    }

    public int GetState(int channel, double timeSeconds)
    {
        if (Transitions.Length == 0)
        {
            return 0;
        }

        var low = 0;
        var high = Transitions.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) >> 1;
            if (Transitions[mid].TimeSeconds <= timeSeconds)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return (Transitions[low].States >> channel) & 1;
    }

    public bool IsHigh(int channel, double timeSeconds) => GetState(channel, timeSeconds) != 0;

    public IReadOnlyList<double> GetEdgeTimes(int channel) => _edgeTimes[channel];

    public IReadOnlyList<bool> GetEdgeDirections(int channel) => _edgeRising[channel];

    public int GetEdgeCount(int channel) => _edgeCounts[channel];

    public ChannelMetrics ComputeMetrics(int channel, double? start = null, double? end = null, int? maxPulses = null)
    {
        var windowStart = Math.Max(0, start ?? 0);
        var windowEnd = Math.Min(DurationSeconds, end ?? DurationSeconds);
        if (windowEnd < windowStart)
        {
            (windowStart, windowEnd) = (windowEnd, windowStart);
        }

        var metrics = new ChannelMetrics
        {
            Index = channel,
            InitialState = GetState(channel, windowStart),
            FinalState = GetState(channel, windowEnd),
        };

        var edgeTimes = _edgeTimes[channel];
        var edgeRising = _edgeRising[channel];
        var firstRising = -1.0;
        var lastRising = -1.0;
        long rising = 0, falling = 0;

        // Edges in (start, end] so a pulse that starts exactly at the window boundary is included.
        var lo = LowerBound(edgeTimes, windowStart);
        var hi = LowerBound(edgeTimes, windowEnd);
        for (var i = lo; i < hi; i++)
        {
            var t = edgeTimes[i];
            if (t <= windowStart)
            {
                continue;
            }

            if (t > windowEnd)
            {
                break;
            }

            if (edgeRising[i])
            {
                rising++;
                if (firstRising < 0)
                {
                    firstRising = t;
                }

                lastRising = t;
            }
            else
            {
                falling++;
            }
        }

        metrics.RisingEdges = rising;
        metrics.FallingEdges = falling;
        metrics.EdgeCount = rising + falling;

        if (rising >= 2 && lastRising > firstRising)
        {
            var period = (lastRising - firstRising) / (rising - 1);
            metrics.PeriodSeconds = period;
            metrics.FrequencyHz = 1.0 / period;
        }

        // Integrate high time across the window.
        var highSeconds = 0.0;
        var cursor = windowStart;
        var state = metrics.InitialState != 0;
        var pulseStart = (double?)null;
        var pulseDurations = new List<double>();

        for (var i = lo; i < hi; i++)
        {
            var t = edgeTimes[i];
            if (t <= windowStart)
            {
                continue;
            }

            if (t > windowEnd)
            {
                break;
            }

            if (state)
            {
                highSeconds += t - cursor;
            }

            if (pulseStart is not null)
            {
                pulseDurations.Add(t - pulseStart.Value);
            }

            pulseStart = t;
            state = edgeRising[i];
            cursor = t;
        }

        if (state)
        {
            highSeconds += windowEnd - cursor;
        }

        if (pulseStart is not null)
        {
            pulseDurations.Add(windowEnd - pulseStart.Value);
        }

        var total = windowEnd - windowStart;
        if (total > 0)
        {
            metrics.DutyCycle = highSeconds / total;
        }

        if (pulseDurations.Count > 0)
        {
            metrics.MinPulseWidthSeconds = pulseDurations[0];
            metrics.MaxPulseWidthSeconds = pulseDurations[0];
            double sum = 0;
            foreach (var width in pulseDurations)
            {
                metrics.MinPulseWidthSeconds = Math.Min(metrics.MinPulseWidthSeconds!.Value, width);
                metrics.MaxPulseWidthSeconds = Math.Max(metrics.MaxPulseWidthSeconds!.Value, width);
                sum += width;
            }

            metrics.AveragePulseWidthSeconds = sum / pulseDurations.Count;
        }

        if (maxPulses is > 0)
        {
            var pulses = new List<PulseSummary>();
            var pStart = windowStart;
            var pState = metrics.InitialState != 0;
            for (var i = lo; i < hi && pulses.Count < maxPulses; i++)
            {
                var t = edgeTimes[i];
                if (t <= windowStart || t > windowEnd)
                {
                    continue;
                }

                pulses.Add(new PulseSummary { StartSeconds = pStart, DurationSeconds = t - pStart, State = pState ? 1 : 0 });
                pStart = t;
                pState = edgeRising[i];
            }

            if (pulses.Count < maxPulses && pStart < windowEnd)
            {
                pulses.Add(new PulseSummary { StartSeconds = pStart, DurationSeconds = windowEnd - pStart, State = pState ? 1 : 0 });
            }

            metrics.Pulses = [.. pulses];
        }

        return metrics;
    }

    public CaptureSummary BuildSummary(string id, string directory, string csvPath, string device, string operationMode, int channelMode)
    {
        var channels = new ChannelSummary[ChannelCount];
        long edges = 0;
        for (var ch = 0; ch < ChannelCount; ch++)
        {
            var metrics = ComputeMetrics(ch);
            channels[ch] = new ChannelSummary
            {
                Index = ch,
                Edges = metrics.EdgeCount,
                RisingEdges = metrics.RisingEdges,
                FallingEdges = metrics.FallingEdges,
                InitialState = metrics.InitialState,
                FinalState = metrics.FinalState,
                FrequencyHz = metrics.FrequencyHz,
                DutyCycle = metrics.DutyCycle,
            };
            edges += metrics.EdgeCount;
        }

        return new CaptureSummary
        {
            Id = id,
            CreatedAt = DateTimeOffset.Now,
            Device = device,
            OperationMode = operationMode,
            ChannelMode = channelMode,
            ChannelCount = ChannelCount,
            SampleRateHz = SampleRateHz,
            SampleRateLabel = SampleRateHz > 0 ? SiUnits.FormatFrequency(SampleRateHz) : "unknown",
            DurationMs = DurationSeconds * 1000,
            SampleCount = SampleCount,
            TransitionCount = Transitions.Length,
            EdgeCount = edges,
            Directory = directory,
            CsvPath = csvPath,
            Channels = channels,
            Warnings = [.. Warnings],
        };
    }

    public PreviewTransition[] BuildPreview(int maxPoints, double? start = null, double? end = null)
    {
        if (Transitions.Length == 0 || maxPoints <= 0)
        {
            return [];
        }

        var windowStart = Math.Max(0, start ?? 0);
        var windowEnd = Math.Min(DurationSeconds, end ?? DurationSeconds);
        var lo = LowerBound(_transitionTimes, windowStart);
        if (lo > 0)
        {
            lo--;
        }

        var hi = LastIndexAtOrBefore(_transitionTimes, windowEnd);
        if (hi < lo)
        {
            return [];
        }

        var count = hi - lo + 1;
        if (count <= maxPoints)
        {
            var direct = new PreviewTransition[count];
            for (var i = 0; i < count; i++)
            {
                var t = Transitions[lo + i];
                direct[i] = new PreviewTransition { TimeSeconds = t.TimeSeconds, States = t.States };
            }

            return direct;
        }

        var step = (double)count / maxPoints;
        var result = new PreviewTransition[maxPoints];
        for (var i = 0; i < maxPoints; i++)
        {
            var index = lo + (int)Math.Round(i * (count - 1) / (double)(maxPoints - 1));
            var t = Transitions[index];
            result[i] = new PreviewTransition { TimeSeconds = t.TimeSeconds, States = t.States };
        }

        return result;
    }

    private static int LowerBound(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var mid = (low + high) >> 1;
            if (values[mid] < target)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private static int LastIndexAtOrBefore(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var mid = (low + high) >> 1;
            if (values[mid] <= target + 1e-15)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low - 1;
    }
}

