namespace DSViewMCP.Engine;

/// <summary>
/// An actionable engine error surfaced to the API/MCP layer. The name is kept for wire
/// compatibility with earlier builds.
/// </summary>
public sealed class DsViewAutomationException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
}
