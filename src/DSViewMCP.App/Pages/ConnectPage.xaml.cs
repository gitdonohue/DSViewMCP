using DSViewMCP.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DSViewMCP.App.Pages;

public sealed partial class ConnectPage : Page
{
    private IReadOnlyList<McpConfig.Snippet> _snippets = [];

    public ConnectPage()
    {
        InitializeComponent();
        LoadSnippets();
    }

    private void LoadSnippets()
    {
        var url = App.Host.McpUrl;
        McpUrlText.Text = url;
        _snippets = McpConfig.Create(url);

        if (App.Host.LastStatus is { McpRunning: false } status)
        {
            ConnectInfo.Severity = InfoBarSeverity.Error;
            ConnectInfo.Message = "The MCP HTTP server is not running: " +
                (status.Warnings.FirstOrDefault(w => w.Contains("MCP HTTP", StringComparison.OrdinalIgnoreCase)) ?? "check the port and logs.");
            ConnectInfo.IsOpen = true;
        }

        var claude = FindSnippet("Claude");
        var vs = FindSnippet("VS Code");
        var cursor = FindSnippet("Cursor");
        var codex = FindSnippet("Codex");

        ClaudeDescription.Text = claude.Description;
        ClaudeConfig.Text = claude.Content;
        VsCodeDescription.Text = vs.Description;
        VsCodeConfig.Text = vs.Content;
        CursorDescription.Text = cursor.Description;
        CursorConfig.Text = cursor.Content;
        CodexDescription.Text = codex.Description;
        CodexConfig.Text = codex.Content;
    }

    private McpConfig.Snippet FindSnippet(string name) =>
        _snippets.FirstOrDefault(s => s.Title.Contains(name, StringComparison.OrdinalIgnoreCase))
        ?? new McpConfig.Snippet(name, "", "", "", "json");

    private void CopyGeneric_Click(object sender, RoutedEventArgs e) =>
        ClipboardHelper.Copy(McpConfig.Generic(App.Host.McpUrl));

    private void CopyUrl_Click(object sender, RoutedEventArgs e) =>
        ClipboardHelper.Copy(App.Host.McpUrl);

    private void CopyClaude_Click(object sender, RoutedEventArgs e) => CopySnippet("Claude");
    private void CopyVsCode_Click(object sender, RoutedEventArgs e) => CopySnippet("VS Code");
    private void CopyCursor_Click(object sender, RoutedEventArgs e) => CopySnippet("Cursor");
    private void CopyCodex_Click(object sender, RoutedEventArgs e) => CopySnippet("Codex");

    private void CopySnippet(string name) =>
        ClipboardHelper.Copy(FindSnippet(name).Content);

    private void OpenClaudeFolder_Click(object sender, RoutedEventArgs e) => OpenSnippetFolder("Claude");
    private void OpenCursorFolder_Click(object sender, RoutedEventArgs e) => OpenSnippetFolder("Cursor");
    private void OpenCodexFolder_Click(object sender, RoutedEventArgs e) => OpenSnippetFolder("Codex");

    private void OpenSnippetFolder(string name)
    {
        var snippet = FindSnippet(name);
        var folder = Path.GetDirectoryName(snippet.ConfigPath);
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            ShellHelper.OpenFolder(folder);
            return;
        }

        ConnectInfo.Severity = InfoBarSeverity.Informational;
        ConnectInfo.Message = $"{(string.IsNullOrWhiteSpace(folder) ? "That config" : folder)} does not exist yet. Install or start the client once, or create the folder and use the snippet above.";
        ConnectInfo.IsOpen = true;
    }

    private void CopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        var prompt = ((sender as Button)?.Tag as string) switch
        {
            "uart" => "Capture 100 ms at 50 MHz on channels 0-5, measure channel 0, then decode a 115200 baud UART on channel 1.",
            "clock" => "Is channel 2 a clean clock? Capture it and report frequency, duty cycle and any jitter you can infer from the pulse widths.",
            "spi" => "Decode the SPI bus on channels 0 (clock), 1 (MOSI) and 2 (CS), then summarize the transactions.",
            _ => "",
        };
        ClipboardHelper.Copy(prompt);
    }
}
