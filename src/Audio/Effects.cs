using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TSVoiceForge.Audio;

public class Param
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public double Min { get; set; }
    public double Max { get; set; }
    public double Value { get; set; }
    public double Default { get; set; }
    public string Unit { get; set; } = "";
    public int Decimals { get; set; } = 1;
    public string[]? Choices { get; set; }  // shows a dropdown instead of a slider

    public Param() { }
    public Param(string key, string label, double min, double max, double def, string unit = "", int dec = 1)
    { Key = key; Label = label; Min = min; Max = max; Value = Default = def; Unit = unit; Decimals = dec; }
}

/// <summary>An effect in the chain. Processes a whole mono clip at a time.</summary>
public abstract class Effect
{
    public abstract string Type { get; }
    public abstract string Description { get; }
    public bool Enabled { get; set; } = true;
    public List<Param> Params { get; } = new();
    /// <summary>Text settings (e.g. the AI voice's model id); saved with the chain.</summary>
    public Dictionary<string, string> Text { get; } = new();

    protected Param Add(string key, string label, double min, double max, double def, string unit = "", int dec = 1)
    {
        var p = new Param(key, label, min, max, def, unit, dec);
        Params.Add(p);
        return p;
    }

    public double this[string key]
    {
        get => Params.First(p => p.Key == key).Value;
        set { var p = Params.First(p => p.Key == key); p.Value = Math.Clamp(value, p.Min, p.Max); }
    }

    public abstract float[] Process(float[] x, int rate);

    protected static float[] MixDryWet(float[] dry, float[] wet, double mix)
    {
        var o = new float[Math.Max(dry.Length, wet.Length)];
        for (int i = 0; i < o.Length; i++)
        {
            float d = i < dry.Length ? dry[i] : 0, w = i < wet.Length ? wet[i] : 0;
            o[i] = (float)(d * (1 - mix) + w * mix);
        }
        return o;
    }

    protected static float[] WithTail(float[] x, int tail)
    {
        var o = new float[x.Length + tail];
        Array.Copy(x, o, x.Length);
        return o;
    }
}

// ---------------------------------------------------------------- voice

public class VoiceShiftEffect : Effect
{
    public override string Type => "Pitch & Formant";
    public override string Description => "Changes pitch and vocal-tract size independently, keeping the timing. Formant down = bigger/deeper body, up = smaller.";
    public VoiceShiftEffect()
    {
        Add("pitch", "Pitch", -12, 12, 0, " st");
        Add("formant", "Formant (voice size)", -12, 12, 0, " st");
        var a = Add("algo", "Algorithm", 0, 1, 0, "", 0); a.Choices = new[] { "Natural (WSOLA)", "Smooth (phase vocoder)" };
    }
    public override float[] Process(float[] x, int rate) => VoiceShifter.Shift(x, rate, this["pitch"], this["formant"], this["algo"] >= 0.5);
}

public class SpeedEffect : Effect
{
    public override string Type => "Speed (tempo)";
    public override string Description => "Speeds the delivery up or down without changing pitch. Game voices are short: 1.1-1.2 makes lines snappier.";
    public SpeedEffect() { Add("speed", "Speed", 0.5, 2.0, 1.0, "x", 2); }
    public override float[] Process(float[] x, int rate) => VoiceShifter.Stretch(x, rate, 1.0 / this["speed"]);
}

public class RobotEffect : Effect
{
    public override string Type => "Robot";
    public override string Description => "Flattens the voice onto a fixed robotic pitch (phase reset at the robot frequency).";
    public RobotEffect() { Add("freq", "Robot pitch", 40, 300, 110, " Hz", 0); Add("mix", "Mix", 0, 1, 1, "", 2); }
    public override float[] Process(float[] x, int rate)
    {
        int N = 1024;
        int hop = Math.Max(32, (int)(rate / this["freq"]));
        // Overlap-add with every frame's phase zeroed: each frame becomes a pulse, repeated every hop.
        var win = Stft.Hann(N);
        var y = new double[x.Length + N];
        var norm = new double[x.Length + N];
        var buf = new Complex[N];
        for (int start = -N / 2; start < x.Length; start += hop)
        {
            for (int i = 0; i < N; i++) { int k = start + i; buf[i] = new Complex(k >= 0 && k < x.Length ? x[k] * win[i] : 0, 0); }
            Fft.Transform(buf, false);
            for (int k = 0; k < N; k++) buf[k] = new Complex(buf[k].Magnitude, 0);
            Fft.Transform(buf, true);
            for (int i = 0; i < N; i++)
            {
                int k = start + i, src = (i + N / 2) % N; // centre the pulse
                if (k < 0 || k >= y.Length) continue;
                y[k] += buf[src].Real * win[i];
                norm[k] += win[i] * win[i];
            }
        }
        var o = new float[x.Length];
        double avg = norm.Skip(N).Take(Math.Max(1, x.Length - N)).DefaultIfEmpty(1).Average();
        for (int i = 0; i < o.Length; i++) o[i] = (float)(y[i] / Math.Max(avg, 1e-6));
        MatchLevel(x, o);
        return MixDryWet(x, o, this["mix"]);
    }
    internal static void MatchLevel(float[] reference, float[] y)
    {
        double a = DspUtil.Rms(reference, 0, reference.Length), b = DspUtil.Rms(y, 0, y.Length);
        if (b > 1e-7) { float g = (float)(a / b); for (int i = 0; i < y.Length; i++) y[i] *= g; }
    }
}

public class WhisperEffect : Effect
{
    public override string Type => "Whisper";
    public override string Description => "Replaces the voiced tone with breath noise (random phases). Good for stealth/ghost units.";
    public WhisperEffect() { Add("mix", "Mix", 0, 1, 1, "", 2); }
    public override float[] Process(float[] x, int rate)
    {
        var rnd = new Random(7);
        var y = Stft.Process(x, 512, 128, (f, spec) =>
        {
            for (int k = 0; k <= 256; k++) spec[k] = Complex.FromPolarCoordinates(spec[k].Magnitude, rnd.NextDouble() * 2 * Math.PI);
        });
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
}

public class VocoderEffect : Effect
{
    public override string Type => "Synth vocoder";
    public override string Description => "Puts your words onto a buzzing synth carrier - classic machine/AI voice.";
    public VocoderEffect()
    {
        Add("freq", "Carrier pitch", 40, 400, 120, " Hz", 0);
        Add("bright", "Brightness", 0, 1, 0.5, "", 2);
        Add("mix", "Mix", 0, 1, 0.8, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        double f0 = this["freq"], bright = this["bright"];
        var carrier = new float[x.Length];
        double ph = 0, ph2 = 0;
        for (int i = 0; i < x.Length; i++)
        {
            ph += f0 / rate; ph -= Math.Floor(ph);
            ph2 += f0 * 1.007 / rate; ph2 -= Math.Floor(ph2);
            carrier[i] = (float)((2 * ph - 1) * 0.5 + (2 * ph2 - 1) * 0.5);
        }
        var rnd = new Random(3);
        for (int i = 0; i < x.Length; i++) carrier[i] += (float)((rnd.NextDouble() * 2 - 1) * 0.05 * bright);
        const int N = 1024, hop = 256;
        int lifter = Math.Max(8, rate / 900);
        var envs = new List<double[]>();
        Stft.Process(x, N, hop, (f, spec) => envs.Add(SpectralEnvelope(spec, N, lifter)));
        var y = Stft.Process(carrier, N, hop, (f, spec) =>
        {
            if (f >= envs.Count) return;
            var ec = SpectralEnvelope(spec, N, lifter);
            for (int k = 0; k <= N / 2; k++)
            {
                double tilt = Math.Pow(1 + k / (double)(N / 2), bright * 2);
                spec[k] *= envs[f][k] / Math.Max(ec[k], 1e-9) * tilt;
            }
        });
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
    internal static double[] SpectralEnvelope(Complex[] spec, int n, int lifter)
    {
        var c = new Complex[n];
        for (int k = 0; k <= n / 2; k++) { c[k] = Math.Log(spec[k].Magnitude + 1e-9); if (k > 0 && k < n / 2) c[n - k] = c[k]; }
        Fft.Transform(c, true);
        for (int q = lifter; q <= n - lifter; q++) c[q] = Complex.Zero;
        Fft.Transform(c, false);
        var env = new double[n / 2 + 1];
        for (int k = 0; k <= n / 2; k++) env[k] = Math.Exp(c[k].Real);
        return env;
    }
}

public class HarmonizerEffect : Effect
{
    public override string Type => "Harmonizer";
    public override string Description => "Layers pitch-shifted copies of your voice: octave down for monsters, a fifth for aliens.";
    public HarmonizerEffect()
    {
        Add("octdown", "Octave down", 0, 1, 0.5, "", 2);
        Add("fifth", "Fifth up", 0, 1, 0, "", 2);
        Add("octup", "Octave up", 0, 1, 0, "", 2);
        Add("dry", "Original voice", 0, 1, 1, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        var o = new float[x.Length];
        void Layer(double semis, double amt)
        {
            if (amt <= 0.001) return;
            var s = VoiceShifter.Shift(x, rate, semis, semis * 0.5);
            for (int i = 0; i < o.Length && i < s.Length; i++) o[i] += (float)(s[i] * amt);
        }
        for (int i = 0; i < o.Length; i++) o[i] = (float)(x[i] * this["dry"]);
        Layer(-12, this["octdown"]);
        Layer(7, this["fifth"]);
        Layer(12, this["octup"]);
        return o;
    }
}

// ---------------------------------------------------------------- tone

public class EqEffect : Effect
{
    public override string Type => "Equalizer";
    public override string Description => "Low cut, bass, presence and air. Cut lows to remove rumble and boominess.";
    public EqEffect()
    {
        Add("hp", "Low cut", 20, 600, 80, " Hz", 0);
        Add("low", "Bass (200 Hz)", -18, 18, 0, " dB");
        Add("mid", "Mid (1 kHz)", -18, 18, 0, " dB");
        Add("pres", "Presence (3 kHz)", -18, 18, 2, " dB");
        Add("high", "Air (8 kHz)", -18, 18, 0, " dB");
        Add("lp", "High cut", 2000, 20000, 20000, " Hz", 0);
    }
    public override float[] Process(float[] x, int rate)
    {
        var y = (float[])x.Clone();
        new Biquad(Biquad.Kind.HighPass, rate, this["hp"], 0.707).Apply(y);
        new Biquad(Biquad.Kind.LowShelf, rate, 200, 0.707, this["low"]).Apply(y);
        new Biquad(Biquad.Kind.Peak, rate, 1000, 0.9, this["mid"]).Apply(y);
        new Biquad(Biquad.Kind.Peak, rate, 3000, 1.0, this["pres"]).Apply(y);
        new Biquad(Biquad.Kind.HighShelf, rate, 8000, 0.707, this["high"]).Apply(y);
        if (this["lp"] < rate * 0.45) { new Biquad(Biquad.Kind.LowPass, rate, this["lp"], 0.707).Apply(y); }
        return y;
    }
}

public class RadioEffect : Effect
{
    public override string Type => "Radio / comms";
    public override string Description => "Band-limited field radio: narrow band and saturation, the classic C&C infantry sound. Mic noise in the gaps is cleaned BEFORE the saturation (so it is not blown up), and the optional hiss only plays while the voice does.";
    public RadioEffect()
    {
        Add("lo", "Low cut", 100, 1200, 300, " Hz", 0);
        Add("hi", "High cut", 1500, 8000, 3800, " Hz", 0);
        Add("drive", "Saturation", 0, 1, 0.3, "", 2);
        Add("clean", "Gap cleanup", 0, 60, 40, " dB", 0);
        Add("noise", "Hiss (follows voice)", 0, 0.1, 0.0, "", 3);
        var c = Add("click", "Squelch clicks", 0, 1, 1, "", 0); c.Choices = new[] { "Off", "On" };
        Add("mix", "Mix", 0, 1, 1, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        var y = (float[])x.Clone();
        for (int pass = 0; pass < 2; pass++)
        {
            new Biquad(Biquad.Kind.HighPass, rate, this["lo"], 0.707).Apply(y);
            new Biquad(Biquad.Kind.LowPass, rate, this["hi"], 0.707).Apply(y);
        }
        new Biquad(Biquad.Kind.Peak, rate, 1800, 1.2, 4).Apply(y);
        // Clean the gaps before saturating: tanh would lift the noise floor by up to 20 dB.
        var open = RadioUtil.VoiceGate(y, rate, 60);
        if (this["clean"] > 0.5) RadioUtil.ApplyGate(y, open, rate, this["clean"]);
        RadioUtil.Saturate(y, this["drive"] * 12);
        double n = this["noise"];
        if (n > 0)
        {
            var rnd = new Random(11);
            var hiss = new Biquad(Biquad.Kind.BandPass, rate, 3000, 0.5);
            float pk = Math.Max(1e-4f, DspUtil.Peak(y));
            for (int i = 0; i < y.Length; i++) y[i] += (float)(hiss.Process((float)(rnd.NextDouble() * 2 - 1)) * n * 3 * pk * open[i]);
        }
        if (this["click"] >= 0.5) RadioUtil.Clicks(y, rate, open);
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
}

/// <summary>Shared pieces of the radio effects.</summary>
static class RadioUtil
{
    /// <summary>Smooth 0..1 "voice present" curve per sample: 1 while the level is clearly above the noise floor, with hold and soft edges.</summary>
    public static float[] VoiceGate(float[] x, int rate, double holdMs)
    {
        var g = new float[x.Length];
        if (x.Length == 0) return g;
        int win = Math.Max(1, rate / 200);
        var env = DspUtil.EnvelopeDb(x, win);
        double peak = env.Max();
        var sorted = env.OrderBy(v => v).ToArray();
        double floor = sorted[(int)(sorted.Length * 0.1)];
        double thr = Math.Min(Math.Max(peak - 45, floor + 9), peak - 12);
        int hold = (int)(holdMs / 5), h = 0;
        var open = new bool[env.Length];
        for (int i = 0; i < env.Length; i++) { if (env[i] > thr) h = hold + 1; open[i] = h-- > 0; }
        { var src = (bool[])open.Clone(); for (int i = 2; i < env.Length; i++) if (src[i]) { open[i - 1] = true; open[i - 2] = true; } }
        double v = 0, up = Math.Exp(-1.0 / (rate * 0.002)), down = Math.Exp(-1.0 / (rate * 0.04));
        for (int i = 0; i < x.Length; i++)
        {
            double t = open[Math.Min(open.Length - 1, i / win)] ? 1 : 0;
            v = t > v ? up * v + (1 - up) * t : down * v + (1 - down) * t;
            g[i] = (float)v;
        }
        return g;
    }

    public static void ApplyGate(float[] y, float[] open, int rate, double rangeDb)
    {
        double floor = DspUtil.FromDb(-rangeDb);
        for (int i = 0; i < y.Length; i++) y[i] *= (float)(floor + (1 - floor) * open[i]);
    }

    /// <summary>Peak-relative tanh saturation (same character whatever the input level).</summary>
    public static void Saturate(float[] y, double drive)
    {
        if (drive < 0.01) return;
        float pk = DspUtil.Peak(y);
        if (pk < 1e-6f) return;
        double d = 1 + drive, norm = Math.Tanh(d);
        for (int i = 0; i < y.Length; i++) y[i] = (float)(Math.Tanh(y[i] / pk * d) / norm * pk);
    }

    /// <summary>Short key-up / key-down clicks at the start and end of the transmission.</summary>
    public static void Clicks(float[] y, int rate, float[] open)
    {
        if (y.Length < rate / 20) return;
        int first = Array.FindIndex(open, v => v > 0.5f), last = Array.FindLastIndex(open, v => v > 0.5f);
        if (first < 0) { first = 0; last = y.Length - 1; }
        float pk = Math.Max(0.05f, DspUtil.Peak(y));
        int c = rate / 250;
        int s0 = Math.Max(0, first - rate / 100), s1 = Math.Min(y.Length - c, last + rate / 50);
        for (int i = 0; i < c; i++)
        {
            float v = (float)(Math.Sin(i * 0.9) * (1 - i / (double)c) * 0.2 * pk);
            if (s0 + i < y.Length) y[s0 + i] += v;
            if (s1 + i >= 0 && s1 + i < y.Length) y[s1 + i] += v;
        }
    }
}

public class WalkieEffect : Effect
{
    public override string Type => "Walkie-talkie / tactical";
    public override string Description => "A second radio flavour: steep 'telephone' band (300-3400 Hz), digital codec grit (8 kHz, mu-law), a hard limiter that makes the voice push, and an optional short static burst after the line (the 'kssht' when the key is released). No constant background hiss.";
    public WalkieEffect()
    {
        Add("lo", "Low cut", 150, 900, 320, " Hz", 0);
        Add("hi", "High cut", 2000, 5000, 3300, " Hz", 0);
        Add("grit", "Codec grit", 0, 1, 0.45, "", 2);
        Add("push", "Push (limiter)", 0, 1, 0.6, "", 2);
        Add("tail", "Release static", 0, 1, 0.35, "", 2);
        Add("clean", "Gap cleanup", 0, 60, 45, " dB", 0);
        Add("mix", "Mix", 0, 1, 1, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        var y = (float[])x.Clone();
        var open = RadioUtil.VoiceGate(y, rate, 50);
        if (this["clean"] > 0.5) RadioUtil.ApplyGate(y, open, rate, this["clean"]);
        // steep 8th-order band
        for (int pass = 0; pass < 4; pass++)
        {
            new Biquad(Biquad.Kind.HighPass, rate, this["lo"], 0.707).Apply(y);
            new Biquad(Biquad.Kind.LowPass, rate, this["hi"], 0.707).Apply(y);
        }
        new Biquad(Biquad.Kind.Peak, rate, 1400, 1.4, 5).Apply(y);
        new Biquad(Biquad.Kind.Peak, rate, 2600, 2.0, 3).Apply(y);
        // codec: sample-and-hold to ~8 kHz + mu-law quantisation, blended by grit
        double grit = this["grit"];
        if (grit > 0.01)
        {
            float pk = Math.Max(1e-6f, DspUtil.Peak(y));
            int hold = Math.Max(1, (int)Math.Round(rate / 8000.0));
            double levels = 255 - grit * 200; // fewer steps = grittier
            const double mu = 255;
            float held = 0;
            for (int i = 0; i < y.Length; i++)
            {
                if (i % hold == 0)
                {
                    double v = y[i] / pk;
                    double c = Math.Sign(v) * Math.Log(1 + mu * Math.Abs(v)) / Math.Log(1 + mu);
                    c = Math.Round(c * levels / 2) / (levels / 2);
                    held = (float)(Math.Sign(c) * (Math.Pow(1 + mu, Math.Abs(c)) - 1) / mu * pk);
                }
                y[i] = (float)(y[i] * (1 - grit) + held * grit);
            }
            new Biquad(Biquad.Kind.LowPass, rate, Math.Min(this["hi"] * 1.1, 3900), 0.707).Apply(y);
        }
        // push: fast limiter + saturation
        double push = this["push"];
        if (push > 0.01)
        {
            float pk = Math.Max(1e-6f, DspUtil.Peak(y));
            double thr = pk * DspUtil.FromDb(-push * 14), env = 0;
            double att = Math.Exp(-1.0 / (rate * 0.0008)), rel = Math.Exp(-1.0 / (rate * 0.05));
            for (int i = 0; i < y.Length; i++)
            {
                double a = Math.Abs(y[i]);
                env = a > env ? att * env + (1 - att) * a : rel * env + (1 - rel) * a;
                if (env > thr) y[i] = (float)(y[i] * thr / env);
            }
            RadioUtil.Saturate(y, push * 4);
        }
        // squelch tail: short band-passed static burst after the voice ends
        double tail = this["tail"];
        if (tail > 0.01)
        {
            int last = Array.FindLastIndex(open, v => v > 0.5f);
            if (last < 0) last = y.Length - 1;
            int len = (int)(rate * (0.06 + 0.12 * tail));
            int start = Math.Min(y.Length, last + rate / 40);
            if (start + len > y.Length) y = WithTail(y, start + len - y.Length);
            var rnd = new Random(7);
            var bp = new Biquad(Biquad.Kind.BandPass, rate, 2500, 0.7);
            float pk = Math.Max(0.05f, DspUtil.Peak(y));
            for (int i = 0; i < len; i++)
            {
                double t = i / (double)len;
                double envT = Math.Min(1, t * 25) * Math.Pow(1 - t, 1.5);
                y[start + i] += (float)(bp.Process((float)(rnd.NextDouble() * 2 - 1)) * envT * 0.9 * pk * tail);
            }
        }
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
}

public class CompressorEffect : Effect
{
    public override string Type => "Compressor";
    public override string Description => "Evens out loud and quiet syllables so every line punches through the battle noise.";
    public CompressorEffect()
    {
        Add("thr", "Threshold", -50, 0, -18, " dB");
        Add("ratio", "Ratio", 1, 20, 4, ":1");
        Add("att", "Attack", 0.1, 100, 5, " ms");
        Add("rel", "Release", 10, 1000, 120, " ms", 0);
        Add("makeup", "Make-up gain", 0, 24, 6, " dB");
    }
    public override float[] Process(float[] x, int rate)
    {
        double thr = this["thr"], ratio = this["ratio"], knee = 6;
        double att = Math.Exp(-1.0 / (rate * this["att"] / 1000)), rel = Math.Exp(-1.0 / (rate * this["rel"] / 1000));
        double env = -120, makeup = DspUtil.FromDb(this["makeup"]);
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double lvl = DspUtil.ToDb(Math.Abs(x[i]));
            env = lvl > env ? att * env + (1 - att) * lvl : rel * env + (1 - rel) * lvl;
            double over = env - thr, gr;
            if (over <= -knee / 2) gr = 0;
            else if (over >= knee / 2) gr = over - over / ratio;
            else { double t = over + knee / 2; gr = (1 / ratio - 1) * t * t / (2 * knee) * -1; }
            y[i] = (float)(x[i] * DspUtil.FromDb(-gr) * makeup);
        }
        return y;
    }
}

public class GateEffect : Effect
{
    public override string Type => "Noise gate";
    public override string Description => "Silences the gaps between words. Use after noise reduction for a dead-quiet background.";
    public GateEffect()
    {
        Add("thr", "Threshold", -80, -10, -45, " dB");
        Add("range", "Reduction", 0, 80, 40, " dB");
        Add("hold", "Hold", 0, 300, 60, " ms", 0);
    }
    public override float[] Process(float[] x, int rate)
    {
        int win = Math.Max(1, rate / 200);
        var env = DspUtil.EnvelopeDb(x, win);
        int hold = (int)(this["hold"] / 5);
        var open = new bool[env.Length];
        int h = 0;
        for (int i = 0; i < env.Length; i++) { if (env[i] > this["thr"]) h = hold + 1; open[i] = h-- > 0; }
        // look-ahead of 2 windows
        { var src = (bool[])open.Clone(); for (int i = 2; i < env.Length; i++) if (src[i]) { open[i - 1] = true; open[i - 2] = true; } }
        double floor = DspUtil.FromDb(-this["range"]);
        var y = new float[x.Length];
        double g = floor, coef = Math.Exp(-1.0 / (rate * 0.004));
        for (int i = 0; i < x.Length; i++)
        {
            double target = open[Math.Min(open.Length - 1, i / win)] ? 1 : floor;
            g = coef * g + (1 - coef) * target;
            y[i] = (float)(x[i] * g);
        }
        return y;
    }
}

// ---------------------------------------------------------------- character

public class DistortionEffect : Effect
{
    public override string Type => "Distortion";
    public override string Description => "Soft-clipping overdrive. Adds grit for angry, damaged or mutant voices.";
    public DistortionEffect()
    {
        Add("drive", "Drive", 0, 40, 12, " dB");
        Add("tone", "Tone", 800, 12000, 4000, " Hz", 0);
        Add("mix", "Mix", 0, 1, 0.5, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        double g = DspUtil.FromDb(this["drive"]);
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++) y[i] = (float)Math.Tanh(x[i] * g);
        new Biquad(Biquad.Kind.LowPass, rate, this["tone"], 0.707).Apply(y);
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
}

public class BitCrusherEffect : Effect
{
    public override string Type => "Bit crusher";
    public override string Description => "Lo-fi digital damage: fewer bits and sample-and-hold. Broken cyborg / corrupted transmission.";
    public BitCrusherEffect()
    {
        Add("bits", "Bits", 2, 16, 8, "", 0);
        Add("down", "Downsample", 1, 24, 3, "x", 0);
        Add("mix", "Mix", 0, 1, 0.6, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        double levels = Math.Pow(2, this["bits"] - 1);
        int d = (int)this["down"];
        var y = new float[x.Length];
        float hold = 0;
        for (int i = 0; i < x.Length; i++)
        {
            if (i % d == 0) hold = (float)(Math.Round(x[i] * levels) / levels);
            y[i] = hold;
        }
        return MixDryWet(x, y, this["mix"]);
    }
}

public class RingModEffect : Effect
{
    public override string Type => "Ring modulator";
    public override string Description => "Multiplies the voice with a tone - metallic, inhuman, Dalek-like. Low settings give a growly flutter.";
    public RingModEffect() { Add("freq", "Frequency", 5, 2000, 60, " Hz", 0); Add("mix", "Mix", 0, 1, 0.5, "", 2); }
    public override float[] Process(float[] x, int rate)
    {
        var y = new float[x.Length];
        double w = 2 * Math.PI * this["freq"] / rate;
        for (int i = 0; i < x.Length; i++) y[i] = (float)(x[i] * Math.Sin(w * i));
        return MixDryWet(x, y, this["mix"]);
    }
}

public class ResonatorEffect : Effect
{
    public override string Type => "Metal resonator";
    public override string Description => "Comb-filter ring like talking inside a helmet, tank or cyborg chest.";
    public ResonatorEffect()
    {
        Add("freq", "Resonance", 80, 2000, 350, " Hz", 0);
        Add("fb", "Ring", 0, 0.95, 0.6, "", 2);
        Add("mix", "Mix", 0, 1, 0.5, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        int d = Math.Max(1, (int)(rate / this["freq"]));
        double fb = this["fb"];
        var y = WithTail(x, d * 20);
        var o = new float[y.Length];
        for (int i = 0; i < y.Length; i++) o[i] = (float)(y[i] + (i >= d ? o[i - d] * fb : 0));
        RobotEffect.MatchLevel(x, o);
        return MixDryWet(y, o, this["mix"]);
    }
}

// ---------------------------------------------------------------- modulation / space

public class ChorusEffect : Effect
{
    public override string Type => "Chorus";
    public override string Description => "Several slightly detuned copies: a hive mind, a squad speaking as one, or a shimmering alien.";
    public ChorusEffect()
    {
        Add("voices", "Voices", 1, 6, 3, "", 0);
        Add("depth", "Depth", 1, 30, 8, " ms");
        Add("rate", "Rate", 0.05, 5, 0.8, " Hz", 2);
        Add("mix", "Mix", 0, 1, 0.5, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        int v = (int)this["voices"];
        double depth = this["depth"] * rate / 1000, r = this["rate"];
        var y = new float[x.Length];
        for (int n = 0; n < v; n++)
        {
            double phase = n * 2 * Math.PI / v, rr = r * (1 + 0.13 * n);
            for (int i = 0; i < x.Length; i++)
            {
                double delay = depth * (0.6 + 0.4 * Math.Sin(2 * Math.PI * rr * i / rate + phase)) + 1;
                y[i] += (float)(Interp(x, i - delay) / v);
            }
        }
        return MixDryWet(x, y, this["mix"]);
    }
    internal static double Interp(float[] x, double pos)
    {
        if (pos < 0 || pos >= x.Length - 1) return 0;
        int i = (int)pos; double t = pos - i;
        return x[i] * (1 - t) + x[i + 1] * t;
    }
}

public class FlangerEffect : Effect
{
    public override string Type => "Flanger";
    public override string Description => "Sweeping jet-like comb. Mutated, phasing, otherworldly.";
    public FlangerEffect()
    {
        Add("depth", "Depth", 0.1, 10, 3, " ms");
        Add("rate", "Rate", 0.05, 5, 0.4, " Hz", 2);
        Add("fb", "Feedback", -0.95, 0.95, 0.6, "", 2);
        Add("mix", "Mix", 0, 1, 0.5, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        double depth = this["depth"] * rate / 1000, r = this["rate"], fb = this["fb"];
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double delay = 1 + depth * 0.5 * (1 + Math.Sin(2 * Math.PI * r * i / rate));
            double d = ChorusEffect.Interp(y, i - delay);
            y[i] = (float)(x[i] + fb * d);
        }
        RobotEffect.MatchLevel(x, y);
        return MixDryWet(x, y, this["mix"]);
    }
}

public class VibratoEffect : Effect
{
    public override string Type => "Vibrato / tremolo";
    public override string Description => "Wobbles pitch and/or volume: nervous, damaged, or electronic voices.";
    public VibratoEffect()
    {
        Add("rate", "Rate", 0.5, 20, 6, " Hz");
        Add("pitch", "Pitch wobble", 0, 100, 20, " cents", 0);
        Add("amp", "Volume wobble", 0, 1, 0, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        double r = this["rate"], cents = this["pitch"], amp = this["amp"];
        double maxDelay = (Math.Pow(2, cents / 1200) - 1) * rate / (2 * Math.PI * r) + 2;
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double lfo = Math.Sin(2 * Math.PI * r * i / rate);
            double v = cents > 0 ? ChorusEffect.Interp(x, i - maxDelay * (1 + lfo)) : x[i];
            y[i] = (float)(v * (1 - amp * 0.5 * (1 + lfo)));
        }
        return y;
    }
}

public class EchoEffect : Effect
{
    public override string Type => "Echo";
    public override string Description => "Repeating delay - a voice across a canyon, or a commander over a PA.";
    public EchoEffect()
    {
        Add("time", "Time", 20, 800, 180, " ms", 0);
        Add("fb", "Repeats", 0, 0.9, 0.35, "", 2);
        Add("mix", "Mix", 0, 1, 0.3, "", 2);
    }
    public override float[] Process(float[] x, int rate)
    {
        int d = (int)(this["time"] * rate / 1000);
        double fb = this["fb"];
        int repeats = fb < 0.01 ? 1 : (int)Math.Ceiling(Math.Log(0.001) / Math.Log(fb));
        var y = WithTail(x, d * Math.Min(repeats, 20));
        var w = new float[y.Length];
        for (int i = d; i < y.Length; i++) w[i] = (float)(y[i - d] + w[i - d] * fb);
        var o = new float[y.Length];
        for (int i = 0; i < y.Length; i++) o[i] = (float)(y[i] + w[i] * this["mix"]);
        return o;
    }
}

public class ReverbEffect : Effect
{
    public override string Type => "Reverb";
    public override string Description => "Room/hall ambience (Freeverb). Small amounts glue the voice; big for gods, AIs and ghosts.";
    public ReverbEffect()
    {
        Add("size", "Room size", 0, 1, 0.4, "", 2);
        Add("damp", "Damping", 0, 1, 0.5, "", 2);
        Add("pre", "Pre-delay", 0, 100, 10, " ms", 0);
        Add("mix", "Mix", 0, 1, 0.2, "", 2);
    }
    static readonly int[] Combs = { 1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617 };
    static readonly int[] Allpasses = { 556, 441, 341, 225 };
    public override float[] Process(float[] x, int rate)
    {
        double scale = rate / 44100.0, room = 0.7 + this["size"] * 0.28, damp = this["damp"] * 0.4;
        int pre = (int)(this["pre"] * rate / 1000);
        int tail = (int)(rate * (0.5 + this["size"] * 2.5));
        var input = WithTail(x, tail + pre);
        var wet = new float[input.Length];
        foreach (var len0 in Combs)
        {
            int len = Math.Max(1, (int)(len0 * scale));
            var buf = new float[len]; int p = 0; float store = 0;
            for (int i = 0; i < input.Length; i++)
            {
                float inp = i - pre >= 0 ? input[i - pre] * 0.015f : 0;
                float o = buf[p];
                store = (float)(o * (1 - damp) + store * damp);
                buf[p] = (float)(inp + store * room);
                p = (p + 1) % len;
                wet[i] += o;
            }
        }
        foreach (var len0 in Allpasses)
        {
            int len = Math.Max(1, (int)(len0 * scale));
            var buf = new float[len]; int p = 0;
            for (int i = 0; i < wet.Length; i++)
            {
                float b = buf[p];
                float o = -wet[i] + b;
                buf[p] = wet[i] + b * 0.5f;
                p = (p + 1) % len;
                wet[i] = o;
            }
        }
        double m = this["mix"];
        var outp = new float[input.Length];
        for (int i = 0; i < input.Length; i++) outp[i] = (float)(input[i] * (1 - m * 0.5) + wet[i] * m * 3);
        return outp;
    }
}

public class GainEffect : Effect
{
    public override string Type => "Volume";
    public override string Description => "Plain gain change.";
    public GainEffect() { Add("gain", "Gain", -24, 24, 0, " dB"); }
    public override float[] Process(float[] x, int rate)
    {
        var y = (float[])x.Clone();
        DspUtil.Gain(y, this["gain"]);
        return y;
    }
}

// ---------------------------------------------------------------- chain + presets

public class EffectChain
{
    public List<Effect> Effects { get; } = new();

    public static readonly Dictionary<string, Func<Effect>> Catalog = new()
    {
        ["AI voice (VCClient)"] = () => new AiVoiceEffect(),
        ["Pitch & Formant"] = () => new VoiceShiftEffect(),
        ["Speed (tempo)"] = () => new SpeedEffect(),
        ["Equalizer"] = () => new EqEffect(),
        ["Compressor"] = () => new CompressorEffect(),
        ["Noise gate"] = () => new GateEffect(),
        ["Denoiser"] = () => new DenoiseEffect(),
        ["Radio / comms"] = () => new RadioEffect(),
        ["Walkie-talkie / tactical"] = () => new WalkieEffect(),
        ["Robot"] = () => new RobotEffect(),
        ["Synth vocoder"] = () => new VocoderEffect(),
        ["Whisper"] = () => new WhisperEffect(),
        ["Harmonizer"] = () => new HarmonizerEffect(),
        ["Metal resonator"] = () => new ResonatorEffect(),
        ["Ring modulator"] = () => new RingModEffect(),
        ["Distortion"] = () => new DistortionEffect(),
        ["Bit crusher"] = () => new BitCrusherEffect(),
        ["Chorus"] = () => new ChorusEffect(),
        ["Flanger"] = () => new FlangerEffect(),
        ["Vibrato / tremolo"] = () => new VibratoEffect(),
        ["Echo"] = () => new EchoEffect(),
        ["Reverb"] = () => new ReverbEffect(),
        ["Volume"] = () => new GainEffect(),
        ["Similar to original"] = () => new MatchOriginalEffect(),
        ["Radio click"] = () => new RadioClickEffect(),
    };

    /// <summary>The game's original sound for the line being processed (used by 'Similar to original').</summary>
    public float[]? Reference { get; set; }
    public int ReferenceRate { get; set; }

    public float[] Process(float[] x, int rate, Action<string>? progress = null)
    {
        var y = x;
        foreach (var e in Effects)
        {
            if (!e.Enabled) continue;
            progress?.Invoke(e.Type);
            if (e is IReferenceUser m) { m.Reference = Reference; m.ReferenceRate = ReferenceRate; }
            y = e.Process(y, rate);
        }
        if (!ReferenceEquals(y, x)) y = TrimTail(y, rate, x.Length);
        else y = (float[])x.Clone();
        return y;
    }

    /// <summary>Cuts effect tails (reverb, echo) once they fall below -60 dB.</summary>
    static float[] TrimTail(float[] y, int rate, int minLength)
    {
        float thr = (float)DspUtil.FromDb(-60) * Math.Max(DspUtil.Peak(y), 1e-6f);
        int end = y.Length;
        while (end > minLength && Math.Abs(y[end - 1]) < thr) end--;
        if (end == y.Length) return y;
        var o = new float[end];
        Array.Copy(y, o, end);
        int fade = Math.Min(end - minLength, rate / 50);
        if (fade > 0) for (int i = 0; i < fade; i++) o[end - 1 - i] *= i / (float)fade;
        return o;
    }

    // ---- presets

    record P(string Type, params (string key, double val)[] Values);

    static readonly Dictionary<string, (string desc, P[] fx)> PresetDefs = new()
    {
        ["(none - raw voice)"] = ("No processing.", Array.Empty<P>()),
        ["Clean soldier"] = ("Polished natural voice: rumble cut, presence, compression.",
            new[] { new P("Equalizer", ("hp", 90), ("pres", 3), ("low", -1)), new P("Compressor", ("thr", -20), ("ratio", 3.5), ("makeup", 6)) }),
        ["Field radio (C&C infantry)"] = ("The classic filtered infantry acknowledgement.",
            new[] { new P("Equalizer", ("hp", 150), ("pres", 4)), new P("Compressor", ("thr", -22), ("ratio", 5), ("makeup", 8)),
                    new P("Radio / comms", ("lo", 320), ("hi", 3600), ("drive", 0.35), ("noise", 0), ("click", 1)) }),
        ["Tactical walkie-talkie"] = ("Tight digital squad radio with a short static burst when the key is released.",
            new[] { new P("Equalizer", ("hp", 150), ("pres", 3)), new P("Compressor", ("thr", -22), ("ratio", 4), ("makeup", 6)),
                    new P("Walkie-talkie / tactical", ("grit", 0.45), ("push", 0.6), ("tail", 0.35)) }),
        ["AI Voice (VCClient)"] = ("Only the AI voice: your words in a completely different voice (pick the voice on the right; VCClient must be running).",
            new[] { new P("AI voice (VCClient)") }),
        ["Like the original sound"] = ("Your clean voice, reshaped to match each line's original game sound (tone, band, compression, loudness).",
            new[] { new P("Equalizer", ("hp", 90)), new P("Similar to original") }),
        ["Cyborg"] = ("Deeper synthetic body, metal chest ring and digital edge.",
            new[] { new P("Pitch & Formant", ("pitch", -2), ("formant", -3)), new P("Metal resonator", ("freq", 380), ("fb", 0.55), ("mix", 0.4)),
                    new P("Ring modulator", ("freq", 45), ("mix", 0.18)), new P("Bit crusher", ("bits", 11), ("down", 1), ("mix", 0.35)),
                    new P("Compressor", ("thr", -20), ("ratio", 4), ("makeup", 6)), new P("Equalizer", ("hp", 120), ("pres", 4)) }),
        ["Cyborg commando"] = ("Huge, armoured and menacing.",
            new[] { new P("Pitch & Formant", ("pitch", -5), ("formant", -5)), new P("Harmonizer", ("octdown", 0.35), ("dry", 1)),
                    new P("Metal resonator", ("freq", 220), ("fb", 0.6), ("mix", 0.35)), new P("Distortion", ("drive", 10), ("mix", 0.25)),
                    new P("Compressor", ("thr", -22), ("ratio", 6), ("makeup", 8)), new P("Reverb", ("size", 0.3), ("mix", 0.12)) }),
        ["Mutant"] = ("Twisted, unstable, Tiberium-warped.",
            new[] { new P("Pitch & Formant", ("pitch", -3), ("formant", 2)), new P("Flanger", ("depth", 2.5), ("rate", 0.3), ("fb", 0.55), ("mix", 0.35)),
                    new P("Distortion", ("drive", 14), ("tone", 3500), ("mix", 0.35)), new P("Vibrato / tremolo", ("rate", 5), ("pitch", 25)),
                    new P("Compressor", ("thr", -20), ("ratio", 4), ("makeup", 6)) }),
        ["Robot / mech AI"] = ("Monotone machine voice.",
            new[] { new P("Robot", ("freq", 105), ("mix", 0.85)), new P("Ring modulator", ("freq", 30), ("mix", 0.15)),
                    new P("Equalizer", ("hp", 150), ("pres", 4)), new P("Compressor", ("thr", -18), ("ratio", 4), ("makeup", 6)) }),
        ["Synthetic AI"] = ("Vocoded computer voice with shimmer.",
            new[] { new P("Synth vocoder", ("freq", 140), ("bright", 0.5), ("mix", 0.6)), new P("Chorus", ("voices", 2), ("depth", 5), ("mix", 0.3)),
                    new P("Reverb", ("size", 0.35), ("mix", 0.15)), new P("Compressor", ("thr", -18), ("ratio", 3), ("makeup", 5)) }),
        ["Giant / heavy"] = ("Big, slow, deep.",
            new[] { new P("Pitch & Formant", ("pitch", -6), ("formant", -6)), new P("Compressor", ("thr", -22), ("ratio", 4), ("makeup", 7)),
                    new P("Reverb", ("size", 0.45), ("mix", 0.15)) }),
        ["Small / young"] = ("Lighter, smaller body.",
            new[] { new P("Pitch & Formant", ("pitch", 4), ("formant", 4)), new P("Equalizer", ("hp", 140), ("pres", 2)) }),
        ["Chipmunk"] = ("Silly high pitch.", new[] { new P("Pitch & Formant", ("pitch", 9), ("formant", 9)) }),
        ["Alien hive"] = ("Shimmering, multi-voiced, not of this world.",
            new[] { new P("Pitch & Formant", ("pitch", 3), ("formant", -2)), new P("Harmonizer", ("octdown", 0.2), ("fifth", 0.35), ("dry", 0.9)),
                    new P("Chorus", ("voices", 4), ("depth", 9), ("rate", 0.6), ("mix", 0.5)), new P("Flanger", ("depth", 1.5), ("rate", 0.2), ("fb", 0.4), ("mix", 0.25)),
                    new P("Reverb", ("size", 0.6), ("mix", 0.25)) }),
        ["Demonic"] = ("Very low, doubled and distorted.",
            new[] { new P("Pitch & Formant", ("pitch", -7), ("formant", -3)), new P("Harmonizer", ("octdown", 0.8), ("dry", 0.8)),
                    new P("Distortion", ("drive", 16), ("tone", 3000), ("mix", 0.4)), new P("Reverb", ("size", 0.55), ("mix", 0.2)) }),
        ["Ghost / stealth"] = ("Breathy whisper with a wide space.",
            new[] { new P("Whisper", ("mix", 0.65)), new P("Chorus", ("voices", 3), ("depth", 12), ("mix", 0.35)), new P("Reverb", ("size", 0.7), ("mix", 0.35)) }),
        ["Megaphone"] = ("Loud, narrow, overdriven PA.",
            new[] { new P("Radio / comms", ("lo", 550), ("hi", 3000), ("drive", 0.75), ("noise", 0), ("click", 0)), new P("Echo", ("time", 90), ("fb", 0.2), ("mix", 0.15)) }),
        ["Helmet comms"] = ("Inside a sealed helmet on a tight channel.",
            new[] { new P("Metal resonator", ("freq", 900), ("fb", 0.45), ("mix", 0.3)), new P("Radio / comms", ("lo", 250), ("hi", 4500), ("drive", 0.2), ("noise", 0)),
                    new P("Compressor", ("thr", -20), ("ratio", 4), ("makeup", 6)) }),
        ["Corrupted transmission"] = ("Broken, crunchy, distant signal.",
            new[] { new P("Bit crusher", ("bits", 6), ("down", 4), ("mix", 0.7)), new P("Radio / comms", ("lo", 400), ("hi", 3000), ("drive", 0.5), ("noise", 0.03)),
                    new P("Vibrato / tremolo", ("rate", 9), ("pitch", 0), ("amp", 0.3)) }),
        ["Commander (PA hall)"] = ("Authority voice echoing through a base.",
            new[] { new P("Pitch & Formant", ("pitch", -1), ("formant", -1)), new P("Compressor", ("thr", -20), ("ratio", 4), ("makeup", 6)),
                    new P("Echo", ("time", 140), ("fb", 0.3), ("mix", 0.2)), new P("Reverb", ("size", 0.6), ("mix", 0.2)) }),
    };

    public static IEnumerable<string> PresetNames => PresetDefs.Keys;
    public static string PresetDescription(string name) => PresetDefs.TryGetValue(name, out var d) ? d.desc : "";

    public static EffectChain FromPreset(string name)
    {
        var chain = new EffectChain();
        if (!PresetDefs.TryGetValue(name, out var def)) return chain;
        foreach (var p in def.fx)
        {
            var e = Catalog[p.Type]();
            foreach (var (k, v) in p.Values) e[k] = v;
            chain.Effects.Add(e);
        }
        return chain;
    }

    // ---- persistence

    class Dto
    {
        public string Type { get; set; } = ""; public bool Enabled { get; set; } public Dictionary<string, double> Values { get; set; } = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? Text { get; set; }
    }

    public string ToJson() => JsonSerializer.Serialize(Effects.Select(e => new Dto
    {
        Type = e.Type, Enabled = e.Enabled, Values = e.Params.ToDictionary(p => p.Key, p => p.Value),
        Text = e.Text.Count > 0 ? new Dictionary<string, string>(e.Text) : null
    }).ToList(), new JsonSerializerOptions { WriteIndented = true });

    public static EffectChain FromJson(string json)
    {
        var chain = new EffectChain();
        var list = JsonSerializer.Deserialize<List<Dto>>(json) ?? new();
        foreach (var d in list)
        {
            if (!Catalog.TryGetValue(d.Type, out var make)) continue;
            var e = make();
            e.Enabled = d.Enabled;
            foreach (var kv in d.Values) if (e.Params.Any(p => p.Key == kv.Key)) e[kv.Key] = kv.Value;
            if (d.Text != null) foreach (var kv in d.Text) e.Text[kv.Key] = kv.Value;
            chain.Effects.Add(e);
        }
        return chain;
    }
}
