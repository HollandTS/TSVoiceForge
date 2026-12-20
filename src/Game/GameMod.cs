using System.Drawing;
using TSVoiceForge.Formats;

namespace TSVoiceForge.Game;

public enum GameKind { TiberianSun, Firestorm, RedAlert2, YurisRevenge }

public enum UnitKind { Infantry, Vehicle, Aircraft }

public class UnitInfo
{
    public string Id = "";
    public string Name = "";
    public UnitKind Kind;
    public string CameoName = "";
    public Bitmap? Cameo;
    public Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase);
    public override string ToString() => $"{Name} ({Id})";
}

public record VoiceCategory(string Key, string Label, string When, string[] Examples, bool Scream = false);

/// <summary>One loaded INI and where it lives.</summary>
public class IniSource
{
    public string Name = "";
    public IniFile Ini = new();
    public string? LoosePath;   // null when it only exists inside a MIX
}

/// <summary>A game or mod folder: its INIs, units, cameos and sounds.</summary>
public class GameMod
{
    public string GameDir { get; private set; } = "";
    public GameKind Kind { get; private set; }
    public bool IsRA2 => Kind is GameKind.RedAlert2 or GameKind.YurisRevenge;
    public GameFileSystem Files { get; } = new();
    public List<IniSource> RulesFiles { get; } = new();
    public List<IniSource> ArtFiles { get; } = new();
    public IniSource? SoundIni { get; private set; }
    public List<UnitInfo> Units { get; } = new();
    public HashSet<string> KnownSounds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
    Color[]? _cameoPal;
    List<AudioBag.Entry>? _bag;
    FileLocation? _bagLoc;

    public static readonly VoiceCategory[] TsCategories =
    {
        new("VoiceSelect", "Select", "Unit is clicked / selected", new[] { "Reporting!", "Awaiting orders.", "Ready for action.", "Sir?", "Standing by." }),
        new("VoiceMove", "Move", "Given a move order", new[] { "Moving out!", "On my way.", "Affirmative.", "You got it.", "Advancing." }),
        new("VoiceAttack", "Attack", "Given an attack order", new[] { "Engaging!", "Target acquired.", "Open fire!", "Taking it down.", "Weapons hot." }),
        new("VoiceFeedback", "Under fire", "Scattering / taking damage", new[] { "Taking heavy fire!", "Medic!", "Fall back!", "We're pinned down!" }),
        new("VoiceDie", "Death", "Killed (infantry death scream)", new[] { "Aaargh!", "(short scream)", "(groan)", "Nooo!" }, true),
        new("VoiceSpecialAttack", "Special attack", "Uses a special ability", new[] { "Deploying!", "Unleash it!", "Special weapon ready." }),
        new("VoiceEnter", "Enter", "Ordered into a transport/building", new[] { "Climbing in.", "Mounting up.", "Going in." }),
        new("VoiceCapture", "Capture", "Ordered to capture a building", new[] { "Taking control.", "Capturing.", "It's ours." }),
        new("VoiceDeploy", "Deploy", "Deploys (if your engine/extension reads it)", new[] { "Deploying.", "Setting up." }),
        new("DieSound", "Die sound", "Played when destroyed", new[] { "(explosion / scream)" }, true),
    };

    public static readonly VoiceCategory[] Ra2Categories =
    {
        TsCategories[0], TsCategories[1],
        new("VoiceAttack", "Attack", "Given an attack order", TsCategories[2].Examples),
        new("VoiceFeedback", "Under fire", "Scattering / taking damage", TsCategories[3].Examples),
        new("DieSound", "Death", "Killed", TsCategories[4].Examples, true),
        TsCategories[5], TsCategories[6], TsCategories[7],
        new("VoiceDeploy", "Deploy", "Deploys", TsCategories[8].Examples),
        new("VoiceUndeploy", "Undeploy", "Undeploys", new[] { "Packing up." }),
        new("VoiceCrashing", "Crashing", "Aircraft going down", new[] { "Mayday!" }, true),
    };

    public VoiceCategory[] Categories => IsRA2 ? Ra2Categories : TsCategories;

    public string ModName => new DirectoryInfo(GameDir).Name;

    public string KindLabel => Kind switch
    {
        GameKind.TiberianSun => "Tiberian Sun",
        GameKind.Firestorm => "Tiberian Sun: Firestorm",
        GameKind.RedAlert2 => "Red Alert 2",
        _ => "Yuri's Revenge"
    };

    public static bool LooksLikeGameDir(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        string[] marks = { "tibsun.mix", "ra2.mix", "ra2md.mix", "game.exe", "gamemd.exe", "TiberianSun.exe" };
        return marks.Any(m => File.Exists(Path.Combine(dir, m)) || File.Exists(Path.Combine(dir, "MIX", m)));
    }

    public void Load(string dir, Action<string>? progress = null)
    {
        GameDir = dir;
        Units.Clear(); RulesFiles.Clear(); ArtFiles.Clear(); KnownSounds.Clear(); Warnings.Clear();
        _bag = null; _bagLoc = null;
        progress?.Invoke("Reading MIX files...");
        Files.Mount(dir);
        Warnings.AddRange(Files.Log);

        bool yr = Files.Exists("rulesmd.ini") || File.Exists(Path.Combine(dir, "ra2md.mix")) || File.Exists(Path.Combine(dir, "gamemd.exe"));
        bool ra2 = !yr && (File.Exists(Path.Combine(dir, "ra2.mix")) || Files.Exists("ra2.mix"));
        if (yr) Kind = GameKind.YurisRevenge;
        else if (ra2) Kind = GameKind.RedAlert2;
        else Kind = Files.Exists("firestrm.ini") || Files.Exists("sound01.ini") ? GameKind.Firestorm : GameKind.TiberianSun;

        progress?.Invoke("Reading INI files...");
        string[] rules, art; string sound;
        switch (Kind)
        {
            case GameKind.YurisRevenge: rules = new[] { "rulesmd.ini" }; art = new[] { "artmd.ini" }; sound = "soundmd.ini"; break;
            case GameKind.RedAlert2: rules = new[] { "rules.ini" }; art = new[] { "art.ini" }; sound = "sound.ini"; break;
            case GameKind.Firestorm: rules = new[] { "rules.ini", "firestrm.ini" }; art = new[] { "art.ini", "artfs.ini" }; sound = Files.Exists("sound01.ini") ? "sound01.ini" : "sound.ini"; break;
            default: rules = new[] { "rules.ini" }; art = new[] { "art.ini" }; sound = "sound.ini"; break;
        }
        foreach (var r in rules) { var s = LoadIni(r); if (s != null) RulesFiles.Add(s); }
        foreach (var a in art) { var s = LoadIni(a); if (s != null) ArtFiles.Add(s); }
        SoundIni = LoadIni(sound);
        if (RulesFiles.Count == 0) throw new FileNotFoundException("No rules INI found in this folder or its MIX files.");
        if (SoundIni == null) Warnings.Add($"{sound} not found - sound lists cannot be updated.");

        var rulesMerged = Merge(RulesFiles);
        var artMerged = Merge(ArtFiles);

        if (SoundIni != null)
        {
            foreach (var v in SoundIni.Ini.ListValues("SoundList")) KnownSounds.Add(v);
            foreach (var s in SoundIni.Ini.Parse().Keys) KnownSounds.Add(s);
        }

        _cameoPal = ShpFile.LoadPalette(Files.Load("cameo.pal")) ?? ShpFile.LoadPalette(Files.Load("unittem.pal"));
        if (_cameoPal == null) Warnings.Add("cameo.pal not found - cameos are not shown.");

        progress?.Invoke("Loading units and cameos...");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (list, kind) in new[] { ("InfantryTypes", UnitKind.Infantry), ("VehicleTypes", UnitKind.Vehicle), ("AircraftTypes", UnitKind.Aircraft) })
        {
            foreach (var id in RulesFiles.SelectMany(f => f.Ini.ListValues(list)))
            {
                if (!seen.Add(id)) continue;
                rulesMerged.TryGetValue(id, out var sec);
                sec ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var u = new UnitInfo { Id = id, Kind = kind, Keys = new Dictionary<string, string>(sec, StringComparer.OrdinalIgnoreCase) };
                u.Name = sec.TryGetValue("Name", out var n) && n.Length > 0 ? n : sec.TryGetValue("UIName", out var ui) ? $"{id} [{ui}]" : id;
                string image = sec.TryGetValue("Image", out var im) && im.Length > 0 ? im : id;
                string? cameo = null;
                if (artMerged.TryGetValue(id, out var a1) && a1.TryGetValue("Cameo", out var c1)) cameo = c1;
                else if (artMerged.TryGetValue(image, out var a2) && a2.TryGetValue("Cameo", out var c2)) cameo = c2;
                u.CameoName = cameo ?? "";
                if (cameo != null && _cameoPal != null && !cameo.Equals("xxicon", StringComparison.OrdinalIgnoreCase))
                {
                    var shp = Files.Load(cameo + ".shp");
                    if (shp != null) { try { u.Cameo = ShpFile.RenderFrame(shp, _cameoPal); } catch { } }
                }
                Units.Add(u);
            }
        }
    }

    IniSource? LoadIni(string name)
    {
        var loose = Files.FindLoose(name);
        if (loose != null) return new IniSource { Name = name, Ini = IniFile.Load(loose), LoosePath = loose };
        var data = Files.Load(name);
        if (data == null) return null;
        return new IniSource { Name = name, Ini = IniFile.FromBytes(data) };
    }

    static Dictionary<string, Dictionary<string, string>> Merge(List<IniSource> files)
    {
        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
            foreach (var (sec, kv) in f.Ini.Parse())
            {
                if (!merged.TryGetValue(sec, out var d)) merged[sec] = d = new(StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in kv) d[k] = v;
            }
        return merged;
    }

    // ------------------------------------------------------------ voices

    /// <summary>The sound names a unit's voice key currently plays (expanding RA2 sound entries).</summary>
    public List<string> ResolveVoice(UnitInfo u, string key)
    {
        var result = new List<string>();
        if (!u.Keys.TryGetValue(key, out var val) || val.Length == 0 || val.Equals("none", StringComparison.OrdinalIgnoreCase)) return result;
        if (!IsRA2)
        {
            result.AddRange(val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return result;
        }
        result.AddRange(Ra2SoundFiles(val));
        return result;
    }

    public List<string> Ra2SoundFiles(string entry)
    {
        var list = new List<string>();
        if (SoundIni == null) return list;
        var parsed = SoundIni.Ini.Parse();
        if (parsed.TryGetValue(entry, out var sec) && sec.TryGetValue("Sounds", out var sounds))
            foreach (var s in sounds.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                list.Add(s.TrimStart('$', '~'));
        return list;
    }

    /// <summary>Decodes a sound that ships with the game, for reference playback.</summary>
    public float[]? LoadOriginal(string sound, out int rate)
    {
        rate = 22050;
        try
        {
            if (!IsRA2)
            {
                var data = Files.Load(sound + ".aud") ?? Files.Load(sound);
                return data == null ? null : AudFile.Decode(data, out rate);
            }
            var wav = Files.FindLoose(sound + ".wav");
            if (wav != null) return Audio.WavIO.Load(wav, out rate);
            if (_bag == null)
            {
                foreach (var pair in new[] { ("audiomd.idx", "audiomd.bag"), ("audio.idx", "audio.bag") })
                {
                    var idx = Files.Load(pair.Item1);
                    var loc = Files.Locate(pair.Item2);
                    if (idx == null || loc == null) continue;
                    var entries = AudioBag.ReadIndex(idx);
                    if (_bag == null) { _bag = entries; _bagLoc = loc; }
                    else { _bag.AddRange(entries); }
                    break;
                }
                _bag ??= new();
            }
            var e = _bag.FirstOrDefault(b => b.Name.Equals(sound, StringComparison.OrdinalIgnoreCase));
            if (e == null || _bagLoc == null) return null;
            rate = e.SampleRate;
            return AudioBag.Decode(e, GameFileSystem.Read(_bagLoc, e.Offset, e.Size));
        }
        catch { return null; }
    }

    public bool SoundExistsInGame(string sound)
    {
        if (!IsRA2) return Files.Exists(sound + ".aud");
        return LoadOriginal(sound, out _) != null;
    }

    // ------------------------------------------------------------ writing

    /// <summary>Folder where loose INIs live (so an extracted INI lands next to its siblings).</summary>
    string LooseIniDir()
    {
        var any = RulesFiles.Concat(ArtFiles).Append(SoundIni).FirstOrDefault(s => s?.LoosePath != null);
        return any?.LoosePath != null ? Path.GetDirectoryName(any.LoosePath)! : GameDir;
    }

    void EnsureLoose(IniSource src, List<string> report)
    {
        if (src.LoosePath != null) return;
        src.LoosePath = Path.Combine(LooseIniDir(), src.Name);
        report.Add($"Extracted {src.Name} from its MIX to {src.LoosePath} (a loose INI overrides the MIX copy).");
    }

    static void Backup(string path, HashSet<string> done)
    {
        if (!File.Exists(path) || !done.Add(path)) return;
        File.Copy(path, path + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"), true);
    }

    /// <summary>Writes a unit's voice key into the rules file that currently defines it.</summary>
    public void SetUnitKey(UnitInfo u, string key, string value, List<string> report, HashSet<string> backedUp)
    {
        var target = RulesFiles.LastOrDefault(f => f.Ini.HasKey(u.Id, key))
                     ?? RulesFiles.LastOrDefault(f => f.Ini.HasSection(u.Id))
                     ?? RulesFiles[0];
        EnsureLoose(target, report);
        Backup(target.LoosePath!, backedUp);
        target.Ini.Set(u.Id, key, value);
        target.Ini.Save(target.LoosePath);
        u.Keys[key] = value;
        report.Add($"{target.Name}: [{u.Id}] {key}={value}");
    }

    /// <summary>TS/FS: registers sounds in [SoundList] and gives each a section with a priority.</summary>
    public void RegisterTsSounds(IEnumerable<(string name, bool scream)> sounds, List<string> report, HashSet<string> backedUp)
    {
        if (SoundIni == null) { report.Add("No sound INI found - add the names to [SoundList] yourself."); return; }
        EnsureLoose(SoundIni, report);
        Backup(SoundIni.LoosePath!, backedUp);
        foreach (var (name, scream) in sounds)
        {
            int idx = SoundIni.Ini.AddListValue("SoundList", name);
            if (idx >= 0) report.Add($"{SoundIni.Name}: [SoundList] {idx:000}={name}");
            if (!SoundIni.Ini.HasSection(name))
                SoundIni.Ini.Set(name, "Priority", scream ? "50" : "100");
            KnownSounds.Add(name);
        }
        SoundIni.Ini.Save(SoundIni.LoosePath);
    }

    /// <summary>RA2/YR: writes a sound entry (e.g. [MYUNITSelect]) listing the bag sounds.</summary>
    public void SetRa2SoundEntry(string entry, IEnumerable<string> files, bool scream, List<string> report, HashSet<string> backedUp)
    {
        if (SoundIni == null) { report.Add("No sound INI found."); return; }
        EnsureLoose(SoundIni, report);
        Backup(SoundIni.LoosePath!, backedUp);
        bool isNew = !SoundIni.Ini.HasSection(entry);
        SoundIni.Ini.Set(entry, "Sounds", string.Join(" ", files));
        if (isNew)
        {
            SoundIni.Ini.AddListValue("SoundList", entry);
            SoundIni.Ini.Set(entry, "Control", "random");
            SoundIni.Ini.Set(entry, "Priority", scream ? "low" : "normal");
            SoundIni.Ini.Set(entry, "Type", "screen");
            SoundIni.Ini.Set(entry, "Limit", "1");
        }
        SoundIni.Ini.Save(SoundIni.LoosePath);
        KnownSounds.Add(entry);
        report.Add($"{SoundIni.Name}: [{entry}] Sounds={string.Join(" ", files)}");
    }
}
