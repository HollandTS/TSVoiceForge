using System.Runtime.InteropServices;

namespace TSVoiceForge.Audio;

/// <summary>
/// Real voice conversion (RVC) through w-okada's VCClient running on this PC: your words, timing and
/// emotion, re-spoken by another voice. Results are cached, so tweaking later effects stays instant.
/// </summary>
public class AiVoiceEffect : Effect
{
    public override string Type => "AI voice (VCClient)";
    public override string Description => "A different voice with AI (RVC), via the free VCClient app. Pick a voice below; pitch: 0 = same gender, +12 male → female voice, -12 female → male. Keep it first in the chain.";

    // connection, set from the app settings
    public static string ServerUrl { get; set; } = "http://127.0.0.1:18888";
    public static string? Token { get; set; }

    public string ModelId { get => Text.GetValueOrDefault("model", ""); set => Text["model"] = value; }
    public string ModelName { get => Text.GetValueOrDefault("modelName", ""); set => Text["modelName"] = value; }

    /// <summary>The voice picked last; new AI voice effects start with it.</summary>
    public static string DefaultModelId { get; set; } = "";
    public static string DefaultModelName { get; set; } = "";

    public AiVoiceEffect()
    {
        if (!string.IsNullOrEmpty(DefaultModelId)) { ModelId = DefaultModelId; ModelName = DefaultModelName; }
        Add("pitch", "Pitch shift", -24, 24, 0, " st", 0);
        Add("index", "Voice likeness (index)", 0, 1, 0.5, "", 2);
        Add("protect", "Protect consonants", 0, 0.5, 0.33, "", 2);
        var lv = Add("level", "Loudness", 0, 1, 1, "", 0); lv.Choices = new[] { "As the AI returns it", "Keep my loudness" };
        Add("mix", "Mix (original ↔ AI)", 0, 1, 1, "", 2);
    }

    // ---------------------------------------------------------------- cache

    static readonly object CacheLock = new();
    static readonly Dictionary<string, float[]> Cache = new();
    static readonly LinkedList<string> CacheOrder = new();
    const int CacheMax = 64;

    public static void ClearCache() { lock (CacheLock) { Cache.Clear(); CacheOrder.Clear(); } }

    string Key(float[] x, int rate)
    {
        ulong h = 14695981039346656037UL;
        foreach (byte b in MemoryMarshal.AsBytes(x.AsSpan())) { h ^= b; h *= 1099511628211UL; }
        return $"{h:x16}|{x.Length}|{rate}|{ServerUrl}|{ModelId}|{(int)this["pitch"]}|{this["index"]:0.00}|{this["protect"]:0.00}";
    }

    public override float[] Process(float[] x, int rate)
    {
        if (string.IsNullOrEmpty(ModelId))
            throw new VcException("nomodel", "AI voice: no voice picked yet. Select the AI voice effect on the 🎛 Voice FX tab and choose a voice.");
        if (x.Length < rate / 20) return (float[])x.Clone();

        string key = Key(x, rate);
        float[]? y;
        lock (CacheLock) Cache.TryGetValue(key, out y);
        if (y == null)
        {
            using var client = new VcClient(ServerUrl, Token);
            y = client.ConvertAsync(x, rate, new VcRequest(ModelId, (int)Math.Round(this["pitch"]), this["index"], this["protect"]))
                      .GetAwaiter().GetResult();
            lock (CacheLock)
            {
                Cache[key] = y;
                CacheOrder.AddLast(key);
                while (CacheOrder.Count > CacheMax) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
            }
        }
        var o = (float[])y.Clone();
        if (this["level"] >= 0.5)
        {
            double a = ActiveRms(x), b = ActiveRms(o);
            if (a > 1e-6 && b > 1e-6) DspUtil.Gain(o, DspUtil.ToDb(a / b));
        }
        double mix = this["mix"];
        return mix >= 0.999 ? o : MixDryWet(x, o, mix);
    }

    /// <summary>RMS of the louder half of 20 ms blocks (ignores silence).</summary>
    static double ActiveRms(float[] x)
    {
        int win = 882;
        var e = new List<double>();
        for (int i = 0; i + win <= x.Length; i += win)
        {
            double s = 0;
            for (int j = 0; j < win; j++) s += x[i + j] * x[i + j];
            e.Add(s / win);
        }
        if (e.Count == 0) return 0;
        e.Sort();
        var top = e.Skip(e.Count / 2).ToList();
        return Math.Sqrt(top.Average());
    }
}
