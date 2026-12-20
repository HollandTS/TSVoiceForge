namespace TSVoiceForge.Formats;

/// <summary>
/// Westwood .AUD (Tiberian Sun / RA). Writes 16-bit mono IMA ADPCM (codec 99),
/// 1024 samples per chunk, the layout of the game's own voice files.
/// Reads codec 99 (IMA ADPCM), codec 1 (Westwood ADPCM) and PCM.
/// </summary>
public static class AudFile
{
    const uint ChunkMagic = 0x0000DEAF;
    public const int SamplesPerChunk = 1024;

    static readonly int[] IndexAdjust = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };
    internal static readonly int[] StepTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66,
        73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449,
        494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272,
        2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442,
        11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    };
    static readonly int[] Ws2Bit = { -2, -1, 0, 1 };
    static readonly int[] Ws4Bit = { -9, -8, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 8 };

    public record Info(int Rate, int Channels, int Bits, int Compression, int Samples);

    public static Info? ReadInfo(byte[] data)
    {
        if (data.Length < 12) return null;
        int rate = BitConverter.ToUInt16(data, 0);
        int uncomp = BitConverter.ToInt32(data, 6);
        int flags = data[10], comp = data[11];
        if (rate == 0 || (comp != 0 && comp != 1 && comp != 99)) return null;
        int ch = (flags & 1) != 0 ? 2 : 1, bits = (flags & 2) != 0 ? 16 : 8;
        return new Info(rate, ch, bits, comp, uncomp / (ch * bits / 8));
    }

    /// <summary>Encodes mono 16-bit PCM into a complete AUD file.</summary>
    public static byte[] Encode(short[] pcm, int sampleRate)
    {
        // Keep every chunk a whole number of bytes (two samples per byte).
        if ((pcm.Length & 1) != 0) { Array.Resize(ref pcm, pcm.Length + 1); }
        using var body = new MemoryStream();
        var bw = new BinaryWriter(body);
        int predicted = 0, index = 0;
        for (int start = 0; start < pcm.Length; start += SamplesPerChunk)
        {
            int n = Math.Min(SamplesPerChunk, pcm.Length - start);
            var comp = new byte[(n + 1) / 2];
            for (int i = 0; i < n; i++)
            {
                int code = EncodeSample(pcm[start + i], ref predicted, ref index);
                if ((i & 1) == 0) comp[i >> 1] = (byte)code;
                else comp[i >> 1] |= (byte)(code << 4);
            }
            bw.Write((ushort)comp.Length);
            bw.Write((ushort)(n * 2));
            bw.Write(ChunkMagic);
            bw.Write(comp);
        }
        bw.Flush();
        using var outMs = new MemoryStream();
        var ow = new BinaryWriter(outMs);
        ow.Write((ushort)sampleRate);
        ow.Write((int)body.Length);
        ow.Write(pcm.Length * 2);
        ow.Write((byte)2);    // 16-bit, mono
        ow.Write((byte)99);   // IMA ADPCM
        ow.Write(body.ToArray());
        ow.Flush();
        return outMs.ToArray();
    }

    static int EncodeSample(short sample, ref int predicted, ref int index)
    {
        int step = StepTable[index];
        int diff = sample - predicted;
        int code = 0;
        if (diff < 0) { code = 8; diff = -diff; }
        int delta = step >> 3;
        if (diff >= step) { code |= 4; diff -= step; delta += step; }
        if (diff >= step >> 1) { code |= 2; diff -= step >> 1; delta += step >> 1; }
        if (diff >= step >> 2) { code |= 1; delta += step >> 2; }
        // Mirror the decoder exactly so encoder and decoder never drift apart.
        predicted += (code & 8) != 0 ? -delta : delta;
        predicted = Math.Clamp(predicted, -32768, 32767);
        index = Math.Clamp(index + IndexAdjust[code], 0, 88);
        return code;
    }

    /// <summary>Decodes an AUD file to mono float samples (-1..1). Stereo files are mixed down.</summary>
    public static float[] Decode(byte[] data, out int sampleRate)
    {
        var info = ReadInfo(data) ?? throw new InvalidDataException("Not an AUD file");
        sampleRate = info.Rate is > 20000 and < 24000 ? 22050 : info.Rate;
        int size = BitConverter.ToInt32(data, 2);
        var samples = new List<short>(Math.Max(info.Samples, 1024));
        int p = 12, end = Math.Min(data.Length, 12 + size);

        if (info.Compression == 0)
        {
            AppendRaw(data, p, end - p, info, samples);
        }
        else
        {
            int[] pred = new int[2], idx = new int[2];
            while (p + 8 <= end)
            {
                int cs = BitConverter.ToUInt16(data, p), us = BitConverter.ToUInt16(data, p + 2);
                uint magic = BitConverter.ToUInt32(data, p + 4);
                p += 8;
                if (magic != ChunkMagic || p + cs > end) break;
                if (cs == us) AppendRaw(data, p, cs, info, samples);
                else if (info.Compression == 99) DecodeIma(data, p, cs, us, info, samples, pred, idx);
                else DecodeWs(data, p, cs, us, samples);
                p += cs;
            }
        }

        var result = new float[info.Channels == 2 ? samples.Count / 2 : samples.Count];
        if (info.Channels == 2)
            for (int i = 0; i < result.Length; i++) result[i] = (samples[2 * i] + samples[2 * i + 1]) / 65536f;
        else
            for (int i = 0; i < result.Length; i++) result[i] = samples[i] / 32768f;
        return result;
    }

    static void AppendRaw(byte[] d, int p, int len, Info info, List<short> outS)
    {
        if (info.Bits == 16) for (int i = 0; i + 1 < len; i += 2) outS.Add(BitConverter.ToInt16(d, p + i));
        else for (int i = 0; i < len; i++) outS.Add((short)((d[p + i] - 128) << 8));
    }

    static void DecodeIma(byte[] d, int p, int compBytes, int uncompBytes, Info info, List<short> outS, int[] pred, int[] idx)
    {
        int bytesPerSample = info.Bits / 8;
        int total = uncompBytes / bytesPerSample; // samples across all channels
        for (int i = 0; i < total; i++)
        {
            int ch = info.Channels == 2 ? (i & 1) : 0;
            // Stereo streams interleave per byte (one byte = two nibbles of one channel).
            int nibbleIndex = info.Channels == 2 ? ((i >> 2) * 2 + (i & 1)) * 2 + ((i >> 1) & 1) : i;
            if ((nibbleIndex >> 1) >= compBytes) break; // Westwood's last chunk may drop the odd sample
            int b = d[p + (nibbleIndex >> 1)];
            int code = (nibbleIndex & 1) == 0 ? b & 0xF : b >> 4;
            int step = StepTable[idx[ch]];
            int diff = step >> 3;
            if ((code & 4) != 0) diff += step;
            if ((code & 2) != 0) diff += step >> 1;
            if ((code & 1) != 0) diff += step >> 2;
            if ((code & 8) != 0) diff = -diff;
            pred[ch] = Math.Clamp(pred[ch] + diff, -32768, 32767);
            idx[ch] = Math.Clamp(idx[ch] + IndexAdjust[code], 0, 88);
            outS.Add(info.Bits == 16 ? (short)pred[ch] : (short)(pred[ch] & 0xFF00));
        }
    }

    static void DecodeWs(byte[] d, int p, int cs, int us, List<short> outS)
    {
        int prev = 0x80, end = p + cs, produced = 0;
        void Put(int v) { prev = Math.Clamp(v, 0, 255); outS.Add((short)((prev - 128) << 8)); produced++; }
        while (produced < us && p < end)
        {
            int code = (sbyte)d[p++];
            int count = (code & 0x3F) + 1;
            switch ((code >> 6) & 3)
            {
                case 2:
                    if (((count - 1) & 0x20) != 0)
                    {
                        int delta = (count - 1) & 0x1F;
                        if ((delta & 0x10) != 0) delta -= 32;
                        Put(prev + delta);
                    }
                    else for (int i = 0; i < count && p < end; i++) Put(d[p++]);
                    break;
                case 1:
                    for (int i = 0; i < count && p < end; i++)
                    {
                        int b = d[p++];
                        Put(prev + Ws4Bit[b & 0xF]);
                        Put(prev + Ws4Bit[b >> 4]);
                    }
                    break;
                case 0:
                    for (int i = 0; i < count && p < end; i++)
                    {
                        int b = d[p++];
                        for (int s = 0; s < 8; s += 2) Put(prev + Ws2Bit[(b >> s) & 3]);
                    }
                    break;
                default:
                    for (int i = 0; i < count; i++) Put(prev);
                    break;
            }
        }
    }
}
