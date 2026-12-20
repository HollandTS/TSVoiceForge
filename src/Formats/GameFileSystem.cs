namespace TSVoiceForge.Formats;

/// <summary>Where a file was found: a loose file, or a slice of a host file on disk.</summary>
public record FileLocation(string HostPath, long Offset, long Size, string Container);

/// <summary>
/// Virtual file system over a game folder: loose files first, then expand/ecache
/// MIXes, then the main MIXes and every MIX nested inside them.
/// </summary>
public class GameFileSystem
{
    readonly List<string> _dirs = new();
    readonly Dictionary<uint, FileLocation> _index = new();
    public List<MixFile> Mixes { get; } = new();
    public List<string> Log { get; } = new();

    static readonly string[] KnownNested =
    {
        "cache.mix","conquer.mix","local.mix","cameo.mix","isotemp.mix","isosnow.mix","temperat.mix","snow.mix",
        "sidec01.mix","sidec02.mix","sidecd01.mix","sidecd02.mix","sidenc01.mix","sidenc02.mix","sounds.mix","sounds01.mix",
        "speech01.mix","speech02.mix","audio.mix","audiomd.mix","cachemd.mix","conqmd.mix","localmd.mix","cameomd.mix",
        "ra2.mix","ra2md.mix","language.mix","langmd.mix","multi.mix","multimd.mix","generic.mix","genermd.mix",
        "isourb.mix","isourbmd.mix","isosno.mix","isosnomd.mix","isotem.mix","isotemmd.mix","urban.mix","urbanmd.mix",
        "neutral.mix","neutralmd.mix","e01sc01.mix","e01sc02.mix","e01scd01.mix","e01scd02.mix","e01vox01.mix","e01vox02.mix",
        "sidec03.mix","sidecd03.mix","sidect01.mix","sidect02.mix","speech03.mix","movies01.mix","movies02.mix"
    };
    static readonly Dictionary<uint, string> NestedNames = KnownNested.ToDictionary(MixFile.GetId, n => n);

    public void Mount(string gameDir)
    {
        _dirs.Clear(); _index.Clear(); Mixes.Clear(); Log.Clear();
        _dirs.Add(gameDir);
        foreach (var sub in new[] { "INI", "MIX", "Mix", "Data" })
        {
            var p = Path.Combine(gameDir, sub);
            if (Directory.Exists(p) && !_dirs.Contains(p, StringComparer.OrdinalIgnoreCase)) _dirs.Add(p);
        }

        // Every MIX lying loose in the search folders.
        var top = new List<string>();
        foreach (var d in _dirs)
            top.AddRange(Directory.GetFiles(d, "*.mix"));

        int Rank(string path)
        {
            var n = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            int num = 0;
            if (n.Length > 2 && int.TryParse(n[^2..], out var v)) num = v;
            if (n.StartsWith("expandmd")) return 0 + (99 - num);
            if (n.StartsWith("expand")) return 100 + (99 - num);
            if (n.StartsWith("ecache")) return 200 + (99 - num);
            if (n.StartsWith("elocal")) return 300 + (99 - num);
            if (n is "ra2md" or "langmd" or "tibsun") return 400;
            return 500;
        }
        foreach (var path in top.OrderBy(Rank).ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var mix = MixFile.Open(path);
                AddMix(mix, 0);
            }
            catch (Exception ex) { Log.Add($"Skipped {Path.GetFileName(path)}: {ex.Message}"); }
        }
    }

    void AddMix(MixFile mix, int depth)
    {
        Mixes.Add(mix);
        foreach (var e in mix.Entries)
            _index.TryAdd(e.Id, new FileLocation(mix.HostPath, mix.BodyOffset + e.Offset, e.Size, mix.DisplayName));

        if (depth >= 3) return;
        using var fs = new FileStream(mix.HostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var head = new byte[4];
        foreach (var e in mix.Entries)
        {
            if (e.Size < 64) continue;
            bool known = NestedNames.TryGetValue(e.Id, out var nestedName);
            fs.Position = mix.BodyOffset + e.Offset;
            fs.ReadExactly(head, 0, 4);
            uint flags = BitConverter.ToUInt32(head, 0);
            if (!known && flags != 0 && flags != MixFile.FlagChecksum && flags != MixFile.FlagEncrypted
                && flags != (MixFile.FlagChecksum | MixFile.FlagEncrypted)) continue;
            try
            {
                var nested = new MixFile(mix.HostPath, mix.BodyOffset + e.Offset, e.Size,
                    $"{mix.DisplayName}/{nestedName ?? e.Id.ToString("X8")}");
                nested.Parse();
                if (nested.Entries.Count == 0) continue;
                AddMix(nested, depth + 1);
            }
            catch { /* not a mix */ }
        }
    }

    public string? FindLoose(string name)
    {
        foreach (var d in _dirs)
        {
            var p = Path.Combine(d, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public FileLocation? Locate(string name)
    {
        var loose = FindLoose(name);
        if (loose != null) return new FileLocation(loose, 0, new FileInfo(loose).Length, "(loose file)");
        return _index.TryGetValue(MixFile.GetId(name), out var loc) ? loc : null;
    }

    public bool Exists(string name) => Locate(name) != null;

    public byte[]? Load(string name)
    {
        var loc = Locate(name);
        return loc == null ? null : Read(loc, 0, loc.Size);
    }

    public static byte[] Read(FileLocation loc, long offset, long count)
    {
        using var fs = new FileStream(loc.HostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        fs.Position = loc.Offset + offset;
        var buf = new byte[count];
        fs.ReadExactly(buf, 0, (int)count);
        return buf;
    }
}
