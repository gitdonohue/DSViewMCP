using DSViewMCP.Contracts;

namespace DSViewMCP.App.Services;

public sealed class CaptureRow
{
    public CaptureRow(CaptureSummary summary)
    {
        Summary = summary;
    }

    public CaptureSummary Summary { get; }
    public string DisplayName => string.IsNullOrWhiteSpace(Summary.Label) ? Summary.Id : Summary.Label!;
    public string Subtitle => Summary.Id;
    public string CreatedText => Summary.CreatedAt.LocalDateTime.ToString("MMM d, HH:mm:ss");
    public string RateText => Summary.SampleRateLabel;
    public string DurationText => Summary.DurationMs >= 1000
        ? $"{Summary.DurationMs / 1000:0.###} s"
        : $"{Summary.DurationMs:0.###} ms";
    public string EdgeText => $"{Summary.EdgeCount:N0} edges";
    public string ChannelText => $"{Summary.ChannelCount} ch";
}
