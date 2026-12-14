using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DSViewMCP.Contracts;

namespace DSViewMCP.Engine;

public static class CaptureExporter
{
    public static ExportResult Export(
        LogicCapture capture,
        string captureId,
        string format,
        string path,
        int[]? channels = null,
        string? title = null,
        int? imageWidth = null)
    {
        format = format.Trim().ToLowerInvariant();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var width = imageWidth ?? CaptureImageExporter.DefaultWidth;
        string? generatedSvg = null;
        switch (format)
        {
            case "vcd":
                WriteVcd(capture, path, channels);
                break;
            case "csv":
                WriteCsv(capture, path, channels);
                break;
            case "json":
                WriteJson(capture, path, channels);
                break;
            case "dsl":
                WriteDsView(capture, path);
                break;
            case "svg":
                CaptureImageExporter.WriteSvg(capture, path, width, channels, title ?? captureId);
                generatedSvg = path;
                break;
            case "png":
                var svgPath = Path.ChangeExtension(path, ".svg");
                CaptureImageExporter.WriteSvg(capture, svgPath, width, channels, title ?? captureId);
                CaptureImageExporter.WritePngFromSvg(svgPath, path, width);
                generatedSvg = svgPath;
                break;
            default:
                throw new CaptureFormatException($"Unsupported export format '{format}'. Use vcd, csv, json, dsl, svg or png.");
        }

        return new ExportResult
        {
            CaptureId = captureId,
            Format = format,
            Path = path,
            Bytes = new FileInfo(path).Length,
            SvgPath = generatedSvg,
        };
    }

    public static void WriteVcd(LogicCapture capture, string path, int[]? channels = null)
    {
        var selected = channels is { Length: > 0 }
            ? channels.Distinct().Where(c => c >= 0 && c < capture.ChannelCount).ToArray()
            : Enumerable.Range(0, capture.ChannelCount).ToArray();

        if (selected.Length == 0)
        {
            throw new CaptureFormatException("No valid channels were selected.");
        }

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("$date");
        writer.WriteLine($"  {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        writer.WriteLine("$end");
        writer.WriteLine("$version");
        writer.WriteLine("  DSView MCP");
        writer.WriteLine("$end");
        writer.WriteLine("$comment");
        writer.WriteLine($"  Capture {capture.DurationSeconds * 1e3:0.###} ms at {SiUnits.FormatFrequency(capture.SampleRateHz)}");
        writer.WriteLine("$end");
        writer.WriteLine("$timescale 1 ns $end");
        writer.WriteLine("$scope module logic $end");

        var ids = new char[selected.Length];
        for (var i = 0; i < selected.Length; i++)
        {
            ids[i] = (char)(33 + i);
            var name = selected[i] < capture.ChannelNames.Length ? capture.ChannelNames[selected[i]] : selected[i].ToString(CultureInfo.InvariantCulture);
            writer.WriteLine($"$var wire 1 {ids[i]} ch{selected[i]}_{SanitizeName(name)} $end");
        }

        writer.WriteLine("$upscope $end");
        writer.WriteLine("$enddefinitions $end");
        writer.WriteLine("#0");
        writer.WriteLine("$dumpvars");

        var previous = new int[selected.Length];
        var first = capture.Transitions.Length > 0 ? capture.Transitions[0].States : 0;
        for (var i = 0; i < selected.Length; i++)
        {
            previous[i] = (first >> selected[i]) & 1;
            writer.WriteLine($"{previous[i]}{ids[i]}");
        }

        writer.WriteLine("$end");

        long lastTick = 0;
        for (var t = 1; t < capture.Transitions.Length; t++)
        {
            var transition = capture.Transitions[t];
            var tick = (long)Math.Round(transition.TimeSeconds * 1e9);
            if (tick <= lastTick)
            {
                tick = lastTick + 1;
            }

            lastTick = tick;
            writer.WriteLine($"#{tick}");
            for (var i = 0; i < selected.Length; i++)
            {
                var value = (transition.States >> selected[i]) & 1;
                if (value != previous[i])
                {
                    previous[i] = value;
                    writer.WriteLine($"{value}{ids[i]}");
                }
            }
        }
    }

    public static void WriteCsv(LogicCapture capture, string path, int[]? channels = null)
    {
        var selected = channels is { Length: > 0 }
            ? channels.Distinct().Where(c => c >= 0 && c < capture.ChannelCount).ToArray()
            : Enumerable.Range(0, capture.ChannelCount).ToArray();

        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine($"; CSV, generated by DSView MCP {DateTimeOffset.Now:u}");
        writer.WriteLine($"; Sample rate: {(capture.SampleRateHz > 0 ? SiUnits.FormatFrequency(capture.SampleRateHz) : "unknown")}");
        writer.WriteLine($"; Sample count: {capture.SampleCount} Samples");
        writer.WriteLine($"; Channels ({selected.Length}/{capture.ChannelCount})");
        writer.Write("Time(s)");
        foreach (var ch in selected)
        {
            writer.Write(',');
            writer.Write(ch);
        }

        writer.WriteLine();
        foreach (var transition in capture.Transitions)
        {
            writer.Write(transition.TimeSeconds.ToString("0.000000000", CultureInfo.InvariantCulture));
            foreach (var ch in selected)
            {
                writer.Write(',');
                writer.Write((transition.States >> ch) & 1);
            }

            writer.WriteLine();
        }
    }

    private static void WriteJson(LogicCapture capture, string path, int[]? channels)
    {
        var selected = channels is { Length: > 0 }
            ? channels.Distinct().Where(c => c >= 0 && c < capture.ChannelCount).ToArray()
            : Enumerable.Range(0, capture.ChannelCount).ToArray();

        var document = new
        {
            format = "dsview-mcp-capture",
            version = 1,
            sampleRateHz = capture.SampleRateHz,
            sampleCount = capture.SampleCount,
            durationSeconds = capture.DurationSeconds,
            channels = selected,
            channelNames = selected.Select(c => capture.ChannelNames[c]).ToArray(),
            transitions = capture.Transitions.Select(t => new
            {
                t = t.TimeSeconds,
                states = Convert.ToString(t.States, 2).PadLeft(capture.ChannelCount, '0'),
            }).ToArray(),
        };

        File.WriteAllText(path, JsonSerializer.Serialize(document, JsonDefaults.Pretty), new UTF8Encoding(false));
    }

    /// <summary>
    /// Writes a DSView .dsl file (a zip containing a header and one bit-packed data entry
    /// per channel per 512 KiB block) so the capture opens in the DSView viewer.
    /// </summary>
    public static void WriteDsView(LogicCapture capture, string path, DateTimeOffset? createdAt = null)
    {
        var channelCount = Math.Clamp(capture.ChannelCount, 1, 16);
        var sampleCount = capture.SampleCount;
        if (sampleCount <= 0)
        {
            throw new CaptureFormatException("The capture has no samples to export.");
        }

        const int samplesPerBlock = 65536 * 8;
        var blockCount = checked((int)((sampleCount + samplesPerBlock - 1) / samplesPerBlock));
        var runs = BuildRuns(capture, channelCount, sampleCount);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);

        var header = new StringBuilder();
        header.AppendLine("[version]");
        header.AppendLine("version = 2");
        header.AppendLine();
        header.AppendLine("[header]");
        header.AppendLine("driver = DSLogic");
        header.AppendLine("device mode = 0");
        header.AppendLine("capturefile = data");
        header.AppendLine($"total samples = {sampleCount}");
        header.AppendLine($"total probes = {channelCount}");
        header.AppendLine($"total blocks = {blockCount}");
        header.AppendLine($"samplerate = {(capture.SampleRateHz > 0 ? SiUnits.FormatFrequency(capture.SampleRateHz) : "1 MHz")}");
        header.AppendLine($"trigger time = {(createdAt ?? DateTimeOffset.Now).ToUnixTimeMilliseconds()}");
        header.AppendLine("trigger pos = 0");
        for (var channel = 0; channel < channelCount; channel++)
        {
            header.AppendLine($"probe{channel} = {channel}");
        }

        using (var writer = new StreamWriter(archive.CreateEntry("header", CompressionLevel.Fastest).Open(), new UTF8Encoding(false)))
        {
            writer.Write(header.ToString());
        }

        for (var channel = 0; channel < channelCount; channel++)
        {
            var channelRuns = runs[channel];
            var runIndex = 0;
            for (var block = 0; block < blockCount; block++)
            {
                var blockStart = (long)block * samplesPerBlock;
                var count = (int)Math.Min(samplesPerBlock, sampleCount - blockStart);
                var bytes = new byte[(count + 7) / 8];

                while (runIndex < channelRuns.Count && channelRuns[runIndex].EndSample <= blockStart)
                {
                    runIndex++;
                }

                var position = blockStart;
                var index = runIndex;
                var blockEnd = blockStart + count;
                while (position < blockEnd)
                {
                    if (index >= channelRuns.Count)
                    {
                        throw new CaptureFormatException(
                            $"DSL export run mismatch at channel {channel}, block {block}, position {position}, block end {blockEnd}, runs {channelRuns.Count}, run index {index}.");
                    }

                    var run = channelRuns[index];
                    var end = Math.Min(run.EndSample, blockEnd);
                    FillBits(bytes, position - blockStart, end - blockStart, run.State != 0);
                    position = end;
                    if (end >= run.EndSample)
                    {
                        index++;
                    }
                }

                runIndex = index;
                using var stream = archive.CreateEntry($"L-{channel}/{block}", CompressionLevel.Fastest).Open();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
    }

    private static void FillBits(byte[] bytes, long start, long end, bool high)
    {
        if (end <= start)
        {
            return;
        }

        var startByte = (int)(start >> 3);
        var endByteExclusive = (int)((end + 7) >> 3);
        if ((start & 7) != 0)
        {
            var mask = (byte)(0xFF << (int)(start & 7));
            if (high)
            {
                bytes[startByte] |= mask;
            }
            else
            {
                bytes[startByte] &= (byte)~mask;
            }
        }

        if ((end & 7) != 0)
        {
            var index = endByteExclusive - 1;
            var mask = (byte)((1 << (int)(end & 7)) - 1);
            if (high)
            {
                bytes[index] |= mask;
            }
            else
            {
                bytes[index] &= (byte)~mask;
            }
        }

        var fullStart = (int)((start + 7) >> 3);
        var fullEnd = (int)(end >> 3);
        if (fullEnd > fullStart)
        {
            Array.Fill(bytes, high ? (byte)0xFF : (byte)0x00, fullStart, fullEnd - fullStart);
        }
    }

    private static List<Run>[] BuildRuns(LogicCapture capture, int channelCount, long sampleCount)
    {
        var runs = new List<Run>[channelCount];
        for (var channel = 0; channel < channelCount; channel++)
        {
            runs[channel] = [];
        }

        if (capture.Transitions.Length == 0)
        {
            for (var channel = 0; channel < channelCount; channel++)
            {
                runs[channel].Add(new Run(0, sampleCount, 0));
            }

            return runs;
        }

        var sampleRate = capture.SampleRateHz > 0 ? capture.SampleRateHz : 1;
        for (var channel = 0; channel < channelCount; channel++)
        {
            var state = (capture.Transitions[0].States >> channel) & 1;
            long runStart = 0;
            for (var i = 1; i < capture.Transitions.Length; i++)
            {
                var transition = capture.Transitions[i];
                var sample = (long)Math.Round(transition.TimeSeconds * sampleRate);
                sample = Math.Clamp(sample, 0, sampleCount);
                var nextState = (transition.States >> channel) & 1;
                if (sample <= runStart)
                {
                    state = nextState;
                    continue;
                }

                if (nextState == state)
                {
                    continue;
                }

                runs[channel].Add(new Run(runStart, sample, state));
                runStart = sample;
                state = nextState;
            }

            if (runStart < sampleCount)
            {
                runs[channel].Add(new Run(runStart, sampleCount, state));
            }
        }

        return runs;
    }

    private readonly record struct Run(long StartSample, long EndSample, int State);

    private static string SanitizeName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        }

        return sb.ToString();
    }
}
