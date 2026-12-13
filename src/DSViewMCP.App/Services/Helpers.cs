using System.Diagnostics;
using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace DSViewMCP.App.Services;

public static class ClipboardHelper
{
    public static void Copy(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch
        {
            // Clipboard access can fail if another app is holding it; the text remains visible.
        }
    }
}

public static class ShellHelper
{
    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
            // Opening Explorer is a convenience.
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            _ = Launcher.LaunchUriAsync(new Uri(url));
        }
        catch
        {
            // Ignore malformed or blocked links.
        }
    }

    public static void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore.
        }
    }
}

public static class McpConfig
{
    public sealed record Snippet(string Title, string Description, string ConfigPath, string Content, string Language);

    public static List<Snippet> Create(string bridgePath)
    {
        var escaped = JsonSerializer.Serialize(bridgePath);
        var claude = $$"""
{
  "mcpServers": {
    "dsview": {
      "command": {{escaped}}
    }
  }
}
""";

        var vscode = $$"""
{
  "servers": {
    "dsview": {
      "type": "stdio",
      "command": {{escaped}}
    }
  }
}
""";

        var cursor = claude;

        var codex = $"""
[mcp_servers.dsview]
command = {escaped}
""";

        return
        [
            new Snippet(
                "Claude Desktop",
                "Merge this into %APPDATA%\\Claude\\claude_desktop_config.json, then restart Claude Desktop.",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json"),
                claude,
                "json"),
            new Snippet(
                "VS Code / GitHub Copilot",
                "Add this file at .vscode/mcp.json in a workspace, or use the MCP: Add Server command.",
                ".vscode/mcp.json",
                vscode,
                "json"),
            new Snippet(
                "Cursor",
                "Merge this into %USERPROFILE%\\.cursor\\mcp.json. Cursor uses the same mcpServers shape as Claude.",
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

    public static string Generic(string bridgePath) =>
        JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["dsview"] = new { command = bridgePath },
            },
        }, new JsonSerializerOptions { WriteIndented = true });
}

