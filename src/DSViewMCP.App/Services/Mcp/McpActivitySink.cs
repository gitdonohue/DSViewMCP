namespace DSViewMCP.App.Services.Mcp;

public sealed record McpToolActivity(
    DateTimeOffset At,
    string Tool,
    long DurationMs,
    bool Ok,
    string? Error);

/// <summary>
/// Reports MCP tool calls to the tray UI. The HTTP server runs inside the app, so this is a
/// direct in-process event; there is no bridge or named pipe any more.
/// </summary>
public sealed class McpActivitySink
{
    public event EventHandler<McpToolActivity>? Reported;

    public void Report(string tool, long durationMs, bool ok, string? error = null) =>
        Reported?.Invoke(this, new McpToolActivity(DateTimeOffset.Now, tool, durationMs, ok, error));
}
