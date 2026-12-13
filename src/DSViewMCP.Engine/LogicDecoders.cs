using System.Globalization;
using DSViewMCP.Contracts;

namespace DSViewMCP.Engine;

public sealed class LogicDecoders
{
    private readonly LogicCapture _capture;

    public LogicDecoders(LogicCapture capture)
    {
        _capture = capture;
    }

    public UartDecodeResult DecodeUart(UartDecodeRequest request)
    {
        ValidateChannel(request.RxChannel);
        if (request.BaudRate <= 0)
        {
            throw new CaptureFormatException("baudRate must be greater than zero.");
        }

        if (request.DataBits is < 5 or > 9)
        {
            throw new CaptureFormatException("dataBits must be between 5 and 9.");
        }

        var parityText = (request.Parity ?? "none").Trim().ToLowerInvariant();
        if (parityText is not ("none" or "even" or "odd" or "mark" or "space"))
        {
            throw new CaptureFormatException("parity must be none, even, odd, mark or space.");
        }

        if (request.StopBits is not (1 or 1.5 or 2))
        {
            throw new CaptureFormatException("stopBits must be 1, 1.5 or 2.");
        }

        var bit = 1.0 / request.BaudRate;
        var inverted = request.Inverted;
        var warnings = new List<string>();
        var frames = new List<UartFrame>();
        var errors = 0;

        var edgeTimes = _capture.GetEdgeTimes(request.RxChannel);
        var scanIndex = 0;
        var searchFrom = 0.0;

        // A frame can also begin at t=0 if the line is already low (for example when the capture
        // window starts in the middle of an idle gap).
        if (!Logical(request.RxChannel, 0, inverted))
        {
            TryParse(0);
        }

        while (scanIndex < edgeTimes.Count)
        {
            var t = edgeTimes[scanIndex];
            scanIndex++;
            if (t < searchFrom)
            {
                continue;
            }

            if (Logical(request.RxChannel, t, inverted))
            {
                continue;
            }

            // The line must have been idle immediately before the falling start edge.
            var before = Logical(request.RxChannel, Math.Max(0, t - Math.Min(bit * 0.25, 1e-9)), inverted);
            if (!before)
            {
                continue;
            }

            TryParse(t);
        }

        var result = new UartDecodeResult
        {
            CaptureId = request.CaptureId,
            BaudRate = request.BaudRate,
            TotalFrames = frames.Count,
            ErrorFrames = errors,
            Frames = [.. frames],
            Warnings = [.. warnings],
        };

        result.Summary = frames.Count == 0
            ? "No UART frames were found. Check the channel, baud rate, inversion and idle level."
            : $"Decoded {frames.Count} UART frame(s) at {request.BaudRate:N0} baud" +
              (errors > 0 ? $"; {errors} had parity or framing errors." : ".");

        return result;

        void TryParse(double start)
        {
            if (frames.Count >= request.MaxFrames)
            {
                return;
            }

            // Validate the start bit around its center and its later half.
            if (Logical(request.RxChannel, start + bit * 0.5, inverted) ||
                Logical(request.RxChannel, start + bit * 0.8, inverted))
            {
                return;
            }

            var value = 0;
            for (var i = 0; i < request.DataBits; i++)
            {
                var sampleTime = start + bit * (1.5 + i);
                if (sampleTime > _capture.DurationSeconds)
                {
                    return;
                }

                var b = Logical(request.RxChannel, sampleTime, inverted);
                value |= (b ? 1 : 0) << i;
            }

            var frameErrors = new List<string>();
            var parityBits = parityText == "none" ? 0 : 1;
            if (parityBits == 1)
            {
                var sampleTime = start + bit * (1.5 + request.DataBits);
                var parityBit = Logical(request.RxChannel, sampleTime, inverted);
                var ones = 0;
                for (var i = 0; i < request.DataBits; i++)
                {
                    ones += (value >> i) & 1;
                }

                var expected = parityText switch
                {
                    "even" => ones % 2,
                    "odd" => (ones + 1) % 2,
                    "mark" => 1,
                    "space" => 0,
                    _ => 0,
                };

                if (parityBit != (expected != 0))
                {
                    frameErrors.Add("parity");
                }
            }

            var stopCenter = start + bit * (1.5 + request.DataBits + parityBits - 0.5 + request.StopBits / 2.0);
            if (stopCenter > _capture.DurationSeconds)
            {
                return;
            }

            if (!Logical(request.RxChannel, stopCenter, inverted))
            {
                frameErrors.Add("framing");
                // A framing error is usually a false start or a wrong baud rate. Do not emit a
                // bogus frame unless the data bits themselves look valid.
                if (value == 0 || value == (1 << request.DataBits) - 1)
                {
                    return;
                }
            }

            var end = start + bit * (1 + request.DataBits + parityBits + request.StopBits);
            frames.Add(new UartFrame
            {
                StartSeconds = start,
                BitSeconds = bit,
                Value = value,
                Hex = $"0x{value:X2}",
                Char = value is >= 32 and < 127 ? ((char)value).ToString() : ".",
                Errors = [.. frameErrors],
            });

            if (frameErrors.Count > 0)
            {
                errors++;
            }

            // Continue after this frame's stop bit.
            searchFrom = Math.Min(end + bit * 0.25, _capture.DurationSeconds);
        }
    }

    public SpiDecodeResult DecodeSpi(SpiDecodeRequest request)
    {
        ValidateChannel(request.ClockChannel);
        if (request.MosiChannel is not null)
        {
            ValidateChannel(request.MosiChannel.Value);
        }

        if (request.MisoChannel is not null)
        {
            ValidateChannel(request.MisoChannel.Value);
        }

        if (request.CsChannel is not null)
        {
            ValidateChannel(request.CsChannel.Value);
        }

        if (request.MosiChannel is null && request.MisoChannel is null)
        {
            throw new CaptureFormatException("At least one of mosiChannel or misoChannel is required for SPI decoding.");
        }

        if (request.BitsPerWord is < 1 or > 32)
        {
            throw new CaptureFormatException("bitsPerWord must be between 1 and 32.");
        }

        var sampleOnRising = request.Cpol == request.Cpha;
        var msbFirst = !string.Equals(request.BitOrder, "lsb", StringComparison.OrdinalIgnoreCase);
        var words = new List<SpiWord>();
        var warnings = new List<string>();

        var clockEdges = _capture.GetEdgeTimes(request.ClockChannel);
        var clockDirections = _capture.GetEdgeDirections(request.ClockChannel);
        var csAsserted = request.CsChannel is null ||
                          (_capture.GetState(request.CsChannel.Value, 0) != 0) != request.CsActiveLow;

        long mosi = 0, miso = 0;
        var bits = 0;
        var startTime = 0.0;
        var lastTime = 0.0;

        void Flush(bool partial)
        {
            if (bits == 0)
            {
                return;
            }

            if (words.Count >= request.MaxWords)
            {
                return;
            }

            if (bits < request.BitsPerWord && !partial)
            {
                return;
            }

            var mask = request.BitsPerWord >= 32 ? uint.MaxValue : (1u << request.BitsPerWord) - 1u;
            words.Add(new SpiWord
            {
                Index = words.Count,
                StartSeconds = startTime,
                EndSeconds = lastTime,
                Mosi = request.MosiChannel is null ? null : mosi & mask,
                Miso = request.MisoChannel is null ? null : miso & mask,
                MosiHex = request.MosiChannel is null ? null : $"0x{(mosi & mask):X2}",
                MisoHex = request.MisoChannel is null ? null : $"0x{(miso & mask):X2}",
            });

            bits = 0;
            mosi = 0;
            miso = 0;
        }

        for (var i = 0; i < clockEdges.Count; i++)
        {
            var t = clockEdges[i];
            if (request.CsChannel is not null)
            {
                var cs = _capture.GetState(request.CsChannel.Value, t) != 0;
                var asserted = cs != request.CsActiveLow;
                if (!asserted)
                {
                    if (csAsserted)
                    {
                        Flush(partial: true);
                    }

                    csAsserted = false;
                    continue;
                }

                if (!csAsserted)
                {
                    csAsserted = true;
                    bits = 0;
                    mosi = 0;
                    miso = 0;
                }
            }

            var rising = clockDirections[i];
            if (rising != sampleOnRising)
            {
                continue;
            }

            var mosiBit = request.MosiChannel is null ? 0 : _capture.GetState(request.MosiChannel.Value, t);
            var misoBit = request.MisoChannel is null ? 0 : _capture.GetState(request.MisoChannel.Value, t);

            if (bits == 0)
            {
                startTime = t;
            }

            if (msbFirst)
            {
                mosi = (mosi << 1) | (uint)mosiBit;
                miso = (miso << 1) | (uint)misoBit;
            }
            else
            {
                mosi |= (long)mosiBit << bits;
                miso |= (long)misoBit << bits;
            }

            bits++;
            lastTime = t;

            if (bits == request.BitsPerWord)
            {
                Flush(partial: false);
            }
        }

        if (bits > 0)
        {
            Flush(partial: true);
            warnings.Add("The capture ended in the middle of an SPI word; the last word is partial.");
        }

        if (request.CsChannel is null)
        {
            warnings.Add("csChannel was not supplied, so words are grouped by consecutive clock edges.");
        }

        var result = new SpiDecodeResult
        {
            CaptureId = request.CaptureId,
            TotalWords = words.Count,
            Words = [.. words],
            Warnings = [.. warnings],
        };
        result.Summary = words.Count == 0
            ? "No SPI words were found. Check the clock/mosi/miso channels and CPOL/CPHA."
            : $"Decoded {words.Count} SPI word(s), {request.BitsPerWord} bits each.";

        return result;
    }

    public I2cDecodeResult DecodeI2c(I2cDecodeRequest request)
    {
        ValidateChannel(request.SclChannel);
        ValidateChannel(request.SdaChannel);
        if (request.SclChannel == request.SdaChannel)
        {
            throw new CaptureFormatException("SCL and SDA must be different channels.");
        }

        var warnings = new List<string>();
        var transfers = new List<I2cTransfer>();
        var sclEdges = _capture.GetEdgeTimes(request.SclChannel);
        var sclDirections = _capture.GetEdgeDirections(request.SclChannel);
        var sdaEdges = _capture.GetEdgeTimes(request.SdaChannel);
        var sdaDirections = _capture.GetEdgeDirections(request.SdaChannel);

        var events = new List<(double Time, int Channel, bool Rising)>(sclEdges.Count + sdaEdges.Count);
        for (var i = 0; i < sclEdges.Count; i++)
        {
            events.Add((sclEdges[i], 0, sclDirections[i]));
        }

        for (var i = 0; i < sdaEdges.Count; i++)
        {
            events.Add((sdaEdges[i], 1, sdaDirections[i]));
        }

        events.Sort((a, b) => a.Time.CompareTo(b.Time));

        var active = false;
        var startTime = 0.0;
        var endTime = 0.0;
        string? transferError = null;
        int? address = null;
        string? direction = null;
        var dataBytes = new List<string>();
        var bits = 0;
        var byteValue = 0;
        var allAcked = true;

        foreach (var ev in events)
        {
            if (ev.Channel == 1) // SDA
            {
                var sclHigh = _capture.GetState(request.SclChannel, ev.Time) != 0;
                if (!sclHigh)
                {
                    continue;
                }

                if (!ev.Rising)
                {
                    // START or repeated START.
                    if (active)
                    {
                        transferError = "repeated start";
                        Finish(ev.Time);
                    }

                    active = true;
                    startTime = ev.Time;
                    endTime = ev.Time;
                    transferError = null;
                    address = null;
                    direction = null;
                    dataBytes.Clear();
                    bits = 0;
                    byteValue = 0;
                    allAcked = true;
                }
                else
                {
                    // STOP.
                    if (active)
                    {
                        Finish(ev.Time);
                    }

                    active = false;
                }

                continue;
            }

            // SCL edge: bits are captured on the rising edge.
            if (!ev.Rising || !active)
            {
                continue;
            }

            endTime = ev.Time;
            var bit = _capture.GetState(request.SdaChannel, ev.Time);
            if (bits < 8)
            {
                byteValue = (byteValue << 1) | bit;
                bits++;
                continue;
            }

            // ACK/NACK bit (the ninth clock).
            var ack = bit == 0;
            if (address is null)
            {
                // The first I2C byte is (7-bit address << 1) | read/write.
                address = (byteValue >> 1) & 0x7F;
                // 10-bit addressing uses the 1111 0xx prefix.
                if ((byteValue >> 3) == 0x1E)
                {
                    warnings.Add("A 10-bit I2C address was detected; only the first 7 address bits are reported.");
                }

                direction = (byteValue & 1) == 0 ? "write" : "read";
            }
            else
            {
                dataBytes.Add(byteValue.ToString("X2", CultureInfo.InvariantCulture));
            }

            allAcked &= ack;
            bits = 0;
            byteValue = 0;
        }

        if (active)
        {
            transferError = "capture ended before STOP";
            Finish(Math.Min(_capture.DurationSeconds, endTime));
            warnings.Add("The capture ended in the middle of an I2C transfer.");
        }

        var result = new I2cDecodeResult
        {
            CaptureId = request.CaptureId,
            TotalTransfers = transfers.Count,
            Transfers = [.. transfers],
            Warnings = [.. warnings],
        };
        result.Summary = transfers.Count == 0
            ? "No I2C transfers were found. Check the SCL/SDA channels and pull-up levels."
            : $"Decoded {transfers.Count} I2C transfer(s).";

        return result;

        void Finish(double stopTime)
        {
            if (transfers.Count >= request.MaxTransfers)
            {
                return;
            }

            transfers.Add(new I2cTransfer
            {
                StartSeconds = startTime,
                EndSeconds = Math.Max(stopTime, startTime),
                Address = address,
                Direction = direction,
                Bytes = [.. dataBytes],
                Acknowledged = allAcked,
                Error = transferError,
            });
        }
    }
    private bool Logical(int channel, double time, bool inverted)
    {
        var state = _capture.GetState(channel, time) != 0;
        return inverted ? !state : state;
    }

    private void ValidateChannel(int channel)
    {
        if (channel < 0 || channel >= _capture.ChannelCount)
        {
            throw new CaptureFormatException($"Channel {channel} does not exist; this capture has channels 0-{_capture.ChannelCount - 1}.");
        }
    }

    private sealed class TransferState
    {
        public double StartSeconds { get; init; }
        public double EndSeconds { get; set; }
        public string? Error { get; set; }
    }
}


