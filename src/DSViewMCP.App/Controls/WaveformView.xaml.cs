using DSViewMCP.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DSViewMCP.App.Controls;

public sealed partial class WaveformView : UserControl
{
    private static readonly Color[] Palette =
    [
        Color.FromArgb(255, 56, 209, 255),
        Color.FromArgb(255, 255, 183, 77),
        Color.FromArgb(255, 99, 230, 153),
        Color.FromArgb(255, 180, 140, 255),
        Color.FromArgb(255, 120, 170, 255),
        Color.FromArgb(255, 255, 110, 130),
        Color.FromArgb(255, 255, 140, 80),
        Color.FromArgb(255, 90, 220, 210),
    ];

    private PreviewTransition[] _transitions = [];
    private int _channelCount;
    private double _durationSeconds;
    private string? _caption;

    public WaveformView()
    {
        InitializeComponent();
    }

    public void SetCapture(CaptureDetail detail)
    {
        SetPreview(detail.Preview, detail.Summary.ChannelCount, detail.Summary.DurationMs / 1000.0, detail.Summary.SampleRateLabel);
    }

    public void SetPreview(PreviewTransition[] transitions, int channelCount, double durationSeconds, string? caption = null)
    {
        _transitions = transitions;
        _channelCount = Math.Clamp(channelCount, 1, 16);
        _durationSeconds = Math.Max(0, durationSeconds);
        _caption = caption;
        Draw();
    }

    public void Clear()
    {
        _transitions = [];
        _channelCount = 0;
        _durationSeconds = 0;
        _caption = null;
        Draw();
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Draw();
    }

    private void Draw()
    {
        WaveCanvas.Children.Clear();
        var width = RootGrid.ActualWidth;
        var height = RootGrid.ActualHeight;
        if (width < 40 || height < 40)
        {
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        if (_transitions.Length == 0 || _channelCount == 0)
        {
            EmptyText.Visibility = Visibility.Visible;
            EmptyText.Text = _channelCount == 0 ? "No capture selected" : "No transitions in this capture";
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;
        const double labelWidth = 30;
        const double captionHeight = 16;
        var plotWidth = width - labelWidth - 8;
        var plotHeight = height - captionHeight;
        var maxRows = Math.Max(1, (int)(plotHeight / 30));
        var rows = Math.Min(_channelCount, Math.Min(8, maxRows));
        var rowHeight = plotHeight / rows;
        var amplitude = Math.Max(6, rowHeight * 0.26);

        // Time axis labels.
        var startText = new TextBlock { Text = "0", FontSize = 9, Foreground = new SolidColorBrush(Color.FromArgb(160, 170, 180, 200)) };
        Canvas.SetLeft(startText, labelWidth);
        Canvas.SetTop(startText, 0);
        WaveCanvas.Children.Add(startText);

        var endLabel = _durationSeconds > 0 ? FormatDuration(_durationSeconds) : "";
        var endText = new TextBlock { Text = endLabel, FontSize = 9, Foreground = new SolidColorBrush(Color.FromArgb(160, 170, 180, 200)) };
        Canvas.SetLeft(endText, Math.Max(labelWidth, width - 54));
        Canvas.SetTop(endText, 0);
        WaveCanvas.Children.Add(endText);

        for (var ch = 0; ch < rows; ch++)
        {
            var rowTop = captionHeight + ch * rowHeight;
            var highY = rowTop + rowHeight / 2 - amplitude;
            var lowY = rowTop + rowHeight / 2 + amplitude;
            var color = Palette[ch % Palette.Length];

            var label = new TextBlock
            {
                Text = ch.ToString(),
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromArgb(200, color.R, color.G, color.B)),
                Width = labelWidth,
                TextAlignment = TextAlignment.Right,
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, rowTop + rowHeight / 2 - 8);
            WaveCanvas.Children.Add(label);

            var baseline = new Line
            {
                X1 = labelWidth,
                Y1 = lowY + 2,
                X2 = width,
                Y2 = lowY + 2,
                Stroke = new SolidColorBrush(Color.FromArgb(35, 170, 180, 200)),
                StrokeThickness = 0.6,
            };
            WaveCanvas.Children.Add(baseline);

            var points = new PointCollection();
            var started = false;
            var previousTime = 0.0;
            var previousState = (_transitions[0].States >> ch) & 1;
            foreach (var transition in _transitions)
            {
                var t = transition.TimeSeconds;
                var state = (transition.States >> ch) & 1;
                var x = labelWidth + Math.Clamp(t / Math.Max(_durationSeconds, 1e-12), 0, 1) * plotWidth;
                var y = state == 1 ? highY : lowY;

                if (!started)
                {
                    points.Add(new Windows.Foundation.Point(labelWidth, previousState == 1 ? highY : lowY));
                    points.Add(new Windows.Foundation.Point(x, previousState == 1 ? highY : lowY));
                    started = true;
                }

                if (state != previousState)
                {
                    points.Add(new Windows.Foundation.Point(x, y));
                    previousState = state;
                }

                previousTime = t;
            }

            var finalY = previousState == 1 ? highY : lowY;
            points.Add(new Windows.Foundation.Point(width, finalY));

            var line = new Polyline
            {
                Points = points,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
            };
            WaveCanvas.Children.Add(line);
        }

    }

    private static string FormatDuration(double seconds) =>
        seconds >= 1 ? $"{seconds:0.##} s" : seconds >= 1e-3 ? $"{seconds * 1e3:0.##} ms" : $"{seconds * 1e6:0.##} µs";
}

