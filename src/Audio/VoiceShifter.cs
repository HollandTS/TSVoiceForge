using System.Numerics;
using NWaves.Operations;
using NWaves.Operations.Tsm;
using NWaves.Signals;

namespace TSVoiceForge.Audio;

/// <summary>
/// Independent pitch and formant shifting that keeps the clip's length.
/// Pitch: time-stretch (WSOLA or phase-locked vocoder, from NWaves) then resample.
/// Formants: a cepstral spectral-envelope pass moves the vocal-tract resonances on their
/// own, so a voice can go deeper without sounding slowed down, or bigger/smaller
/// (giant, child, cyborg, mutant) at the same pitch.
/// </summary>
public static class VoiceShifter
{
    public static float[] Shift(float[] x, int rate, double pitchSemitones, double formantSemitones, bool phaseVocoder = false)
    {
        if (x.Length < 2048) x = x.Concat(new float[2048 - x.Length]).ToArray();
        double p = Math.Pow(2, pitchSemitones / 12.0);
        double f = Math.Pow(2, formantSemitones / 12.0);
        float[] y = x;

        if (Math.Abs(pitchSemitones) > 0.01)
        {
            var sig = new DiscreteSignal(rate, x, true);
            var algo = phaseVocoder ? TsmAlgorithm.PhaseVocoderPhaseLocking : TsmAlgorithm.Wsola;
            DiscreteSignal stretched = phaseVocoder
                ? Operation.TimeStretch(sig, p, 2048, 256, algo)
                : Operation.TimeStretch(sig, p, algo);
            // Resample back to the original length: pitch moves by p, and formants with it.
            var s = stretched.Samples;
            int targetRate = (int)Math.Round(rate / (s.Length / (double)x.Length));
            y = DspUtil.Resample(s, rate, Math.Max(1000, targetRate));
            Array.Resize(ref y, x.Length);
        }

        // Where should formants end up relative to the original? (pitch shifting moved them by p)
        double envelopeRatio = f;           // target envelope = original envelope scaled by f
        bool needEnvelope = Math.Abs(pitchSemitones) > 0.01 || Math.Abs(formantSemitones) > 0.01;
        if (!needEnvelope) return (float[])y.Clone();
        return EnvelopeTransfer(x, y, rate, envelopeRatio);
    }

    /// <summary>Gives <paramref name="y"/> the spectral envelope of <paramref name="x"/>, warped by ratio.</summary>
    static float[] EnvelopeTransfer(float[] x, float[] y, int rate, double ratio)
    {
        const int N = 2048, hop = 256;
        int bins = N / 2 + 1;
        int lifter = Math.Max(8, rate / 700);
        var envX = new List<double[]>();
        Stft.Process(x, N, hop, (fi, spec) => envX.Add(Envelope(spec, N, lifter)));

        return Stft.Process(y, N, hop, (fi, spec) =>
        {
            if (fi >= envX.Count) return;
            var ex = envX[fi];
            var ey = Envelope(spec, N, lifter);
            for (int k = 0; k < bins; k++)
            {
                double src = k / ratio;
                double target;
                if (src >= bins - 1) target = ex[bins - 1] * 0.1;
                else
                {
                    int i0 = (int)src; double t = src - i0;
                    target = ex[i0] * (1 - t) + ex[i0 + 1] * t;
                }
                double g = Math.Clamp(target / Math.Max(ey[k], 1e-9), 0.02, 30);
                spec[k] *= g;
            }
        });
    }

    /// <summary>Spectral envelope by cepstral smoothing (linear magnitude per bin).</summary>
    static double[] Envelope(Complex[] spec, int n, int lifter)
    {
        var c = new Complex[n];
        for (int k = 0; k <= n / 2; k++)
        {
            double lm = Math.Log(spec[k].Magnitude + 1e-9);
            c[k] = new Complex(lm, 0);
            if (k > 0 && k < n / 2) c[n - k] = c[k];
        }
        Fft.Transform(c, true);
        for (int q = lifter; q <= n - lifter; q++) c[q] = Complex.Zero;
        Fft.Transform(c, false);
        var env = new double[n / 2 + 1];
        for (int k = 0; k <= n / 2; k++) env[k] = Math.Exp(c[k].Real);
        return env;
    }

    /// <summary>Plain time stretch without pitch change (speed up / slow down delivery).</summary>
    public static float[] Stretch(float[] x, int rate, double factor)
    {
        if (Math.Abs(factor - 1) < 0.005) return (float[])x.Clone();
        var sig = new DiscreteSignal(rate, x, true);
        return Operation.TimeStretch(sig, factor, TsmAlgorithm.Wsola).Samples;
    }
}
