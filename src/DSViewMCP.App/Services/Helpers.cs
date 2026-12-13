using System.Diagnostics;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;

namespace DSViewMCP.App.Services;

public static class ClipboardHelper
{
    public static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }
}

public static class ShellHelper
{
    public static void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true,
        });
}

public static class McpConfig
{
    public sealed record Snippet(string Title, string Description, string ConfigPath, string Content, string Language);

    public static List<Snippet> Create(string mcpUrl)
    {
        var escaped = JsonSerializer.Serialize(mcpUrl);
        var claudeCode = $$"""
{
  "mcpServers": {
    "dsview": {
      "type": "http",
      "url": {{escaped}}
    }
  }
}
""";

        var vscode = $$"""
{
  "servers": {
    "dsview": {
      "type": "http",
      "url": {{escaped}}
    }
  }
}
""";

        var cursor = $$"""
{
  "mcpServers": {
    "dsview": {
      "url": {{escaped}}
    }
  }
}
""";

        var codex = $"""
[mcp_servers.dsview]
url = {escaped}
""";

        return
        [
            new Snippet(
                "Claude Code",
                "Merge this into %USERPROFILE%\\.claude.json, or add it to a project .mcp.json. Claude Desktop's own JSON config only supports stdio servers.",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"),
                claudeCode,
                "json"),
            new Snippet(
                "VS Code / GitHub Copilot",
                "Add this file at .vscode/mcp.json in a workspace, or use the MCP: Add Server command and choose HTTP.",
                ".vscode/mcp.json",
                vscode,
                "json"),
            new Snippet(
                "Cursor",
                "Merge this into %USERPROFILE%\\.cursor\\mcp.json. A bare url marks the server as Streamable HTTP.",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cursor", "mcp.json"),
                cursor,
                "json"),
            new Snippet(
                "Codex CLI",
                "Append this to %USERPROFILE%\\.codex\\config.toml, then start a new Codex session.",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml"),
                codex,
                "toml"),
        ];
    }

    public static string Generic(string mcpUrl) =>
        JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["dsview"] = new { type = "http", url = mcpUrl },
            },
        }, new JsonSerializerOptions { WriteIndented = true });
}
