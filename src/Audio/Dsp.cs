using System.Numerics;

namespace TSVoiceForge.Audio;

/// <summary>RBJ biquad filter.</summary>
public class Biquad
{
    double b0, b1, b2, a1, a2, z1, z2;

    public enum Kind { LowPass, HighPass, BandPass, Peak, LowShelf, HighShelf, Notch }

    public Biquad(Kind kind, double rate, double freq, double q = 0.707, double gainDb = 0)
    {
        freq = Math.Clamp(freq, 10, rate * 0.49);
        double A = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * freq / rate, cs = Math.Cos(w), sn = Math.Sin(w);
        double alpha = sn / (2 * q);
        double a0;
        switch (kind)
        {
            case Kind.LowPass: b0 = (1 - cs) / 2; b1 = 1 - cs; b2 = (1 - cs) / 2; a0 = 1 + alpha; a1 = -2 * cs; a2 = 1 - alpha; break;
            case Kind.HighPass: b0 = (1 + cs) / 2; b1 = -(1 + cs); b2 = (1 + cs) / 2; a0 = 1 + alpha; a1 = -2 * cs; a2 = 1 - alpha; break;
            case Kind.BandPass: b0 = alpha; b1 = 0; b2 = -alpha; a0 = 1 + alpha; a1 = -2 * cs; a2 = 1 - alpha; break;
            case Kind.Notch: b0 = 1; b1 = -2 * cs; b2 = 1; a0 = 1 + alpha; a1 = -2 * cs; a2 = 1 - alpha; break;
            case Kind.Peak: b0 = 1 + alpha * A; b1 = -2 * cs; b2 = 1 - alpha * A; a0 = 1 + alpha / A; a1 = -2 * cs; a2 = 1 - alpha / A; break;
            case Kind.LowShelf:
                {
                    double sq = 2 * Math.Sqrt(A) * alpha;
                    b0 = A * ((A + 1) - (A - 1) * cs + sq); b1 = 2 * A * ((A - 1) - (A + 1) * cs); b2 = A * ((A + 1) - (A - 1) * cs - sq);
                    a0 = (A + 1) + (A - 1) * cs + sq; a1 = -2 * ((A - 1) + (A + 1) * cs); a2 = (A + 1) + (A - 1) * cs - sq; break;
                }
            default:
                {
                    double sq = 2 * Math.Sqrt(A) * alpha;
                    b0 = A * ((A + 1) + (A - 1) * cs + sq); b1 = -2 * A * ((A - 1) + (A + 1) * cs); b2 = A * ((A + 1) + (A - 1) * cs - sq);
                    a0 = (A + 1) - (A - 1) * cs + sq; a1 = 2 * ((A - 1) - (A + 1) * cs); a2 = (A + 1) - (A - 1) * cs - sq; break;
                }
        }
        b0 /= a0; b1 /= a0; b2 /= a0; a1 /= a0; a2 /= a0;
    }

    public float Process(float x)
    {
        double y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2;
        z2 = b2 * x - a2 * y;
        return (float)y;
    }

    public void Apply(float[] buf)
    {
        for (int i = 0; i < buf.Length; i++) buf[i] = Process(buf[i]);
    }
}

public static class Fft
{
    public static void Transform(Complex[] a, bool inverse)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                int half = len >> 1;
                for (int j = 0; j < half; j++)
                {
                    var u = a[i + j];
                    var v = a[i + j + half] * w;
                    a[i + j] = u + v;
                    a[i + j + half] = u - v;
                    w *= wl;
                }
            }
        }
        if (inverse) for (int i = 0; i < n; i++) a[i] /= n;
    }
}

/// <summary>Short-time Fourier transform with weighted overlap-add resynthesis.</summary>
public static class Stft
{
    /// <summary>
    /// Runs <paramref name="modify"/> on every frame spectrum (bins 0..N/2 are meaningful; the
    /// mirror half is rebuilt after the callback) and resynthesizes.
    /// </summary>
    public static float[] Process(float[] x, int fftSize, int hop, Action<int, Complex[]> modify)
    {
        var win = Hann(fftSize);
        int pad = fftSize;
        int frames = (x.Length + pad) / hop + 1;
        var y = new double[x.Length + 2 * pad + fftSize];
        var norm = new double[y.Length];
        var buf = new Complex[fftSize];
        for (int f = 0; f < frames; f++)
        {
            int start = f * hop - pad;
            for (int i = 0; i < fftSize; i++)
            {
                int k = start + i;
                buf[i] = new Complex(k >= 0 && k < x.Length ? x[k] * win[i] : 0, 0);
            }
            Fft.Transform(buf, false);
            modify(f, buf);
            for (int k = 1; k < fftSize / 2; k++) buf[fftSize - k] = Complex.Conjugate(buf[k]);
            buf[0] = new Complex(buf[0].Real, 0);
            buf[fftSize / 2] = new Complex(buf[fftSize / 2].Real, 0);
            Fft.Transform(buf, true);
            for (int i = 0; i < fftSize; i++)
            {
                int k = start + i + pad;
                if (k < 0 || k >= y.Length) continue;
                y[k] += buf[i].Real * win[i];
                norm[k] += win[i] * win[i];
            }
        }
        var outp = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double n = norm[i + pad];
            outp[i] = n > 1e-6 ? (float)(y[i + pad] / n) : 0f;
        }
        return outp;
    }

    public static double[] Hann(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        return w;
    }

    public static int FrameCount(int length, int fftSize, int hop) => (length + fftSize) / hop + 1;
}

public static class DspUtil
{
    /// <summary>Windowed-sinc resampler (Blackman-windowed, 32 taps per side).</summary>
    public static float[] Resample(float[] x, int fromRate, int toRate)
    {
        if (fromRate == toRate || x.Length == 0) return (float[])x.Clone();
        double ratio = (double)toRate / fromRate;
        int outLen = (int)Math.Round(x.Length * ratio);
        var y = new float[outLen];
        double cutoff = Math.Min(1.0, ratio) * 0.95;
        const int half = 32;
        double scale = Math.Max(1.0, 1.0 / ratio);
        int taps = (int)Math.Ceiling(half * scale);
        Parallel.For(0, outLen, i =>
        {
            double t = i / ratio;
            int c = (int)Math.Floor(t);
            double sum = 0, wsum = 0;
            for (int k = c - taps + 1; k <= c + taps; k++)
            {
                double d = (t - k) * cutoff;
                double sinc = Math.Abs(d) < 1e-9 ? 1.0 : Math.Sin(Math.PI * d) / (Math.PI * d);
                double wpos = (t - k) / (taps + 1);
                if (Math.Abs(wpos) >= 1) continue;
                double win = 0.42 + 0.5 * Math.Cos(Math.PI * wpos) + 0.08 * Math.Cos(2 * Math.PI * wpos);
                double w = sinc * win;
                wsum += w;
                if (k >= 0 && k < x.Length) sum += x[k] * w;
            }
            y[i] = (float)(wsum > 1e-9 ? sum / wsum : 0);
        });
        return y;
    }

    public static float Peak(float[] x, int from = 0, int to = -1)
    {
        if (to < 0) to = x.Length;
        float p = 0;
        for (int i = from; i < to; i++) p = Math.Max(p, Math.Abs(x[i]));
        return p;
    }

    public static double Rms(float[] x, int from, int to)
    {
        double s = 0; int n = 0;
        for (int i = Math.Max(0, from); i < Math.Min(x.Length, to); i++) { s += x[i] * x[i]; n++; }
        return n == 0 ? 0 : Math.Sqrt(s / n);
    }

    public static double ToDb(double v) => 20 * Math.Log10(Math.Max(v, 1e-9));
    public static double FromDb(double db) => Math.Pow(10, db / 20);

    public static void Normalize(float[] x, double targetDb = -1.0)
    {
        float p = Peak(x);
        if (p < 1e-6) return;
        float g = (float)(FromDb(targetDb) / p);
        for (int i = 0; i < x.Length; i++) x[i] *= g;
    }

    public static void Gain(float[] x, double db)
    {
        float g = (float)FromDb(db);
        for (int i = 0; i < x.Length; i++) x[i] *= g;
    }

    public static void Fade(float[] x, int fadeInSamples, int fadeOutSamples)
    {
        fadeInSamples = Math.Min(fadeInSamples, x.Length);
        fadeOutSamples = Math.Min(fadeOutSamples, x.Length);
        for (int i = 0; i < fadeInSamples; i++) x[i] *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / fadeInSamples));
        for (int i = 0; i < fadeOutSamples; i++) x[x.Length - 1 - i] *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * i / fadeOutSamples));
    }

    public static void RemoveDc(float[] x, int rate)
    {
        var hp = new Biquad(Biquad.Kind.HighPass, rate, 30, 0.707);
        hp.Apply(x);
    }

    /// <summary>Converts to 16-bit with TPDF dither.</summary>
    public static short[] ToPcm16(float[] x)
    {
        var rnd = new Random(1234);
        var s = new short[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double d = (rnd.NextDouble() - rnd.NextDouble()) / 32768.0;
            s[i] = (short)Math.Clamp(Math.Round((x[i] + d) * 32767), -32768, 32767);
        }
        return s;
    }

    /// <summary>RMS envelope in dB per window.</summary>
    public static double[] EnvelopeDb(float[] x, int window)
    {
        int n = Math.Max(1, (x.Length + window - 1) / window);
        var env = new double[n];
        for (int i = 0; i < n; i++) env[i] = ToDb(Rms(x, i * window, (i + 1) * window));
        return env;
    }
}

/// <summary>Silence detection and trimming.</summary>
public static class AutoTrim
{
    /// <summary>
    /// Finds the voiced region: frames that rise above max(noise floor + margin, peak - range).
    /// Short gaps inside speech are kept; pre/post roll keeps breaths and decays natural.
    /// </summary>
    public static (int start, int end) Detect(float[] x, int rate, double thresholdDb = -42, double preRollMs = 40, double postRollMs = 120)
    {
        if (x.Length == 0) return (0, 0);
        int win = Math.Max(1, rate / 100); // 10 ms
        var env = DspUtil.EnvelopeDb(x, win);
        var sorted = env.OrderBy(v => v).ToArray();
        double floor = sorted[(int)(sorted.Length * 0.1)];
        double peak = sorted[^1];
        double thr = Math.Max(floor + 10, Math.Max(thresholdDb, peak - 45));
        int first = Array.FindIndex(env, v => v > thr);
        int last = Array.FindLastIndex(env, v => v > thr);
        if (first < 0) return (0, x.Length);
        int s = Math.Max(0, first * win - (int)(preRollMs * rate / 1000));
        int e = Math.Min(x.Length, (last + 1) * win + (int)(postRollMs * rate / 1000));
        return (s, e);
    }
}
