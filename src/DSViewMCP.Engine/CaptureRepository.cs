using System.Collections.Concurrent;
using System.Text.Json;
using DSViewMCP.Contracts;

namespace DSViewMCP.Engine;

public sealed class CaptureRecord
{
    public required CaptureSummary Summary { get; init; }
    public required LogicCapture Capture { get; init; }
}

public sealed class CaptureRepository
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAt, CaptureRecord Record)> _cache = new();
    private readonly object _ioLock = new();

    public CaptureRepository(string rootDirectory)
    {
        RootDirectory = rootDirectory;
    }

    public string RootDirectory { get; private set; }

    public void SetRootDirectory(string directory)
    {
        RootDirectory = directory;
        _cache.Clear();
    }
    public IReadOnlyList<CaptureSummary> List(int limit = 100)
    {
        if (!Directory.Exists(RootDirectory))
        {
            return [];
        }

        var result = new List<CaptureSummary>();
        foreach (var dir in Directory.EnumerateDirectories(RootDirectory).OrderByDescending(d => d))
        {
            var metadata = Path.Combine(dir, "capture.json");
            if (!File.Exists(metadata))
            {
                continue;
            }

            try
            {
                var summary = JsonSerializer.Deserialize<CaptureSummary>(File.ReadAllText(metadata), JsonDefaults.Wire);
                if (summary is not null)
                {
                    result.Add(summary);
                }
            }
            catch
            {
                // A broken capture directory should not prevent the other captures from listing.
            }

            if (result.Count >= limit)
            {
                break;
            }
        }

        return result;
    }

    public CaptureSummary? GetLatestSummary() => List(1).FirstOrDefault();

    public CaptureRecord Load(string id)
    {
        var dir = GetCaptureDirectory(id);
        var metadataPath = Path.Combine(dir, "capture.json");
        if (!File.Exists(metadataPath))
        {
            throw new CaptureFormatException($"Capture '{id}' was not found.");
        }

        if (_cache.TryGetValue(id, out var cached) && File.Exists(Path.Combine(dir, "capture.csv")))
        {
            return cached.Record;
        }

        var summary = JsonSerializer.Deserialize<CaptureSummary>(File.ReadAllText(metadataPath), JsonDefaults.Wire)
                      ?? throw new CaptureFormatException($"The metadata for capture '{id}' is invalid.");
        var csvPath = Path.Combine(dir, "capture.csv");
        if (!File.Exists(csvPath))
        {
            throw new CaptureFormatException($"Capture '{id}' has no capture.csv file.");
        }

        // Resolve paths so callers never see stale absolute paths after the folder is moved.
        summary.Directory = dir;
        summary.CsvPath = csvPath;
        if (!string.IsNullOrWhiteSpace(summary.VcdPath))
        {
            var vcd = Path.Combine(dir, Path.GetFileName(summary.VcdPath));
            summary.VcdPath = File.Exists(vcd) ? vcd : null;
        }

        var capture = LogicCapture.ParseCsv(csvPath, summary.SampleRateHz > 0 ? summary.SampleRateHz : null);
        var record = new CaptureRecord { Summary = summary, Capture = capture };
        _cache[id] = (DateTimeOffset.Now, record);

        // Keep the cache bounded.
        foreach (var stale in _cache.OrderBy(kv => kv.Value.LoadedAt).Take(Math.Max(0, _cache.Count - 6)))
        {
            _cache.TryRemove(stale.Key, out _);
        }

        return record;
    }

    public CaptureRecord SaveNativeCapture(
        LogicCapture capture,
        CaptureRequest request,
        string device,
        string operationMode,
        int channelMode,
        bool rle,
        string[]? additionalWarnings = null)
    {
        lock (_ioLock)
        {
            var id = BuildId(device, channelMode);
            var unique = 2;
            while (Directory.Exists(GetCaptureDirectory(id)))
            {
                id = $"{BuildId(device, channelMode)}-{unique++}";
            }

            var dir = GetCaptureDirectory(id);
            Directory.CreateDirectory(dir);
            var csvPath = Path.Combine(dir, "capture.csv");
            CaptureExporter.WriteCsv(capture, csvPath);

            var summary = capture.BuildSummary(id, dir, csvPath, device, operationMode, channelMode);
            summary.Rle = rle;
            summary.Label = request.Label;
            summary.Notes = request.Notes;
            summary.CreatedAt = DateTimeOffset.Now;
            summary.SampleRateHz = capture.SampleRateHz;
            summary.SampleRateLabel = capture.SampleRateHz > 0 ? SiUnits.FormatFrequency(capture.SampleRateHz) : "unknown";
            if (additionalWarnings is { Length: > 0 })
            {
                summary.Warnings = [.. summary.Warnings, .. additionalWarnings];
            }

            SaveSummary(summary);
            var record = new CaptureRecord { Summary = summary, Capture = capture };
            _cache[id] = (DateTimeOffset.Now, record);
            return record;
        }
    }

    public ExportResult Export(string id, ExportRequest request)
    {
        var record = Load(id);
        var dir = record.Summary.Directory;
        var format = (request.Format ?? "vcd").Trim().ToLowerInvariant();
        var path = string.IsNullOrWhiteSpace(request.OutputPath)
            ? Path.Combine(dir, $"capture.{format}")
            : Environment.ExpandEnvironmentVariables(request.OutputPath);

        var result = CaptureExporter.Export(
            record.Capture,
            id,
            format,
            path,
            request.Channels,
            record.Summary.Label ?? record.Summary.Id,
            request.ImageWidth);
        if (format == "vcd")
        {
            record.Summary.VcdPath = path;
            SaveSummary(record.Summary);
        }

        return result;
    }

    public void Delete(string id)
    {
        var dir = GetCaptureDirectory(id);
        if (!Directory.Exists(dir))
        {
            throw new CaptureFormatException($"Capture '{id}' was not found.");
        }

        Directory.Delete(dir, recursive: true);
        _cache.TryRemove(id, out _);
    }

    public string GetCaptureDirectory(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..", StringComparison.Ordinal))
        {
            throw new CaptureFormatException($"Invalid capture id '{id}'.");
        }

        return Path.Combine(RootDirectory, id);
    }

    private void SaveSummary(CaptureSummary summary)
    {
        Directory.CreateDirectory(summary.Directory);
        var path = Path.Combine(summary.Directory, "capture.json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(summary, JsonDefaults.Pretty));
        File.Move(temp, path, overwrite: true);
    }

    private static string BuildId(string device, int channelMode)
    {
        var slug = new string(device.ToLowerInvariant().Where(char.IsLetterOrDigit).Take(18).ToArray());
        if (slug.Length == 0)
        {
            slug = "capture";
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return $"{stamp}-{slug}-{channelMode}ch";
    }
}



