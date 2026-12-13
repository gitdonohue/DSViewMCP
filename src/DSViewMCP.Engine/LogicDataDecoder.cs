namespace DSViewMCP.Engine;

/// <summary>
/// Decodes the packed logic stream returned by libsigrok4DSL.
/// </summary>
public static class LogicDataDecoder
{
    /// <summary>
    /// Decodes LA_CROSS_DATA (format 0): each group of 64 samples contains one little-endian
    /// uint64 word per enabled channel. Bit 0 of each word is the first sample in the group.
    /// </summary>
    public static void AppendCrossData(
        ReadOnlySpan<byte> buffer,
        int channelCount,
        long sampleRate,
        List<Transition> transitions,
        ref long sampleCount,
        ref int previousMask)
    {
        if (channelCount is <= 0 or > 16 || sampleRate <= 0)
        {
            return;
        }

        var totalWords = buffer.Length / 8;
        var groups = totalWords / channelCount;
        if (groups == 0)
        {
            return;
        }

        Span<ulong> words = stackalloc ulong[16];
        for (var group = 0; group < groups; group++)
        {
            var baseWord = group * channelCount;
            for (var ch = 0; ch < channelCount; ch++)
            {
                words[ch] = BitConverter.ToUInt64(buffer.Slice((baseWord + ch) * 8, 8));
            }

            for (var bit = 0; bit < 64; bit++)
            {
                var mask = 0;
                var bitMask = 1UL << bit;
                for (var ch = 0; ch < channelCount; ch++)
                {
                    if ((words[ch] & bitMask) != 0)
                    {
                        mask |= 1 << ch;
                    }
                }

                if (previousMask < 0)
                {
                    transitions.Add(new Transition(0, mask));
                    previousMask = mask;
                }
                else if (mask != previousMask)
                {
                    transitions.Add(new Transition(sampleCount / (double)sampleRate, mask));
                    previousMask = mask;
                }

                sampleCount++;
            }
        }
    }

    /// <summary>
    /// Fallback for a stream that is already packed by sample rather than LA_CROSS_DATA.
    /// </summary>
    public static void AppendPacked(
        ReadOnlySpan<byte> buffer,
        int unitsize,
        long sampleRate,
        List<Transition> transitions,
        ref long sampleCount,
        ref int previousMask)
    {
        if (unitsize <= 0 || sampleRate <= 0)
        {
            return;
        }

        var samples = buffer.Length / unitsize;
        for (var i = 0; i < samples; i++)
        {
            var offset = i * unitsize;
            var mask = 0;
            for (var b = 0; b < unitsize && b < 4; b++)
            {
                mask |= buffer[offset + b] << (8 * b);
            }

            if (previousMask < 0)
            {
                transitions.Add(new Transition(0, mask));
                previousMask = mask;
            }
            else if (mask != previousMask)
            {
                transitions.Add(new Transition(sampleCount / (double)sampleRate, mask));
                previousMask = mask;
            }

            sampleCount++;
        }
    }
}


