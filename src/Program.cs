using TSVoiceForge.Audio;
using TSVoiceForge.Formats;
using TSVoiceForge.Game;

namespace TSVoiceForge;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest")
            return SelfTest(args.Skip(1).ToArray());

        if (args.Length > 1 && args[0] == "--featuretest")
        {   // never touch the user's real workspace or settings
            Environment.SetEnvironmentVariable("TSVF_WORKSPACE", Path.Combine(args[1], "workspace"));
            UI.AppSettings.ReadOnly = true;
            UI.MainForm.AutoConfirm = true;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        var form = new UI.MainForm();
        if (args.Length > 1 && args[0] == "--shot")
        {
            form.ShotDir = args[1];
            form.Shown += (s, e) => form.BeginInvoke(new Action(form.TakeShots));
        }
        if (args.Length > 1 && args[0] == "--featuretest")
        {
            form.ShotDir = args[1];
            form.Shown += (s, e) => form.BeginInvoke(new Action(form.FeatureTest));
        }
        Application.Run(form);
        return 0;
    }

    /// <summary>Command-line checks: --selftest &lt;gameDir&gt; &lt;outDir&gt; [sample.aud]</summary>
    static int SelfTest(string[] a)
    {
        var log = new List<string>();
        void L(string s) { log.Add(s); }
        string outDir = a.Length > 1 ? a[1] : Path.GetTempPath();
        Directory.CreateDirectory(outDir);
        try
        {
            // 1. AUD round trip with a synthetic tone sweep
            int rate = 22050;
            var tone = new float[rate];
            for (int i = 0; i < tone.Length; i++) tone[i] = (float)(0.6 * Math.Sin(2 * Math.PI * (200 + 800.0 * i / rate) * i / rate));
            var aud = AudFile.Encode(DspUtil.ToPcm16(tone), rate);
            var back = AudFile.Decode(aud, out int r2);
            double err = 0; for (int i = 0; i < tone.Length; i++) err += Math.Pow(tone[i] - back[i], 2);
            L($"AUD roundtrip: {aud.Length} bytes, rate {r2}, samples {back.Length}, SNR {10 * Math.Log10(tone.Sum(v => v * v) / Math.Max(err, 1e-12)):F1} dB");
            File.WriteAllBytes(Path.Combine(outDir, "selftest_tone.aud"), aud);

            if (a.Length > 2 && File.Exists(a[2]))
            {
                var d = File.ReadAllBytes(a[2]);
                var s = AudFile.Decode(d, out int rr);
                L($"Decoded {Path.GetFileName(a[2])}: {s.Length} samples @ {rr} Hz, peak {DspUtil.Peak(s):F3}");
                WavIO.Save(Path.Combine(outDir, Path.GetFileNameWithoutExtension(a[2]) + "_decoded.wav"), s, rr);
                var re = AudFile.Encode(DspUtil.ToPcm16(s), rr);
                L($"  re-encoded size {re.Length} vs original {d.Length}");

                var up = DspUtil.Resample(s, rr, 44100);
                var sh = VoiceShifter.Shift(up, 44100, -4, -3);
                L($"  shift: in {up.Length} out {sh.Length}, peak {DspUtil.Peak(sh):F3}");
                WavIO.Save(Path.Combine(outDir, "shift_test.wav"), sh, 44100);
                var nr = new NoiseReducer(); var den = nr.Process(up, 44100);
                L($"  denoise: out {den.Length}, peak {DspUtil.Peak(den):F3}");
                var (ts, te) = AutoTrim.Detect(up, 44100);
                L($"  autotrim: {ts}..{te} of {up.Length}");
                foreach (var p in EffectChain.PresetNames)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var y = EffectChain.FromPreset(p).Process(up, 44100);
                    bool bad = y.Any(v => float.IsNaN(v) || float.IsInfinity(v));
                    L($"  preset '{p}': {y.Length} samples, peak {DspUtil.Peak(y):F2}, {sw.ElapsedMilliseconds} ms{(bad ? "  ** NaN **" : "")}");
                    if (p.StartsWith("Cyborg") || p.StartsWith("Alien")) WavIO.Save(Path.Combine(outDir, "preset_" + p.Split(' ')[0] + ".wav"), y, 44100);
                }
                // radio noise: voice + mic noise at -50 dBFS with 0.5 s of noise-only padding
                {
                    var rnd = new Random(3);
                    int pad = 22050;
                    var noisy = new float[up.Length + 2 * pad];
                    for (int i = 0; i < noisy.Length; i++) noisy[i] = (float)((rnd.NextDouble() * 2 - 1) * 0.0055) + (i >= pad && i < pad + up.Length ? up[i - pad] * 0.5f : 0);
                    WavIO.Save(Path.Combine(outDir, "noisy_input.wav"), noisy, 44100);
                    foreach (var p in new[] { "Field radio (C&C infantry)", "Tactical walkie-talkie", "Helmet comms", "Megaphone" })
                    {
                        var y = EffectChain.FromPreset(p).Process(noisy, 44100);
                        double gap = DspUtil.ToDb(DspUtil.Rms(y, pad / 4, pad * 3 / 4)), voice = DspUtil.ToDb(DspUtil.Rms(y, pad, pad + up.Length));
                        double gapIn = DspUtil.ToDb(DspUtil.Rms(noisy, pad / 4, pad * 3 / 4)), voiceIn = DspUtil.ToDb(DspUtil.Rms(noisy, pad, pad + up.Length));
                        L($"  noise in gaps '{p}': voice-to-gap {voice - gap:F1} dB (input {voiceIn - gapIn:F1} dB)");
                        WavIO.Save(Path.Combine(outDir, "radio_" + p.Split(' ')[0] + ".wav"), y, 44100);
                    }
                    var nrT = new NoiseReducer { ReductionDb = 30, ThresholdDb = Enumerable.Repeat(-60 - NoiseReducer.DbfsOffset, NoiseReducer.Size / 2 + 1).ToArray() };
                    var dn = nrT.Process(noisy, 44100);
                    L($"  threshold denoiser (flat -60 dBFS): gap {DspUtil.ToDb(DspUtil.Rms(noisy, pad / 4, pad * 3 / 4)):F1} -> {DspUtil.ToDb(DspUtil.Rms(dn, pad / 4, pad * 3 / 4)):F1} dB");
                }
                // similar to original: a deliberately different take matched back to the original
                {
                    var take = VoiceShifter.Shift(up, 44100, 3, 2);
                    new Biquad(Biquad.Kind.HighShelf, 44100, 4000, 0.707, 10).Apply(take);
                    new Biquad(Biquad.Kind.LowShelf, 44100, 250, 0.707, -8).Apply(take);
                    take = VoiceShifter.Stretch(take, 44100, 1.3);
                    DspUtil.Gain(take, -14);
                    var origUp = up;
                    double Dist(float[] a1, float[] b1)
                    {
                        var (x1, _) = NoiseReducer.Spectrum(a1); var (y1, _) = NoiseReducer.Spectrum(b1);
                        int k0 = 200 * 2048 / 44100, k1 = 6000 * 2048 / 44100;
                        double ma = 0, mb = 0; for (int k = k0; k < k1; k++) { ma += x1[k]; mb += y1[k]; }
                        ma /= k1 - k0; mb /= k1 - k0;
                        double dd = 0; for (int k = k0; k < k1; k++) dd += Math.Abs((x1[k] - ma) - (y1[k] - mb));
                        return dd / (k1 - k0);
                    }
                    var chain = new EffectChain { Reference = s, ReferenceRate = rr };
                    var m = new MatchOriginalEffect(); m["pitch"] = 1;
                    chain.Effects.Add(m);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var matched = chain.Process(take, 44100);
                    L($"  similar-to-original: tone distance {Dist(take, origUp):F1} -> {Dist(matched, origUp):F1} dB, length {take.Length / 44100.0:F2}s -> {matched.Length / 44100.0:F2}s (orig {s.Length / (double)rr:F2}s), " +
                      $"rms {DspUtil.ToDb(DspUtil.Rms(take, 0, take.Length)):F1} -> {DspUtil.ToDb(DspUtil.Rms(matched, 0, matched.Length)):F1} (orig {DspUtil.ToDb(DspUtil.Rms(s, 0, s.Length)):F1}) dB, " +
                      $"pitch {Pitch.Median(take, 44100):F0} -> {Pitch.Median(matched, 44100):F0} Hz (orig {Pitch.Median(s, rr):F0}), {sw.ElapsedMilliseconds} ms");
                    WavIO.Save(Path.Combine(outDir, "match_take.wav"), take, 44100);
                    WavIO.Save(Path.Combine(outDir, "match_result.wav"), matched, 44100);
                }
                foreach (var (name, make) in EffectChain.Catalog)
                {
                    var y = make().Process(up, 44100);
                    if (y.Any(v => float.IsNaN(v) || float.IsInfinity(v)) || y.Length == 0) L($"  effect {name}: BAD OUTPUT");
                }
            }

            // 2. Game folder
            if (a.Length > 0 && Directory.Exists(a[0]))
            {
                var g = new GameMod();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                g.Load(a[0], s => L("  .. " + s));
                L($"Game: {g.KindLabel}, {g.Files.Mixes.Count} mixes, {g.Units.Count} units, {g.Units.Count(u => u.Cameo != null)} with cameo, {sw.ElapsedMilliseconds} ms");
                L($"  rules: {string.Join(", ", g.RulesFiles.Select(f => f.Name + (f.LoosePath != null ? " (loose)" : " (mix)")))}; sound ini: {g.SoundIni?.Name} {(g.SoundIni?.LoosePath ?? "(mix)")}");
                foreach (var w in g.Warnings.Take(10)) L("  warn: " + w);
                foreach (var u in g.Units.Where(u => u.Kind == UnitKind.Infantry).Take(6))
                {
                    var sel = g.ResolveVoice(u, "VoiceSelect");
                    L($"  {u.Id} '{u.Name}' cameo={u.CameoName}({(u.Cameo != null ? "ok" : "-")}) select=[{string.Join(",", sel)}]");
                    if (sel.Count > 0)
                    {
                        var o = g.LoadOriginal(sel[0], out int orr);
                        L($"     original {sel[0]}: {(o == null ? "NOT FOUND" : $"{o.Length} samples @ {orr}")}");
                        if (o != null) WavIO.Save(Path.Combine(outDir, sel[0] + ".wav"), o, orr);
                    }
                    u.Cameo?.Save(Path.Combine(outDir, u.Id + "_cameo.png"));
                }

                // 2b. similar-to-original on real voice lines
                foreach (var snd in new[] { "15-I000", "19-I000", "15-I048" })
                {
                    var o = g.LoadOriginal(snd, out int orr);
                    if (o == null) continue;
                    var up = DspUtil.Resample(o, orr, 44100);
                    var take = VoiceShifter.Shift(up, 44100, 3, 2);
                    new Biquad(Biquad.Kind.HighShelf, 44100, 4000, 0.707, 10).Apply(take);
                    take = VoiceShifter.Stretch(take, 44100, 1.3);
                    DspUtil.Gain(take, -14);
                    var chain = new EffectChain { Reference = o, ReferenceRate = orr };
                    var m = new MatchOriginalEffect(); m["pitch"] = 1; chain.Effects.Add(m);
                    var res = chain.Process(take, 44100);
                    string Act(float[] x) => $"{MatchOriginalEffect.VoiceLength(x, 44100):F2}s";
                    L($"  match {snd}: active {Act(up)} orig / {Act(take)} take -> {Act(res)}; pitch orig {Pitch.Median(up, 44100):F0} take {Pitch.Median(take, 44100):F0} -> {Pitch.Median(res, 44100):F0} Hz; " +
                      $"rms orig {DspUtil.ToDb(DspUtil.Rms(up, 0, up.Length)):F1} take {DspUtil.ToDb(DspUtil.Rms(take, 0, take.Length)):F1} -> {DspUtil.ToDb(DspUtil.Rms(res, 0, res.Length)):F1}");
                    WavIO.Save(Path.Combine(outDir, $"match_{snd}_take.wav"), take, 44100);
                    WavIO.Save(Path.Combine(outDir, $"match_{snd}_result.wav"), res, 44100);
                }

                // 2c. radio click styles (incl. copying the click out of the original)
                {
                    var o = g.LoadOriginal("15-I000", out int orr);
                    if (o != null)
                    {
                        var up = DspUtil.Resample(o, orr, 44100);
                        var (vs, ve) = RadioClickEffect.VoiceSpan(up, 44100);
                        L($"  click: 15-I000 voice span {vs / 44100.0:F3}..{ve / 44100.0:F3}s of {up.Length / 44100.0:F3}s");
                        for (int st = 0; st < RadioClickEffect.Styles.Length; st++)
                        {
                            var chain = new EffectChain { Reference = o, ReferenceRate = orr };
                            var c = new RadioClickEffect(); c["style"] = st; chain.Effects.Add(c);
                            var clean = up[vs..ve];
                            var y = chain.Process(clean, 44100);
                            bool bad = y.Any(v => float.IsNaN(v) || float.IsInfinity(v));
                            L($"  click style '{RadioClickEffect.Styles[st]}': {clean.Length / 44100.0:F3}s -> {y.Length / 44100.0:F3}s, peak {DspUtil.Peak(y):F2}{(bad ? " ** NaN **" : "")}");
                            WavIO.Save(Path.Combine(outDir, $"click_{st}.wav"), y, 44100);
                        }
                    }
                }

                // 3. MIX write test on a copy
                var ecache = Directory.GetFiles(a[0], "ecache*.mix", SearchOption.AllDirectories).FirstOrDefault();
                if (ecache != null)
                {
                    var copy = Path.Combine(outDir, "mixtest.mix");
                    File.Copy(ecache, copy, true);
                    var before = MixFile.Open(copy).Entries.Count;
                    MixFile.AddOrReplace(copy, new Dictionary<string, byte[]> { ["ZZTEST01.AUD"] = aud }, false);
                    var m = MixFile.Open(copy);
                    bool ok = m.TryGet("ZZTEST01.AUD", out var e) && m.Read(e).SequenceEqual(aud);
                    var orig = MixFile.Open(ecache);
                    int same = 0;
                    foreach (var oe in orig.Entries)
                    {
                        var ne = m.Entries.First(x => x.Id == oe.Id);
                        if (orig.Read(oe).SequenceEqual(m.Read(ne))) same++;
                    }
                    bool sorted = m.Entries.Select(x => (int)x.Id).SequenceEqual(m.Entries.Select(x => (int)x.Id).OrderBy(x => x));
                    L($"MIX write: {Path.GetFileName(ecache)} {before} -> {m.Entries.Count} entries, new file ok={ok}, unchanged {same}/{orig.Entries.Count}, sorted={sorted}, flags=0x{orig.Flags:X}");
                }
            }
        }
        catch (Exception ex) { L("ERROR: " + ex); }
        var text = string.Join(Environment.NewLine, log);
        File.WriteAllText(Path.Combine(outDir, "selftest.log"), text);
        Console.WriteLine(text);
        return 0;
    }
}
