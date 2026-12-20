using System.Numerics;

namespace TSVoiceForge.Audio;

/// <summary>
/// Spectral-gate noise reduction (the approach Audacity's Noise Reduction uses):
/// learn a per-frequency noise profile, then attenuate every time-frequency cell that does
/// not rise clearly above it, with smoothing over time and frequency so no "musical noise"
/// is left behind.
/// </summary>
public class NoiseReducer
{
    public double ReductionDb = 18;     // how much quieter noise gets
    public double SensitivityDb = 6;    // how far above the profile counts as voice
    public int FreqSmoothingBands = 3;  // neighbouring bins averaged into each gain
    public double AttackMs = 20;        // gate opens this long before a sound starts
    public double ReleaseMs = 100;      // and closes this slowly afterwards

    const int FftSize = 2048;
    const int Hop = 512;

    public double[]? Profile { get; private set; } // mean dB per bin
    public int ProfileRate { get; private set; }

    /// <summary>Optional hand-drawn threshold per bin (same units as Profile). Replaces Profile + Sensitivity when set.</summary>
    public double[]? ThresholdDb { get; set; }

    public const int Size = FftSize;
    /// <summary>Add to the internal bin dB to get dBFS (a full-scale sine peaks at 0).</summary>
    public static readonly double DbfsOffset = -20 * Math.Log10(FftSize / 4.0);

    public void SetProfile(double[] profile, int rate) { Profile = profile; ProfileRate = rate; }

    /// <summary>Average and loud-frame (95th percentile) spectrum of a clip, in internal dB per bin.</summary>
    public static (double[] avg, double[] loud) Spectrum(float[] x)
    {
        int bins = FftSize / 2 + 1;
        var frames = new List<double[]>();
        Stft.Process(x, FftSize, Hop, (f, spec) =>
        {
            var db = new double[bins];
            for (int k = 0; k < bins; k++) db[k] = 10 * Math.Log10(spec[k].Magnitude * spec[k].Magnitude + 1e-12);
            frames.Add(db);
        });
        var avg = new double[bins];
        var loud = new double[bins];
        if (frames.Count == 0) { Array.Fill(avg, -120); Array.Fill(loud, -120); return (avg, loud); }
        var col = new double[frames.Count];
        for (int k = 0; k < bins; k++)
        {
            double sum = 0;
            for (int f = 0; f < frames.Count; f++) { col[f] = frames[f][k]; sum += col[f]; }
            avg[k] = sum / frames.Count;
            Array.Sort(col);
            loud[k] = col[Math.Min(col.Length - 1, (int)(col.Length * 0.95))];
        }
        return (avg, loud);
    }

    public void LearnProfile(float[] noise, int rate)
    {
        int bins = FftSize / 2 + 1;
        var sum = new double[bins];
        int count = 0;
        Stft.Process(noise, FftSize, Hop, (f, spec) =>
        {
            for (int k = 0; k < bins; k++) sum[k] += 10 * Math.Log10(spec[k].Magnitude * spec[k].Magnitude + 1e-12);
            count++;
        });
        Profile = sum.Select(s => s / Math.Max(1, count)).ToArray();
        ProfileRate = rate;
    }

    /// <summary>Builds a profile from the quietest 15% of the clip (works for room tone before/after speech).</summary>
    public void LearnProfileAuto(float[] x, int rate)
    {
        int bins = FftSize / 2 + 1;
        var frames = new List<(double energy, double[] db)>();
        Stft.Process(x, FftSize, Hop, (f, spec) =>
        {
            var db = new double[bins];
            double e = 0;
            for (int k = 0; k < bins; k++)
            {
                double p = spec[k].Magnitude * spec[k].Magnitude;
                e += p;
                db[k] = 10 * Math.Log10(p + 1e-12);
            }
            if (e > 1e-10) frames.Add((e, db));
        });
        if (frames.Count == 0) { Profile = null; return; }
        var quiet = frames.OrderBy(f => f.energy).Take(Math.Max(3, frames.Count * 15 / 100)).ToList();
        var prof = new double[bins];
        foreach (var q in quiet) for (int k = 0; k < bins; k++) prof[k] += q.db[k];
        for (int k = 0; k < bins; k++) prof[k] /= quiet.Count;
        Profile = prof;
        ProfileRate = rate;
    }

    public float[] Process(float[] x, int rate)
    {
        if (Profile == null && ThresholdDb == null) LearnProfileAuto(x, rate);
        if (Profile == null && ThresholdDb == null) return (float[])x.Clone();
        var thrArr = ThresholdDb ?? Profile!.Select(v => v + SensitivityDb).ToArray();
        int bins = FftSize / 2 + 1;
        int frames = Stft.FrameCount(x.Length, FftSize, Hop);
        var gains = new float[frames][];
        double floorGain = Math.Pow(10, -ReductionDb / 20);

        // Pass 1: raw gate decisions.
        Stft.Process(x, FftSize, Hop, (f, spec) =>
        {
            var g = new float[bins];
            for (int k = 0; k < bins; k++)
            {
                double db = 10 * Math.Log10(spec[k].Magnitude * spec[k].Magnitude + 1e-12);
                g[k] = db > thrArr[Math.Min(k, thrArr.Length - 1)] ? 1f : (float)floorGain;
            }
            if (f < frames) gains[f] = g;
        });
        for (int f = 0; f < frames; f++) gains[f] ??= Enumerable.Repeat((float)floorGain, bins).ToArray();

        // Time smoothing: release forward, attack backward (in the log domain).
        double frameMs = 1000.0 * Hop / rate;
        double rel = Math.Exp(-frameMs / Math.Max(1, ReleaseMs));
        double att = Math.Exp(-frameMs / Math.Max(1, AttackMs));
        double floorDb = -ReductionDb;
        for (int k = 0; k < bins; k++)
        {
            double prev = floorDb;
            for (int f = 0; f < frames; f++)
            {
                double cur = 20 * Math.Log10(gains[f][k]);
                prev = cur >= prev ? cur : floorDb + (prev - floorDb) * rel;
                gains[f][k] = (float)prev;
            }
            prev = floorDb;
            for (int f = frames - 1; f >= 0; f--)
            {
                double cur = gains[f][k];
                prev = cur >= prev ? cur : floorDb + (prev - floorDb) * att;
                gains[f][k] = (float)prev;
            }
        }

        // Frequency smoothing.
        int band = Math.Max(0, FreqSmoothingBands);
        for (int f = 0; f < frames; f++)
        {
            var g = gains[f];
            var s = new float[bins];
            for (int k = 0; k < bins; k++)
            {
                double acc = 0; int n = 0;
                for (int j = Math.Max(0, k - band); j <= Math.Min(bins - 1, k + band); j++) { acc += g[j]; n++; }
                s[k] = (float)Math.Pow(10, acc / n / 20);
            }
            gains[f] = s;
        }

        // Pass 2: apply.
        return Stft.Process(x, FftSize, Hop, (f, spec) =>
        {
            if (f >= frames) return;
            var g = gains[f];
            for (int k = 0; k < bins; k++) spec[k] *= g[k];
        });
    }
}
