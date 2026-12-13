using DSViewMCP.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DSViewMCP.App.Pages;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)} · .NET 10 · Windows App SDK";
    }

    private void OpenDsViewSite_Click(object sender, RoutedEventArgs e) =>
        ShellHelper.OpenUrl("https://www.dreamsourcelab.com/download/");

    private void OpenMcpSite_Click(object sender, RoutedEventArgs e) =>
        ShellHelper.OpenUrl("https://modelcontextprotocol.io/");
}
