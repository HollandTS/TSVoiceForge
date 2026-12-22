using System.Text.Json;

namespace TSVoiceForge.Game;

public class VoiceSlot
{
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>True when this is a new sound made for this unit (not an existing game sound).</summary>
    public bool IsNew { get; set; }
    /// <summary>Sound it replaces in the unit's list (null for an added line).</summary>
    public string? ReplacesName { get; set; }
    /// <summary>When this line was last written to the game.</summary>
    public DateTime? InstalledAt { get; set; }
    /// <summary>Per-line volume (dB), applied before the effects. Non-destructive.</summary>
    public double VolumeDb { get; set; }
    /// <summary>User's own 'Say something like...' text (null = category example).</summary>
    public string? Script { get; set; }
    /// <summary>AI voice that was applied to this line's recording (null = your own voice).</summary>
    public string? AiVoice { get; set; }
}

/// <summary>Everything the user set up for one unit: its voice lines, prefix and effect chain.</summary>
public class UnitVoiceSet
{
    public string UnitId { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Preset { get; set; } = "Field radio (C&C infantry)";
    public string ChainJson { get; set; } = "";
    public List<VoiceSlot> Slots { get; set; } = new();
    /// <summary>AI voice applied to this unit's recordings (name shown to the user), or null.</summary>
    public string? AiModelName { get; set; }
}

/// <summary>Per-mod working folder: Documents\TS Voice Forge\&lt;mod&gt;\&lt;unit&gt;\.</summary>
public class Workspace
{
    public string Root { get; }
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public Workspace(string modName)
    {
        var baseDir = Environment.GetEnvironmentVariable("TSVF_WORKSPACE");   // test override
        Root = Path.Combine(string.IsNullOrEmpty(baseDir) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TS Voice Forge") : baseDir, Sanitize(modName));
        Directory.CreateDirectory(Root);
    }

    static string Sanitize(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    public string UnitDir(string unit) => Path.Combine(Root, Sanitize(unit));
    public string TakePath(string unit, string sound) => Path.Combine(UnitDir(unit), Sanitize(sound) + ".wav");
    public string TakesDir(string unit) => Path.Combine(UnitDir(unit), "takes");
    public string ExportDir => Path.Combine(Root, "_export");

    public UnitVoiceSet? LoadSet(string unit)
    {
        var p = Path.Combine(UnitDir(unit), "voiceset.json");
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<UnitVoiceSet>(File.ReadAllText(p)); } catch { return null; }
    }

    public void SaveSet(UnitVoiceSet set)
    {
        Directory.CreateDirectory(UnitDir(set.UnitId));
        File.WriteAllText(Path.Combine(UnitDir(set.UnitId), "voiceset.json"), JsonSerializer.Serialize(set, Opts));
    }

    public bool HasTake(string unit, string sound) => File.Exists(TakePath(unit, sound));
}
