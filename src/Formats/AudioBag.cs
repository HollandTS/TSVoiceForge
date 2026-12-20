using System.Text;

namespace TSVoiceForge.Formats;

/// <summary>Red Alert 2 / Yuri's Revenge audio.idx + audio.bag.</summary>
public static class AudioBag
{
    public class Entry
    {
        public string Name = "";
        public int Offset, Size, SampleRate, Flags, ChunkSize;
    }

    public static List<Entry> ReadIndex(byte[] idx)
    {
        var list = new List<Entry>();
        if (idx.Length < 12 || Encoding.ASCII.GetString(idx, 0, 4) != "GABA") return list;
        int count = BitConverter.ToInt32(idx, 8);
        int recSize = BitConverter.ToInt32(idx, 4) == 1 ? 32 : 36;
        for (int i = 0; i < count; i++)
        {
            int p = 12 + i * recSize;
            if (p + recSize > idx.Length) break;
            string name = Encoding.ASCII.GetString(idx, p, 16).TrimEnd('\0');
            int z = name.IndexOf('\0'); if (z >= 0) name = name[..z];
            list.Add(new Entry
            {
                Name = name,
                Offset = BitConverter.ToInt32(idx, p + 16),
                Size = BitConverter.ToInt32(idx, p + 20),
                SampleRate = BitConverter.ToInt32(idx, p + 24),
                Flags = BitConverter.ToInt32(idx, p + 28),
                ChunkSize = recSize == 36 ? BitConverter.ToInt32(idx, p + 32) : 0
            });
        }
        return list;
    }

    /// <summary>Decodes one bag entry (PCM or IMA ADPCM, as XCC defines the flags).</summary>
    public static float[] Decode(Entry e, byte[] data)
    {
        int ch = (e.Flags & 1) != 0 ? 2 : 1;
        var outS = new List<float>();
        if ((e.Flags & 2) != 0)
        {
            for (int i = 0; i + 2 * ch <= data.Length; i += 2 * ch)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += BitConverter.ToInt16(data, i + 2 * c) / 32768f;
                outS.Add(s / ch);
            }
            return outS.ToArray();
        }
        // IMA ADPCM WAV blocks (Microsoft layout): per channel 4-byte header, then nibbles.
        int block = e.ChunkSize > 0 ? e.ChunkSize : 512 * ch;
        int[] steps = AudFile.StepTable;
        int[] adj = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };
        for (int b = 0; b + 4 * ch <= data.Length; b += block)
        {
            int len = Math.Min(block, data.Length - b);
            var pred = new int[ch]; var idx = new int[ch];
            var chanSamples = new List<int>[ch];
            for (int c = 0; c < ch; c++)
            {
                pred[c] = BitConverter.ToInt16(data, b + 4 * c);
                idx[c] = Math.Clamp((int)data[b + 4 * c + 2], 0, 88);
                chanSamples[c] = new List<int> { pred[c] };
            }
            int p = b + 4 * ch;
            while (p + 4 * ch <= b + len)
            {
                for (int c = 0; c < ch; c++)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int bt = data[p + c * 4 + k];
                        for (int nib = 0; nib < 2; nib++)
                        {
                            int code = nib == 0 ? bt & 0xF : bt >> 4;
                            int step = steps[idx[c]];
                            int diff = step >> 3;
                            if ((code & 4) != 0) diff += step;
                            if ((code & 2) != 0) diff += step >> 1;
                            if ((code & 1) != 0) diff += step >> 2;
                            if ((code & 8) != 0) diff = -diff;
                            pred[c] = Math.Clamp(pred[c] + diff, -32768, 32767);
                            idx[c] = Math.Clamp(idx[c] + adj[code], 0, 88);
                            chanSamples[c].Add(pred[c]);
                        }
                    }
                }
                p += 4 * ch;
            }
            int n = chanSamples.Min(l => l.Count);
            for (int i = 0; i < n; i++)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += chanSamples[c][i] / 32768f;
                outS.Add(s / ch);
            }
        }
        return outS.ToArray();
    }

    /// <summary>
    /// Adds or replaces sounds (16-bit mono PCM) in an audio.bag/audio.idx pair.
    /// Replaced sounds get fresh data appended; the index is rewritten sorted by name.
    /// </summary>
    public static void AddOrReplace(string bagPath, string idxPath, IDictionary<string, short[]> sounds, int sampleRate)
    {
        var entries = File.Exists(idxPath) ? ReadIndex(File.ReadAllBytes(idxPath)) : new List<Entry>();
        foreach (var f in new[] { bagPath, idxPath })
            if (File.Exists(f)) File.Copy(f, f + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"), true);

        using (var bag = new FileStream(bagPath, FileMode.OpenOrCreate, FileAccess.ReadWrite))
        {
            foreach (var kv in sounds)
            {
                string name = kv.Key.ToLowerInvariant();
                if (name.Length > 15) name = name[..15];
                entries.RemoveAll(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                bag.Seek(0, SeekOrigin.End);
                int offset = (int)bag.Position;
                var bytes = new byte[kv.Value.Length * 2];
                Buffer.BlockCopy(kv.Value, 0, bytes, 0, bytes.Length);
                bag.Write(bytes);
                entries.Add(new Entry { Name = name, Offset = offset, Size = bytes.Length, SampleRate = sampleRate, Flags = 4 | 2, ChunkSize = 0 });
            }
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        using var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("GABA"));
        bw.Write(2);
        bw.Write(entries.Count);
        foreach (var e in entries)
        {
            var nb = new byte[16];
            Encoding.ASCII.GetBytes(e.Name, 0, Math.Min(15, e.Name.Length), nb, 0);
            bw.Write(nb);
            bw.Write(e.Offset); bw.Write(e.Size); bw.Write(e.SampleRate); bw.Write(e.Flags); bw.Write(e.ChunkSize);
        }
        File.WriteAllBytes(idxPath, ms.ToArray());
    }
}
