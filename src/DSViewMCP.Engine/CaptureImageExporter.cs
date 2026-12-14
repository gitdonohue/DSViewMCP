using System.Globalization;
using System.Net;
using System.Text;
using SkiaSharp;
using Svg.Skia;

namespace DSViewMCP.Engine;

/// <summary>
/// Draws a capture as a standalone SVG waveform and rasterizes that SVG to PNG.
/// The exporter deliberately writes the SVG first so both formats share one layout.
/// </summary>
public static class CaptureImageExporter
{
    public const int DefaultWidth = 1600;
    private const double LeftMargin = 92;
    private const double RightMargin = 32;
    private const double HeaderHeight = 98;
    private const double FooterHeight = 30;
    private const double RowHeight = 64;
    private const double Amplitude = 17;

    private static readonly string[] Palette =
    [
        "#38d1ff",
        "#ffb74d",
        "#63e699",
        "#b48cff",
        "#78aaff",
        "#ff6e82",
        "#ff8c50",
        "#5adcd2",
    ];

    public static void WriteSvg(
        LogicCapture capture,
        string path,
        int width = DefaultWidth,
        int[]? channels = null,
        string? title = null)
    {
        width = Math.Clamp(width, 640, 8192);
        var selected = SelectChannels(capture, channels);
        if (selected.Length == 0)
        {
            throw new CaptureFormatException("No valid channels were selected.");
        }

        var height = (int)Math.Ceiling(HeaderHeight + selected.Length * RowHeight + FooterHeight);
        var plotLeft = LeftMargin;
        var plotRight = width - RightMargin;
        var plotWidth = Math.Max(1, plotRight - plotLeft);
        var plotTop = HeaderHeight;
        var duration = Math.Max(capture.DurationSeconds, 1e-12);
        var sb = new StringBuilder(16_384);

        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">\n");
        sb.Append("  <rect width=\"100%\" height=\"100%\" fill=\"#ffffff\"/>\n");
        sb.Append("  <g font-family=\"Segoe UI, Arial, sans-serif\">\n");

        var heading = string.IsNullOrWhiteSpace(title) ? "Logic capture" : title.Trim();
        sb.Append(CultureInfo.InvariantCulture, $"    <text x=\"32\" y=\"38\" font-size=\"22\" font-weight=\"600\" fill=\"#111827\">{Escape(heading)}</text>\n");

        var subtitle = $"{(capture.SampleRateHz > 0 ? SiUnits.FormatFrequency(capture.SampleRateHz) : "unknown rate")}  ·  {FormatDuration(duration)}  ·  {capture.ChannelCount} channels  ·  {capture.SampleCount:N0} samples";
        sb.Append(CultureInfo.InvariantCulture, $"    <text x=\"32\" y=\"64\" font-size=\"13\" fill=\"#6b7280\">{Escape(subtitle)}</text>\n");

        // Time grid and labels.
        for (var i = 0; i <= 4; i++)
        {
            var fraction = i / 4.0;
            var x = plotLeft + plotWidth * fraction;
            sb.Append(CultureInfo.InvariantCulture, $"    <line x1=\"{Format(x)}\" y1=\"{Format(plotTop - 8)}\" x2=\"{Format(x)}\" y2=\"{Format(plotTop + selected.Length * RowHeight)}\" stroke=\"#eef1f5\" stroke-width=\"1\"/>\n");
            var label = FormatAxis(fraction * duration, duration);
            var anchor = i == 0 ? "start" : i == 4 ? "end" : "middle";
            sb.Append(CultureInfo.InvariantCulture, $"    <text x=\"{Format(x)}\" y=\"{Format(plotTop - 16)}\" font-size=\"10\" fill=\"#9ca3af\" text-anchor=\"{anchor}\">{Escape(label)}</text>\n");
        }

        for (var row = 0; row < selected.Length; row++)
        {
            var channel = selected[row];
            var color = Palette[row % Palette.Length];
            var rowTop = plotTop + row * RowHeight;
            var highY = rowTop + RowHeight / 2 - Amplitude;
            var lowY = rowTop + RowHeight / 2 + Amplitude;
            var label = capture.ChannelNames.Length > channel && !string.IsNullOrWhiteSpace(capture.ChannelNames[channel])
                ? capture.ChannelNames[channel]
                : $"CH {channel}";

            sb.Append(CultureInfo.InvariantCulture, $"    <text x=\"{Format(plotLeft - 12)}\" y=\"{Format(rowTop + RowHeight / 2 + 4)}\" font-size=\"12\" font-weight=\"600\" fill=\"{color}\" text-anchor=\"end\">{Escape(label)}</text>\n");
            sb.Append(CultureInfo.InvariantCulture, $"    <line x1=\"{Format(plotLeft)}\" y1=\"{Format(lowY + 2)}\" x2=\"{Format(plotRight)}\" y2=\"{Format(lowY + 2)}\" stroke=\"#eef1f5\" stroke-width=\"1\"/>\n");

            var points = BuildPoints(capture, channel, duration, plotLeft, plotWidth, highY, lowY);
            if (points.Length == 0)
            {
                continue;
            }

            sb.Append(CultureInfo.InvariantCulture, $"    <polyline points=\"{points}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>\n");
        }

        // A small footer anchors the rendering without making the image feel like an app screenshot.
        sb.Append(CultureInfo.InvariantCulture, $"    <text x=\"32\" y=\"{height - 10}\" font-size=\"10\" fill=\"#c3c8d2\">Generated by DSView MCP</text>\n");
        sb.Append("  </g>\n");
        sb.Append("</svg>\n");

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public static void WritePngFromSvg(string svgPath, string pngPath, int width = DefaultWidth)
    {
        width = Math.Clamp(width, 640, 8192);
        using var svg = new SKSvg();
        svg.Load(svgPath);
        var picture = svg.Picture ?? throw new CaptureFormatException("The generated SVG could not be rendered.");
        var sourceWidth = Math.Max(1, picture.CullRect.Width);
        var sourceHeight = Math.Max(1, picture.CullRect.Height);
        var scale = width / sourceWidth;
        var height = Math.Max(1, (int)Math.Ceiling(sourceHeight * scale));
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);

        Directory.CreateDirectory(Path.GetDirectoryName(pngPath) ?? ".");
        using var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale((float)scale);
        canvas.DrawPicture(picture);
        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data is null)
        {
            throw new CaptureFormatException("The PNG encoder returned no data.");
        }

        using var stream = new FileStream(pngPath, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(stream);
    }

    private static int[] SelectChannels(LogicCapture capture, int[]? channels)
    {
        var selected = channels is { Length: > 0 }
            ? channels.Distinct().Where(c => c >= 0 && c < capture.ChannelCount).ToArray()
            : Enumerable.Range(0, capture.ChannelCount).ToArray();
        return selected;
    }

    private static string BuildPoints(
        LogicCapture capture,
        int channel,
        double duration,
        double left,
        double plotWidth,
        double highY,
        double lowY)
    {
        var points = new StringBuilder(2048);
        var state = capture.GetState(channel, 0) != 0;
        var currentY = state ? highY : lowY;
        points.Append(CultureInfo.InvariantCulture, $"{Format(left)},{Format(currentY)}");

        foreach (var transition in capture.Transitions)
        {
            var next = ((transition.States >> channel) & 1) != 0;
            if (next == state)
            {
                continue;
            }

            var x = left + Math.Clamp(transition.TimeSeconds / duration, 0, 1) * plotWidth;
            points.Append(CultureInfo.InvariantCulture, $" {Format(x)},{Format(currentY)} {Format(x)},{Format(next ? highY : lowY)}");
            state = next;
            currentY = next ? highY : lowY;
        }

        var right = left + plotWidth;
        points.Append(CultureInfo.InvariantCulture, $" {Format(right)},{Format(currentY)}");
        return points.ToString();
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatAxis(double seconds, double duration) =>
        duration >= 1 ? $"{seconds:0.##} s" : duration >= 1e-3 ? $"{seconds * 1e3:0.##} ms" : $"{seconds * 1e6:0.##} µs";

    private static string FormatDuration(double seconds) =>
        seconds >= 1 ? $"{seconds:0.###} s" : seconds >= 1e-3 ? $"{seconds * 1e3:0.###} ms" : $"{seconds * 1e6:0.###} µs";
}
