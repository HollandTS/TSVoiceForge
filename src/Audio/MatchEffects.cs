namespace TSVoiceForge.Audio;

/// <summary>Spectral noise reduction as a chain effect (profile from the quietest parts of each line).</summary>
public class DenoiseEffect : Effect
{
    public override string Type => "Denoiser";
    public override string Description => "Spectral noise reduction on every line, using the quietest parts of each line as the noise sample. Put it FIRST in the chain (before compressor / radio, which would lift the noise). For hand-picked noise and a drawn threshold use 🧽 Denoiser... on the Edit & clean tab.";
    public DenoiseEffect()
    {
        Add("red", "Reduction", 3, 40, 18, " dB", 0);
        Add("sens", "Sensitivity", 0, 24, 6, " dB", 0);
    }
    public override float[] Process(float[] x, int rate)
    {
        var nr = new NoiseReducer { ReductionDb = this["red"], SensitivityDb = this["sens"] };
        nr.LearnProfileAuto(x, rate);
        return nr.Process(x, rate);
    }
}

/// <summary>
/// Makes the line resemble the game's original sound for the same slot: tone (long-term spectrum,
/// which also copies the original's radio band-limit), dynamics, loudness, length and pitch.
/// The reference is filled in per line by the chain (EffectChain.Reference).
/// </summary>
public class MatchOriginalEffect : Effect, IReferenceUser
{
    public override string Type => "Similar to original";
    public override string Description => "Mirrors the game's original sound for this line: copies its tone/EQ and band-limit, its compression, its loudness, and optionally its pitch and (approximately) its length. Put it LAST in the chain to match the final result. Lines without an original sound are left unchanged. Turn off 'Normalize every line' on the Save tab to keep the matched loudness.";
    public float[]? Reference { get; set; }
    public int ReferenceRate { get; set; }

    public MatchOriginalEffect()
    {
        Add("tone", "Tone / EQ match", 0, 1, 1, "", 2);
        Add("dyn", "Dynamics match", 0, 1, 0.8, "", 2);
        var l = Add("loud", "Loudness match", 0, 1, 1, "", 0); l.Choices = new[] { "Off", "On" };
        var n = Add("len", "Length match (time-stretch)", 0, 1, 0, "", 0); n.Choices = new[] { "Off", "On (approximate)" };
        var p = Add("pitch", "Pitch match", 0, 1, 0, "", 0); p.Choices = new[] { "Off", "On (sound like the original speaker's pitch)" };
        Add("maxboost", "Max EQ boost", 0, 24, 12, " dB", 0);
    }

    public override float[] Process(float[] x, int rate)
    {
        if (Reference == null || Reference.Length < 256 || x.Length < 256) return (float[])x.Clone();
        var r = ReferenceRate == rate ? Reference : DspUtil.Resample(Reference, ReferenceRate, rate);
        var y = (float[])x.Clone();

        if (this["pitch"] >= 0.5)
        {
            double fm = Pitch.Median(y, rate), fr = Pitch.Median(r, rate);
            if (fm > 0 && fr > 0)
            {
                double st = Math.Clamp(12 * Math.Log2(fr / fm), -12, 12);
                if (Math.Abs(st) > 0.3)
                {
                    int len = y.Length;
                    y = VoiceShifter.Shift(y, rate, st, 0);
                    if (y.Length > len) Array.Resize(ref y, len);
                }
            }
        }

        if (this["len"] >= 0.5) y = MatchLength(y, r, rate);

        double tone = this["tone"];
        if (tone > 0.01) y = MatchTone(y, r, tone, this["maxboost"]);

        double dyn = this["dyn"];
        if (dyn > 0.01) y = MatchDynamics(y, r, rate, dyn);

        if (this["loud"] >= 0.5)
        {
            double a = ActiveRms(r, rate), b = ActiveRms(y, rate);
            if (b > 1e-7 && a > 1e-7) DspUtil.Gain(y, DspUtil.ToDb(a / b));
        }
        Limit(y, rate, 0.97f);
        return y;
    }

    /// <summary>Time-stretches the line so its spoken length matches the original (measured in the 200-2000 Hz voice band, so EQ and pitch differences do not fool it).</summary>
    static float[] MatchLength(float[] y, float[] r, int rate)
    {
        double lr = VoiceLength(r, rate), lm = VoiceLength(y, rate);
        if (lr < 0.05 || lm < 0.05) return y;
        double f = Math.Clamp(lr / lm, 0.75, 1.33);
        return Math.Abs(f - 1) < 0.04 ? y : VoiceShifter.Stretch(y, rate, f);
    }

    internal static double VoiceLength(float[] x, int rate)
    {
        var b = (float[])x.Clone();
        for (int i = 0; i < 2; i++) { new Biquad(Biquad.Kind.HighPass, rate, 200).Apply(b); new Biquad(Biquad.Kind.LowPass, rate, 2000).Apply(b); }
        var (s0, e0) = EnergySpan(b);
        return (e0 - s0) / (double)rate;
    }

    /// <summary>Span holding the middle 94% of the energy: a length measure that compression and tails barely move.</summary>
    internal static (int s, int e) EnergySpan(float[] x)
    {
        double total = 0;
        foreach (var v in x) total += v * v;
        if (total <= 0) return (0, x.Length);
        double acc = 0; int a = 0, b = x.Length;
        bool gotA = false;
        for (int i = 0; i < x.Length; i++)
        {
            acc += x[i] * x[i];
            if (!gotA && acc >= total * 0.03) { a = i; gotA = true; }
            if (acc >= total * 0.97) { b = i + 1; break; }
        }
        return (a, Math.Max(a + 1, b));
    }

    /// <summary>First..last 10 ms frame within 25 dB of the loudest one (robust to tails and noise).</summary>
    internal static (int s, int e) ActiveSpan(float[] x, int rate)
    {
        int win = Math.Max(1, rate / 100);
        var env = DspUtil.EnvelopeDb(x, win);
        if (env.Length == 0) return (0, 0);
        double thr = env.Max() - 25;
        int a = Array.FindIndex(env, v => v > thr), b = Array.FindLastIndex(env, v => v > thr);
        if (a < 0) return (0, x.Length);
        return (a * win, Math.Min(x.Length, (b + 1) * win));
    }

    /// <summary>Peak limiter with 1.5 ms look-ahead: keeps the loudness instead of turning the whole line down.</summary>
    internal static void Limit(float[] y, int rate, float ceiling)
    {
        if (DspUtil.Peak(y) <= ceiling) return;
        int la = Math.Max(1, rate * 15 / 10000);
        var need = new float[y.Length];
        for (int i = 0; i < y.Length; i++) { float a = Math.Abs(y[i]); need[i] = a > ceiling ? ceiling / a : 1f; }
        // spread each gain reduction over the look-ahead window (running minimum)
        var gmin = new float[y.Length];
        var dq = new LinkedList<int>();
        for (int i = 0; i < y.Length + la; i++)
        {
            if (i < y.Length) { while (dq.Count > 0 && need[dq.Last!.Value] >= need[i]) dq.RemoveLast(); dq.AddLast(i); }
            int o = i - la;
            if (o < 0) continue;
            while (dq.Count > 0 && dq.First!.Value < o - la) dq.RemoveFirst();
            gmin[o] = dq.Count > 0 ? need[dq.First!.Value] : 1f;
        }
        double g = 1, rel = Math.Exp(-1.0 / (rate * 0.06));
        for (int i = 0; i < y.Length; i++)
        {
            g = gmin[i] < g ? gmin[i] : rel * g + (1 - rel) * gmin[i];
            y[i] = (float)Math.Clamp(y[i] * g, -ceiling, ceiling);
        }
    }

    const int N = 2048, Hop = 512;

    /// <summary>Long-term spectrum of the louder frames (speech), dB per bin, smoothed over ~1/6 octave.</summary>
    static double[] Ltas(float[] x)
    {
        int bins = N / 2 + 1;
        var frames = new List<(double e, double[] p)>();
        Stft.Process(x, N, Hop, (f, spec) =>
        {
            var p = new double[bins]; double e = 0;
            for (int k = 0; k < bins; k++) { p[k] = spec[k].Real * spec[k].Real + spec[k].Imaginary * spec[k].Imaginary; e += p[k]; }
            if (e > 1e-12) frames.Add((e, p));
        });
        var sum = new double[bins];
        if (frames.Count == 0) { Array.Fill(sum, -120); return sum; }
        double maxE = frames.Max(f => f.e);
        var use = frames.Where(f => f.e > maxE * 0.003).ToList(); // within 25 dB of the loudest frame
        foreach (var f in use) for (int k = 0; k < bins; k++) sum[k] += f.p[k];
        var db = sum.Select(v => 10 * Math.Log10(v / use.Count + 1e-14)).ToArray();
        var sm = new double[bins];
        double w = Math.Pow(2, 1 / 12.0);
        for (int k = 0; k < bins; k++)
        {
            int a = Math.Max(1, (int)Math.Floor(k / w)), b = Math.Min(bins - 1, (int)Math.Ceiling(k * w));
            if (k == 0) { sm[0] = db[0]; continue; }
            double acc = 0; for (int j = a; j <= b; j++) acc += db[j];
            sm[k] = acc / (b - a + 1);
        }
        return sm;
    }

    /// <summary>EQ curve = original's long-term spectrum minus ours (level-neutral), applied by STFT.</summary>
    internal static float[] MatchTone(float[] y, float[] r, double strength, double maxBoost)
    {
        int bins = N / 2 + 1;
        var lm = Ltas(y); var lr = Ltas(r);
        var diff = new double[bins];
        double maxM = lm.Max(), maxR = lr.Max();
        for (int k = 0; k < bins; k++)
        {
            double d = lr[k] - lm[k];
            // Never boost bins where our recording is basically empty (that would only lift noise)
            if (lm[k] < maxM - 55) d = Math.Min(d, 0);
            // Where the original has nothing (band-limited radio / low sample rate) cut hard
            if (lr[k] < maxR - 60) d = Math.Min(d, -40);
            diff[k] = d;
        }
        // level-neutral: remove the average over the speech band (weighted by our energy)
        double acc = 0, wsum = 0;
        for (int k = 1; k < bins; k++)
        {
            double wgt = Math.Pow(10, (lm[k] - maxM) / 10);
            acc += diff[k] * wgt; wsum += wgt;
        }
        double mean = wsum > 0 ? acc / wsum : 0;
        var gain = new double[bins];
        for (int k = 0; k < bins; k++) gain[k] = Math.Pow(10, Math.Clamp((diff[k] - mean) * strength, -45, maxBoost) / 20);
        return Stft.Process(y, N, Hop, (f, spec) => { for (int k = 0; k < bins; k++) spec[k] *= gain[k]; });
    }

    static double ActiveRms(float[] x, int rate)
    {
        int win = Math.Max(1, rate / 100);
        var env = DspUtil.EnvelopeDb(x, win);
        if (env.Length == 0) return 0;
        double max = env.Max();
        double acc = 0; int n = 0;
        for (int i = 0; i < env.Length; i++)
            if (env[i] > max - 30) { double v = DspUtil.FromDb(env[i]); acc += v * v; n++; }
        return n > 0 ? Math.Sqrt(acc / n) : 0;
    }

    static double Crest(float[] x, int rate) => DspUtil.ToDb(DspUtil.Peak(x)) - DspUtil.ToDb(ActiveRms(x, rate));

    internal static float[] MatchDynamics(float[] y, float[] r, int rate, double strength)
    {
        double target = Crest(r, rate), cur = Crest(y, rate);
        if (cur <= target + 0.5) return y;
        double thr = DspUtil.ToDb(ActiveRms(y, rate)) - 2;
        double best = 1, bestErr = cur - target;
        foreach (var ratio in new[] { 1.5, 2, 3, 4, 6, 8, 12, 20 })
        {
            var c = Compress(y, rate, thr, ratio);
            double err = Math.Abs(Crest(c, rate) - target);
            if (err < bestErr) { bestErr = err; best = ratio; }
        }
        double use = 1 + (best - 1) * strength;
        return use > 1.05 ? Compress(y, rate, thr, use) : y;
    }

    static float[] Compress(float[] x, int rate, double thr, double ratio)
    {
        var c = new CompressorEffect();
        c["thr"] = Math.Clamp(thr, -50, 0); c["ratio"] = ratio; c["att"] = 3; c["rel"] = 80; c["makeup"] = 0;
        return c.Process(x, rate);
    }
}

/// <summary>Simple autocorrelation pitch estimate.</summary>
public static class Pitch
{
    /// <summary>Median fundamental frequency of the voiced frames, or 0 if none.</summary>
    public static double Median(float[] x, int rate)
    {
        if (rate > 12000) { x = DspUtil.Resample(x, rate, 11025); rate = 11025; }
        int frame = rate * 40 / 1000, hop = rate / 100;
        int minLag = rate / 400, maxLag = rate / 60;
        if (x.Length < frame + maxLag) return 0;
        double maxRms = 0;
        for (int s = 0; s + frame < x.Length; s += hop) maxRms = Math.Max(maxRms, DspUtil.Rms(x, s, s + frame));
        var f0 = new List<double>();
        var ac = new double[maxLag + 1];
        for (int s = 0; s + frame + maxLag < x.Length; s += hop)
        {
            if (DspUtil.Rms(x, s, s + frame) < maxRms * 0.15) continue;
            double e0 = 0;
            for (int i = 0; i < frame; i++) e0 += x[s + i] * x[s + i];
            double bestV = 0;
            for (int lag = minLag; lag <= maxLag; lag++)
            {
                double acc = 0, el = 0;
                for (int i = 0; i < frame; i++) { acc += x[s + i] * x[s + i + lag]; el += x[s + i + lag] * x[s + i + lag]; }
                ac[lag] = acc / Math.Sqrt(e0 * el + 1e-12);
                bestV = Math.Max(bestV, ac[lag]);
            }
            if (bestV < 0.6) continue;
            // first local peak close to the best one (avoids octave errors)
            for (int lag = minLag + 1; lag < maxLag; lag++)
                if (ac[lag] >= bestV * 0.9 && ac[lag] >= ac[lag - 1] && ac[lag] >= ac[lag + 1]) { f0.Add(rate / (double)lag); break; }
        }
        if (f0.Count < 3) return 0;
        f0.Sort();
        return f0[f0.Count / 2];
    }
}
