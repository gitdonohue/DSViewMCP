using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Text;
using DSViewMCP.Contracts;
using DSViewMCP.Engine;

namespace DSViewMCP.Tests;

public sealed class LogicTests
{
    [Fact]
    public void TimeLabelsMatchDsViewFormat()
    {
        Assert.Equal("100.00 ms", SiUnits.DsViewTimeSpanLabel(0.1));
        Assert.Equal("500.00 ms", SiUnits.DsViewTimeSpanLabel(0.5));
        Assert.Equal("1.00 s", SiUnits.DsViewTimeSpanLabel(1));
        Assert.Equal("50.00 us", SiUnits.DsViewTimeSpanLabel(50e-6));
        Assert.Equal("1 MHz", SiUnits.DsViewFrequencyLabel(1_000_000));
        Assert.Equal("50 MHz", SiUnits.DsViewFrequencyLabel(50_000_000));
        Assert.Equal(1_000_000, SiUnits.Parse("1 MHz"));
    }

    [Fact]
    public void PreviewHandlesSingleTransitionAndLongWindows()
    {
        var path = WriteCsv(16, 1_000_000, 100_000, [(0.0, 0)]);
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            var preview = capture.BuildPreview(100);
            Assert.Single(preview);
            Assert.Equal(0.1, capture.DurationSeconds, 3);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SquareWaveMetricsAreMeasured()
    {
        var transitions = new List<(double, int)>();
        const double halfPeriod = 0.0005; // 1 kHz
        for (var i = 0; i < 2000; i++)
        {
            transitions.Add((i * halfPeriod, i % 2 == 0 ? 1 : 0));
        }

        var path = WriteCsv(2, 1_000_000, 1_000_000, transitions);
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            var metrics = capture.ComputeMetrics(0);
            Assert.NotNull(metrics.FrequencyHz);
            Assert.InRange(metrics.FrequencyHz!.Value, 990, 1010);
            Assert.InRange(metrics.DutyCycle!.Value, 0.48, 0.52);
            Assert.True(metrics.EdgeCount > 1990);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UartDecodesMsbByteLsbFirst()
    {
        const int rate = 1_000_000;
        const int baud = 100_000;
        const double bit = 1.0 / baud;
        var transitions = new List<(double, int)> { (0, 1), (bit, 0) };

        var value = 0x55;
        for (var i = 0; i < 8; i++)
        {
            var b = (value >> i) & 1;
            transitions.Add(((2 + i) * bit, b));
        }

        transitions.Add((10 * bit, 1));
        var path = WriteCsv(2, rate, 200, transitions);
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            var result = new LogicDecoders(capture).DecodeUart(new UartDecodeRequest
            {
                CaptureId = "uart-test",
                RxChannel = 0,
                BaudRate = baud,
            });

            Assert.Single(result.Frames);
            Assert.Equal(0x55, result.Frames[0].Value);
            Assert.Empty(result.Frames[0].Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SpiDecodesMosiWord()
    {
        const int rate = 1_000_000;
        const int bits = 8;
        const int expected = 0xA5;
        var transitions = new List<(double, int)>();
        int Mask(int cs, int clk, int mosi) => cs | (clk << 1) | (mosi << 2);

        // CS low for the whole transfer; clock idle low, CPOL=0, CPHA=0.
        transitions.Add((0, Mask(0, 0, 1)));
        for (var i = 0; i < bits; i++)
        {
            var bitValue = (expected >> (bits - 1 - i)) & 1;
            var falling = 0.000005 + i * 0.000010;
            var rising = falling + 0.000005;
            if (i > 0)
            {
                transitions.Add((falling, Mask(0, 0, bitValue)));
            }

            transitions.Add((rising, Mask(0, 1, bitValue)));
        }

        transitions.Add((0.000090, Mask(1, 1, 0)));

        var path = WriteCsv(4, rate, 200, transitions);
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            var result = new LogicDecoders(capture).DecodeSpi(new SpiDecodeRequest
            {
                CaptureId = "spi-test",
                ClockChannel = 1,
                MosiChannel = 2,
                CsChannel = 0,
                BitsPerWord = 8,
                BitOrder = "msb",
                Cpol = false,
                Cpha = false,
            });

            Assert.Single(result.Words);
            Assert.Equal(expected, result.Words[0].Mosi);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void I2cDecodesAddressAndStop()
    {
        const int rate = 1_000_000;
        var transitions = new List<(double, int)>();
        int Mask(int scl, int sda) => scl | (sda << 1);

        // Idle high.
        transitions.Add((0, Mask(1, 1)));

        // START: SDA falls with SCL high.
        transitions.Add((0.000010, Mask(1, 0)));

        var t = 0.000015;
        // Address 0x50 + write bit, MSB first, then ACK=0.
        int[] bits = [1, 0, 1, 0, 0, 0, 0, 0, 0];
        var sda = 0;
        foreach (var b in bits)
        {
            transitions.Add((t, Mask(0, sda))); // SCL low; keep SDA stable
            t += 0.000005;
            if (b != sda)
            {
                sda = b;
                transitions.Add((t, Mask(0, sda))); // data changes while SCL low
                t += 0.000005;
            }

            transitions.Add((t, Mask(1, sda))); // SCL rising samples the bit
            t += 0.000005;
        }

        // After the ACK bit was sampled with SCL high, SDA rises to make STOP.
        transitions.Add((t, Mask(1, 1)));

        var path = WriteCsv(2, rate, 500, transitions);
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            var result = new LogicDecoders(capture).DecodeI2c(new I2cDecodeRequest
            {
                CaptureId = "i2c-test",
                SclChannel = 0,
                SdaChannel = 1,
            });

            Assert.Single(result.Transfers);
            Assert.Equal(0x50, result.Transfers[0].Address);
            Assert.Equal("write", result.Transfers[0].Direction);
            Assert.True(result.Transfers[0].Acknowledged);
            Assert.Empty(result.Transfers[0].Bytes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NativeTransitionsPreserveChannelsAndDuration()
    {
        var capture = LogicCapture.FromTransitions(
            1_000_000,
            1_000_000,
            8,
            [
                new Transition(0, 0b0000_0000),
                new Transition(0.25, 0b0000_0101),
                new Transition(0.75, 0b1010_0000),
            ]);

        Assert.Equal(8, capture.ChannelCount);
        Assert.Equal(1_000_000, capture.SampleCount);
        Assert.Equal(1.0, capture.DurationSeconds, 6);
        Assert.Equal(3, capture.Transitions.Length);
        Assert.Equal(2, capture.ComputeMetrics(0).EdgeCount);
        Assert.Equal(1, capture.ComputeMetrics(7).EdgeCount);
    }

    [Fact]
    public void EmptyNativeCaptureGetsAFlatWindow()
    {
        var capture = LogicCapture.FromTransitions(1_000, 1_000, 4, []);

        Assert.Single(capture.Transitions);
        Assert.Equal(1.0, capture.DurationSeconds, 6);
        Assert.Equal(0, capture.Transitions[0].States);
    }

    [Fact]
    public void CrossDataDecodesPerChannelWords()
    {
        // Two channels, one 64-sample group. Channel 0 is high for samples 0-1;
        // channel 1 is high for sample 2 only.
        var buffer = new byte[16];
        BitConverter.GetBytes(0b11UL).CopyTo(buffer, 0);
        BitConverter.GetBytes(0b100UL).CopyTo(buffer, 8);

        var transitions = new List<Transition>();
        long sampleCount = 0;
        var previous = -1;
        LogicDataDecoder.AppendCrossData(buffer, 2, 1_000_000, transitions, ref sampleCount, ref previous);

        Assert.Equal(64, sampleCount);
        Assert.Equal(3, transitions.Count);
        Assert.Equal(new Transition(0, 0b01), transitions[0]);
        Assert.Equal(new Transition(0.000002, 0b10), transitions[1]);
        Assert.Equal(new Transition(0.000003, 0b00), transitions[2]);
    }

    [Fact]
    public void DslExportContainsViewerBlocksAndHeader()
    {
        var path = WriteCsv(2, 1_000_000, 600_000,
            [(0, 0), (0.3, 1), (0.4, 0), (0.55, 1)]);
        var dsl = path + ".dsl";
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            CaptureExporter.WriteDsView(capture, dsl, DateTimeOffset.UnixEpoch);

            using var archive = ZipFile.OpenRead(dsl);
            Assert.NotNull(archive.GetEntry("header"));
            Assert.NotNull(archive.GetEntry("L-0/0"));
            Assert.NotNull(archive.GetEntry("L-0/1"));
            Assert.NotNull(archive.GetEntry("L-1/0"));
            Assert.NotNull(archive.GetEntry("L-1/1"));

            using (var reader = new StreamReader(archive.GetEntry("header")!.Open()))
            {
                var header = reader.ReadToEnd();
                Assert.Contains("version = 2", header);
                Assert.Contains("total samples = 600000", header);
                Assert.Contains("total probes = 2", header);
                Assert.Contains("total blocks = 2", header);
                Assert.Contains("probe0 = 0", header);
                Assert.Contains("probe1 = 1", header);
            }

            using var data = archive.GetEntry("L-0/0")!.Open();
            using var memory = new MemoryStream();
            data.CopyTo(memory);
            var bytes = memory.ToArray();
            Assert.Equal(65536, bytes.Length);
            Assert.Equal(0, (bytes[299_999 / 8] >> (299_999 % 8)) & 1);
            Assert.Equal(1, (bytes[300_000 / 8] >> (300_000 % 8)) & 1);
            Assert.Equal(0, (bytes[400_000 / 8] >> (400_000 % 8)) & 1);
        }
        finally
        {
            File.Delete(path);
            File.Delete(dsl);
        }
    }

    [Fact]
    public void SvgAndPngExportsAreCreated()
    {
        var path = WriteCsv(2, 1_000_000, 1000, [(0, 0), (0.00001, 1), (0.00002, 0)]);
        var svg = path + ".svg";
        var png = path + ".png";
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            CaptureImageExporter.WriteSvg(capture, svg, 800);
            var markup = File.ReadAllText(svg);
            Assert.Contains("<svg", markup);
            Assert.Contains("<polyline", markup);

            CaptureImageExporter.WritePngFromSvg(svg, png, 800);
            var bytes = File.ReadAllBytes(png);
            Assert.True(bytes.Length > 1000);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], bytes[..8]);
        }
        finally
        {
            File.Delete(path);
            File.Delete(svg);
            File.Delete(png);
        }
    }

    [Fact]
    public void VcdExportContainsTransitions()
    {
        var path = WriteCsv(2, 1_000_000, 1000, [(0, 0), (0.00001, 1), (0.00002, 0)]);
        var vcd = path + ".vcd";
        try
        {
            var capture = LogicCapture.ParseCsv(path);
            CaptureExporter.WriteVcd(capture, vcd);
            var text = File.ReadAllText(vcd);
            Assert.Contains("$timescale 1 ns $end", text);
            Assert.Contains("#10000", text);
            Assert.Contains("$var wire 1", text);
        }
        finally
        {
            File.Delete(path);
            File.Delete(vcd);
        }
    }

    private static string WriteCsv(int channels, long sampleRate, long sampleCount, IEnumerable<(double Time, int Mask)> transitions)
    {
        var path = Path.Combine(Path.GetTempPath(), "dsview-mcp-test-" + Guid.NewGuid().ToString("N") + ".csv");
        var sb = new StringBuilder();
        sb.AppendLine("; CSV, generated by test");
        sb.AppendLine($"; Sample rate: {SiUnits.FormatFrequency(sampleRate)}");
        sb.AppendLine($"; Sample count: {sampleCount} Samples");
        sb.AppendLine($"; Channels ({channels}/{channels})");
        sb.Append("Time(s)");
        for (var i = 0; i < channels; i++)
        {
            sb.Append(',').Append(i);
        }

        sb.AppendLine();

        var previous = -1;
        foreach (var (time, mask) in transitions.OrderBy(t => t.Time))
        {
            if (mask == previous)
            {
                continue;
            }

            previous = mask;
            sb.Append(time.ToString("0.000000000", CultureInfo.InvariantCulture));
            for (var i = 0; i < channels; i++)
            {
                sb.Append(',').Append((mask >> i) & 1);
            }

            sb.AppendLine();
        }

        File.WriteAllText(path, sb.ToString());
        return path;
    }
}


