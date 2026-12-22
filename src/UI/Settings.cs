using System.Text.Json;

namespace TSVoiceForge.UI;

public class AppSettings
{
    public string LastGameDir { get; set; } = "";
    public List<string> RecentGames { get; set; } = new();
    public string InputDevice { get; set; } = "";
    public string OutputDevice { get; set; } = "";
    public float InputGain { get; set; } = 1f;
    public bool Countdown { get; set; } = true;
    public bool AutoStop { get; set; } = true;
    public bool AutoTrim { get; set; } = true;
    public bool AutoDenoise { get; set; } = false;
    public bool AutoAdvance { get; set; } = true;
    public int InstallMode { get; set; } = 2;   // 0 export folder, 1 loose in game, 2 into MIX
    public string ExportDir { get; set; } = "";
    public Dictionary<string, string> MixPathPerGame { get; set; } = new();
    public bool UpdateIni { get; set; } = true;
    public bool Normalize { get; set; } = true;
    public int OutputRate { get; set; } = 22050;
    public double NoiseReduction { get; set; } = 18;
    public double NoiseSensitivity { get; set; } = 6;
    public string CustomPresetsJson { get; set; } = "";
    public double MaxRecordSec { get; set; } = 0;        // 0 = auto (3x the original, at least 3 s)
    public double AutoStopSilence { get; set; } = 1.2;   // seconds of silence before auto-stop
    public bool DoubleClickPlaysMine { get; set; }
    public string VcUrl { get; set; } = "http://127.0.0.1:18888";   // VCClient server (AI voice)
    public string VcToken { get; set; } = "";
    public string VcExePath { get; set; } = "";
    public string VcModelId { get; set; } = "";
    public string VcModelName { get; set; } = "";

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TSVoiceForge", "settings.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    /// <summary>Test runs never write the user's settings.</summary>
    public static bool ReadOnly;

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
