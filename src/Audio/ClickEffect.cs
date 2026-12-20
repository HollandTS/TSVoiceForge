namespace TSVoiceForge.Audio;

/// <summary>Effects that need the game's original sound for the line (set per line by EffectChain).</summary>
public interface IReferenceUser
{
    float[]? Reference { get; set; }
    int ReferenceRate { get; set; }
}

/// <summary>
/// Radio key click before and/or after the line, like the press-to-talk clicks in the original
/// infantry voices. Several synthetic styles, or copy the click straight out of the original sound.
/// </summary>
public class RadioClickEffect : Effect, IReferenceUser
{
    public override string Type => "Radio click";
    public override string Description => "Adds a press-to-talk click before and/or after the line (the gentle 'tk' many original infantry voices have). Pick a style, or 'Copy from original' to reuse the click of the game's own sound for this line. Put it LAST in the chain so the click stays crisp.";
    public float[]? Reference { get; set; }
    public int ReferenceRate { get; set; }

    public static readonly string[] Styles = { "Soft tick", "Classic squelch", "Double click (press + release)", "Digital chirp", "Copy from original" };

    public RadioClickEffect()
    {
        var s = Add("start", "Click at start", 0, 1, 1, "", 0); s.Choices = new[] { "Off", "On" };
        var e = Add("end", "Click at end", 0, 1, 1, "", 0); e.Choices = new[] { "Off", "On" };
        var st = Add("style", "Style", 0, Styles.Length - 1, 0, "", 0); st.Choices = Styles;
        Add("level", "Loudness (vs voice)", -40, 0, -14, " dB", 0);
        Add("tone", "Tone (darker ↔ brighter)", 0.5, 2, 1, "x", 2);
        Add("len", "Click length", 0.5, 2.5, 1, "x", 2);
        Add("gap", "Gap to the voice", 0, 200, 35, " ms", 0);
    }

    public override float[] Process(float[] x, int rate)
    {
        bool doStart = this["start"] >= 0.5, doEnd = this["end"] >= 0.5;
        if ((!doStart && !doEnd) || x.Length < rate / 50) return (float[])x.Clone();
        int style = (int)Math.Round(this["style"]);
        float pk = Math.Max(0.05f, DspUtil.Peak(x));
        double level = DspUtil.FromDb(this["level"]);
        var (vs, ve) = VoiceSpan(x, rate);

        float[]? startClick = null, endClick = null;
        if (style == 4 && Reference != null)
        {
            var (cs, ce) = CopyFromOriginal(Reference, ReferenceRate, rate);
            float refPk = Math.Max(1e-4f, DspUtil.Peak(Reference));
            double g = pk / refPk * DspUtil.FromDb(this["level"] + 14);
            if (cs != null) { DspUtil.Gain(cs, DspUtil.ToDb(g)); startClick = cs; }
            if (ce != null) { DspUtil.Gain(ce, DspUtil.ToDb(g)); endClick = ce; }
        }
        int synthStyle = style == 4 ? 0 : style;
        if (doStart) startClick ??= Synth(synthStyle, rate, this["tone"], this["len"], false, pk * level);
        if (doEnd) endClick ??= Synth(synthStyle, rate, this["tone"], this["len"], true, pk * level);
        if (!doStart) startClick = null;
        if (!doEnd) endClick = null;

        int gap = (int)(this["gap"] / 1000 * rate);
        int pre = 0, post = 0;
        int startAt = 0, endAt = 0;
        if (startClick != null)
        {
            startAt = vs - gap - startClick.Length;
            if (startAt < 0) { pre = -startAt; startAt = 0; }
        }
        if (endClick != null)
        {
            endAt = ve + gap + pre;
            int need = endAt + endClick.Length - (x.Length + pre);
            if (need > 0) post = need;
        }
        var y = new float[x.Length + pre + post];
        Array.Copy(x, 0, y, pre, x.Length);
        if (startClick != null) for (int i = 0; i < startClick.Length && startAt + i < y.Length; i++) y[startAt + i] += startClick[i];
        if (endClick != null) for (int i = 0; i < endClick.Length && endAt + i < y.Length; i++) y[endAt + i] += endClick[i];
        return y;
    }

    /// <summary>Start/end of the sustained voice (ignores short transients such as an existing click).</summary>
    internal static (int s, int e) VoiceSpan(float[] x, int rate)
    {
        int win = Math.Max(1, rate / 100);
        var env = DspUtil.EnvelopeDb(x, win);
        if (env.Length == 0) return (0, x.Length);
        double thr = env.Max() - 25;
        const int sustain = 5; // 50 ms
        int a = -1, b = -1;
        for (int i = 0; i + sustain <= env.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < sustain; j++) if (env[i + j] <= thr) { ok = false; break; }
            if (ok) { a = i; break; }
        }
        for (int i = env.Length - 1; i - sustain + 1 >= 0; i--)
        {
            bool ok = true;
            for (int j = 0; j < sustain; j++) if (env[i - j] <= thr) { ok = false; break; }
            if (ok) { b = i; break; }
        }
        if (a < 0 || b < a) { a = Array.FindIndex(env, v => v > thr); b = Array.FindLastIndex(env, v => v > thr); }
        if (a < 0) return (0, x.Length);
        return (a * win, Math.Min(x.Length, (b + 1) * win));
    }

    /// <summary>The audio before the original's voice starts and after it ends - where its radio clicks live.</summary>
    static (float[]? start, float[]? end) CopyFromOriginal(float[] reference, int refRate, int rate)
    {
        var r = refRate == rate ? reference : DspUtil.Resample(reference, refRate, rate);
        var (vs, ve) = VoiceSpan(r, rate);
        float[]? Cut(int a, int b)
        {
            a = Math.Max(0, a); b = Math.Min(r.Length, b);
            if (b - a < rate / 400) return null;
            var seg = r[a..b];
            // keep only the part that is clearly above the noise (the click), trim silence around it
            var env = DspUtil.EnvelopeDb(seg, Math.Max(1, rate / 1000));
            double mx = env.Max(), floor = env.Min();
            if (mx - floor < 10) return null;            // no click there, just room noise
            if (DspUtil.Peak(seg) < DspUtil.Peak(r) * 0.04f) return null; // far too quiet to be a click
            double thr = floor + (mx - floor) * 0.35;
            int f = Array.FindIndex(env, v => v > thr), l = Array.FindLastIndex(env, v => v > thr);
            int w = Math.Max(1, rate / 1000);
            int s0 = Math.Max(0, f * w - rate / 500), s1 = Math.Min(seg.Length, (l + 1) * w + rate / 200);
            var c = seg[s0..s1];
            DspUtil.Fade(c, Math.Min(c.Length / 4, rate / 2000 + 1), Math.Min(c.Length / 3, rate / 400 + 1));
            return c;
        }
        return (Cut(vs - rate / 8, vs - rate / 200), Cut(ve + rate / 200, ve + rate / 6));
    }

    static float[] Synth(int style, int rate, double tone, double lenMul, bool isEnd, double amp)
    {
        var rnd = new Random(isEnd ? 5 : 3);
        float[] Tick(double freq, double ms, double a)
        {
            int n = Math.Max(8, (int)(rate * ms / 1000));
            var o = new float[n];
            var bp = new Biquad(Biquad.Kind.BandPass, rate, Math.Min(freq * 1.6, rate * 0.45), 1.2);
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)n;
                double env = Math.Exp(-t * 6) * Math.Min(1, i / (rate * 0.0003));
                double v = Math.Sin(2 * Math.PI * freq * i / rate) * 0.7 + bp.Process((float)(rnd.NextDouble() * 2 - 1)) * 0.9;
                o[i] = (float)(v * env * a);
            }
            return o;
        }
        float[] y;
        switch (style)
        {
            case 1: // classic squelch: short band-passed noise burst with a thump
                {
                    int n = (int)(rate * 0.028 * lenMul);
                    y = new float[n];
                    var bp = new Biquad(Biquad.Kind.BandPass, rate, Math.Min(2500 * tone, rate * 0.45), 0.8);
                    for (int i = 0; i < n; i++)
                    {
                        double t = i / (double)n;
                        double env = Math.Min(1, t * 30) * Math.Pow(1 - t, 2);
                        y[i] = (float)((bp.Process((float)(rnd.NextDouble() * 2 - 1)) * 1.6 + Math.Sin(2 * Math.PI * 140 * i / rate) * 0.3 * Math.Exp(-t * 8)) * env * amp);
                    }
                    break;
                }
            case 2: // press + release
                {
                    var a = Tick(1700 * tone, 7 * lenMul, amp);
                    var b = Tick(2100 * tone, 6 * lenMul, amp * 0.7);
                    int gap = (int)(rate * 0.04 * lenMul);
                    y = new float[gap + b.Length];
                    Array.Copy(a, y, Math.Min(a.Length, y.Length));
                    for (int i = 0; i < b.Length; i++) y[gap + i] += b[i];
                    break;
                }
            case 3: // digital chirp: short square-ish tone sweep (up at the start, down at the end)
                {
                    int n = (int)(rate * 0.045 * lenMul);
                    y = new float[n];
                    double f0 = (isEnd ? 2400 : 1300) * tone, f1 = (isEnd ? 1300 : 2400) * tone, ph = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double t = i / (double)n;
                        ph += 2 * Math.PI * (f0 + (f1 - f0) * t) / rate;
                        double sq = Math.Tanh(Math.Sin(ph) * 3);
                        double env = Math.Min(1, t * 40) * Math.Min(1, (1 - t) * 15);
                        y[i] = (float)(sq * env * amp * 0.6);
                    }
                    var lp = new Biquad(Biquad.Kind.LowPass, rate, Math.Min(5000 * tone, rate * 0.45));
                    lp.Apply(y);
                    break;
                }
            default: // soft tick
                y = Tick(1900 * tone, 9 * lenMul, amp);
                break;
        }
        return y;
    }
}
