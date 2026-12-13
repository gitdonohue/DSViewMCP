using DSViewMCP.Contracts;
using DSViewMCP.Engine;

namespace DSViewMCP.App.Services;

public sealed class ChannelRow
{
    public ChannelRow(ChannelSummary summary)
    {
        Name = "CH " + summary.Index;
        Edges = summary.Edges.ToString("N0");
        Rising = summary.RisingEdges.ToString("N0");
        Falling = summary.FallingEdges.ToString("N0");
        Frequency = summary.FrequencyHz is > 0 ? SiUnits.FormatFrequency(summary.FrequencyHz.Value) : "—";
        Duty = summary.DutyCycle is { } duty ? $"{duty * 100:0.#}%" : "—";
        State = $"{summary.InitialState} → {summary.FinalState}";
    }

    public string Name { get; }
    public string Edges { get; }
    public string Rising { get; }
    public string Falling { get; }
    public string Frequency { get; }
    public string Duty { get; }
    public string State { get; }
}
