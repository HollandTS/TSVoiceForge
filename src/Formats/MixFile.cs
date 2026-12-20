using System.Text;

namespace TSVoiceForge.Formats;

/// <summary>One file inside a MIX archive.</summary>
public struct MixEntry
{
    public uint Id;
    public int Offset;   // relative to body start
    public int Size;
}

/// <summary>
/// Tiberian Sun / Red Alert 2 MIX archive reader. Works on a file on disk or on a
/// nested MIX that lives inside another MIX (by absolute offset in the host file).
/// </summary>
public class MixFile
{
    public const uint FlagChecksum = 0x00010000;
    public const uint FlagEncrypted = 0x00020000;

    public string HostPath { get; }          // file on disk that holds the bytes
    public long StartOffset { get; }         // where this MIX starts inside HostPath
    public long Length { get; }
    public string DisplayName { get; }
    public uint Flags { get; private set; }
    public long BodyOffset { get; private set; } // absolute offset in host file
    public List<MixEntry> Entries { get; } = new();

    public MixFile(string hostPath, long startOffset, long length, string displayName)
    {
        HostPath = hostPath;
        StartOffset = startOffset;
        Length = length;
        DisplayName = displayName;
    }

    public static MixFile Open(string path)
    {
        var m = new MixFile(path, 0, new FileInfo(path).Length, Path.GetFileName(path));
        m.Parse();
        return m;
    }

    public void Parse()
    {
        using var fs = new FileStream(HostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        fs.Position = StartOffset;
        ParseFrom(fs);
    }

    void ParseFrom(Stream fs)
    {
        var br = new BinaryReader(fs);
        if (Length < 10) throw new InvalidDataException("Too small for a MIX file");
        uint first = br.ReadUInt32();
        bool tsFormat = (first & 0xFFFF) == 0;   // TD mixes start with a non-zero file count
        Stream s = fs;
        long headerSize;
        ushort count;
        if (!tsFormat)
        {
            // Old TD/RA style without flags
            fs.Position = StartOffset;
            count = br.ReadUInt16();
            br.ReadUInt32();
            Flags = 0;
            headerSize = 6;
        }
        else
        {
            Flags = first;
            if ((Flags & FlagEncrypted) != 0)
            {
                byte[] keySrc = br.ReadBytes(KeyDecryptor.SIZE_OF_ENCRYPTED_KEY);
                var bs = new BlowfishStream(fs, KeyDecryptor.DecryptBlowfishKey(keySrc));
                var hdr = new byte[6];
                bs.ReadExactly(hdr, 0, 6);
                count = BitConverter.ToUInt16(hdr, 0);
                var idx = new byte[count * 12];
                if (count > 0) bs.ReadExactly(idx, 0, idx.Length);
                ReadIndex(idx, count);
                // 4 flag bytes + 80 key bytes + (6 + 12n) rounded up to 8
                long encLen = 6 + 12L * count;
                long padded = (encLen + 7) / 8 * 8;
                BodyOffset = StartOffset + 4 + 80 + padded;
                Validate();
                return;
            }
            count = br.ReadUInt16();
            br.ReadUInt32();
            headerSize = 4 + 6;
        }
        var raw = br.ReadBytes(count * 12);
        if (raw.Length != count * 12) throw new InvalidDataException("Truncated MIX index");
        ReadIndex(raw, count);
        BodyOffset = StartOffset + headerSize + 12L * count;
        Validate();
    }

    void ReadIndex(byte[] idx, int count)
    {
        Entries.Clear();
        for (int i = 0; i < count; i++)
        {
            Entries.Add(new MixEntry
            {
                Id = BitConverter.ToUInt32(idx, i * 12),
                Offset = BitConverter.ToInt32(idx, i * 12 + 4),
                Size = BitConverter.ToInt32(idx, i * 12 + 8)
            });
        }
    }

    void Validate()
    {
        long bodyLen = Length - (BodyOffset - StartOffset);
        foreach (var e in Entries)
            if (e.Offset < 0 || e.Size < 0 || e.Offset + (long)e.Size > bodyLen)
                throw new InvalidDataException("MIX index points outside the file");
    }

    public byte[] Read(MixEntry e)
    {
        using var fs = new FileStream(HostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        fs.Position = BodyOffset + e.Offset;
        var buf = new byte[e.Size];
        fs.ReadExactly(buf, 0, e.Size);
        return buf;
    }

    public bool TryGet(string name, out MixEntry entry)
    {
        uint id = GetId(name);
        foreach (var e in Entries)
            if (e.Id == id) { entry = e; return true; }
        entry = default;
        return false;
    }

    /// <summary>TS/RA2 file id (CRC32 of the upper-cased, padded name).</summary>
    public static uint GetId(string fileName)
    {
        fileName = fileName.ToUpperInvariant().Replace('/', '\\');
        int a = fileName.Length >> 2;
        if ((fileName.Length & 3) != 0)
        {
            fileName += (char)(fileName.Length - (a << 2));
            int i = 3 - ((fileName.Length - 1) & 3);
            while (i-- > 0) fileName += fileName[a << 2];
        }
        return Crc32(Encoding.ASCII.GetBytes(fileName));
    }

    static uint[]? _table;
    static uint Crc32(byte[] data)
    {
        if (_table == null)
        {
            var t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            _table = t;
        }
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data) crc = (crc >> 8) ^ _table[(byte)(b ^ crc)];
        return ~crc;
    }

    /// <summary>
    /// Adds or replaces files in a MIX on disk. The archive is rewritten unencrypted
    /// (the game reads both), the index sorted by signed id as the engine expects.
    /// A backup copy is written next to it first.
    /// </summary>
    public static string AddOrReplace(string mixPath, IDictionary<string, byte[]> files, bool makeBackup = true)
    {
        var data = new Dictionary<uint, byte[]>();
        bool checksum = false;
        if (File.Exists(mixPath) && new FileInfo(mixPath).Length > 0)
        {
            var mix = Open(mixPath);
            checksum = (mix.Flags & FlagChecksum) != 0;
            using var fs = new FileStream(mixPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            foreach (var e in mix.Entries)
            {
                fs.Position = mix.BodyOffset + e.Offset;
                var buf = new byte[e.Size];
                fs.ReadExactly(buf, 0, e.Size);
                data[e.Id] = buf;
            }
        }
        foreach (var kv in files) data[GetId(kv.Key)] = kv.Value;

        // Keep XCC's filename database in sync when one exists, so tools still show names.
        uint lmdId = GetId("local mix database.dat");
        if (data.TryGetValue(lmdId, out var lmd))
        {
            var updated = LocalMixDatabase.AddNames(lmd, files.Keys);
            if (updated != null) data[lmdId] = updated;
        }

        string backup = "";
        if (makeBackup && File.Exists(mixPath))
        {
            backup = mixPath + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            File.Copy(mixPath, backup, true);
        }
        Write(mixPath, data, checksum);
        return backup;
    }

    public static void Write(string path, Dictionary<uint, byte[]> files, bool checksum = false)
    {
        var ids = files.Keys.OrderBy(id => (int)id).ToList();
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(checksum ? FlagChecksum : 0u);
            long bodySize = files.Values.Sum(f => (long)f.Length);
            bw.Write((ushort)ids.Count);
            bw.Write((uint)bodySize);
            int offset = 0;
            foreach (var id in ids)
            {
                bw.Write(id);
                bw.Write(offset);
                bw.Write(files[id].Length);
                offset += files[id].Length;
            }
            foreach (var id in ids) bw.Write(files[id]);
            if (checksum)
            {
                // SHA-1 of the body, as XCC writes it
                using var sha = System.Security.Cryptography.SHA1.Create();
                foreach (var id in ids) sha.TransformBlock(files[id], 0, files[id].Length, null, 0);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                bw.Write(sha.Hash!);
            }
        }
        File.Move(tmp, path, true);
    }
}

/// <summary>XCC "local mix database.dat" (filenames inside a mix). Only appends names.</summary>
public static class LocalMixDatabase
{
    public static byte[]? AddNames(byte[] data, IEnumerable<string> names)
    {
        try
        {
            // t_xcc_header: id[32], size@32, type@36, version@40; then count@44, names@48
            if (data.Length < 48) return null;
            string magic = Encoding.ASCII.GetString(data, 0, 24);
            if (!magic.StartsWith("XCC by Olaf")) return null;
            int count = BitConverter.ToInt32(data, 44);
            var list = new List<string>();
            int p = 48;
            for (int i = 0; i < count && p < data.Length; i++)
            {
                int end = Array.IndexOf(data, (byte)0, p);
                if (end < 0) return null;
                list.Add(Encoding.ASCII.GetString(data, p, end - p));
                p = end + 1;
            }
            var set = new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            foreach (var n in names) if (set.Add(n)) list.Add(n.ToLowerInvariant());
            using var ms = new MemoryStream();
            ms.Write(data, 0, 32);
            var body = new MemoryStream();
            foreach (var n in list) { var b = Encoding.ASCII.GetBytes(n); body.Write(b); body.WriteByte(0); }
            int total = 48 + (int)body.Length;
            ms.Write(BitConverter.GetBytes(total));
            ms.Write(data, 36, 8); // type + version
            ms.Write(BitConverter.GetBytes(list.Count));
            body.Position = 0;
            body.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}
