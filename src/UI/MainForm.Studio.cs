using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Recording, playback, editing, noise reduction and the live FX preview.</summary>
public partial class MainForm
{
    float[] _clip = Array.Empty<float>();
    int _clipRate = 44100;
    bool _dirty;
    /// <summary>Everything undo/redo restores: audio, flags, the unit's effect chain and the line volume.</summary>
    record UndoState(float[] Clip, int Rate, int In, int Out, string Chain, double Volume, string Label);
    readonly List<UndoState> _undo = new(), _redo = new();
    string _chainSnapshot = "[]";
    string _lastPushKey = "";
    DateTime _lastPushTime;
    readonly Recorder _rec = new();
    readonly Player _player = new();
    NoiseReducer _noise = new();

    float[]? _processed;
    int _previewVersion, _previewDoneVersion = -1;
    DateTime? _previewDue;
    bool _previewRunning;

    DateTime? _countdownEnd, _advanceAt;
    DateTime _recStart, _lastVoice;
    bool _heardVoice, _wasPlaying;
    int _tick;
    double _maxTake = 10;

    // ------------------------------------------------------------ slot selection

    void SelectSlot(VoiceSlot s, bool force = false)
    {
        if (!force && s == _slot) return;
        StopAll();
        SaveCurrentClip();
        _slot = s;
        _undo.Clear(); _redo.Clear();
        var path = _ws!.TakePath(_unit!.Id, s.Name);
        if (File.Exists(path))
        {
            try { _clip = WavIO.Load(path, out _clipRate); }
            catch (Exception ex) { _clip = Array.Empty<float>(); Log("Could not read take: " + ex.Message); }
        }
        else _clip = Array.Empty<float>();
        _dirty = false;
        _processed = null;
        wave.SetData(_clip, _clipRate);
        wave.SetGhost(null);
        _lastPushKey = "";
        UpdateVolumeUi();
        UpdateRefMark();
        var cat = _game!.Categories.FirstOrDefault(c => c.Key.Equals(s.Category, StringComparison.OrdinalIgnoreCase));
        lblSlot.Text = $"🎙 {s.Name}";
        var example = ScriptText(s);
        lblHint.Text = cat == null ? s.Category : $"{cat.Label}: {cat.When.ToLowerInvariant()}" + (example.Length > 0 ? $"  —  e.g. “{example}”" : "")
                       + (s.ReplacesName != null && s.ReplacesName != s.Name ? $"   (replaces {s.ReplacesName})" : "");
        FillTakes();
        SchedulePreview();
    }

    void ClearClip()
    {
        _clip = Array.Empty<float>();
        _processed = null;
        wave.SetData(_clip, _clipRate);
        wave.SetGhost(null);
        lblSlot.Text = ""; lblHint.Text = "";
    }

    void SaveCurrentClip()
    {
        if (!_dirty || _slot == null || _unit == null || _ws == null) return;
        var path = _ws.TakePath(_unit.Id, _slot.Name);
        try
        {
            if (_clip.Length == 0) { if (File.Exists(path)) File.Delete(path); }
            else WavIO.Save(path, _clip, _clipRate);
            _dirty = false;
            RefreshSlotRow(_slot);
        }
        catch (Exception ex) { Log("Could not save take: " + ex.Message); }
    }

    UndoState Capture(string label, string? chain = null, double? volume = null) =>
        new(_clip, _clipRate, wave.InPoint, wave.OutPoint, chain ?? _chain.ToJson(), volume ?? _slot?.VolumeDb ?? 0, label);

    /// <summary>Remember the current state before a change. Repeated changes with the same key within a second (slider drags) become one step.</summary>
    void PushUndo(string label, string? coalesceKey = null, string? chain = null, double? volume = null)
    {
        if (coalesceKey != null && coalesceKey == _lastPushKey && (DateTime.Now - _lastPushTime).TotalMilliseconds < 1000 && _undo.Count > 0)
        { _lastPushTime = DateTime.Now; return; }
        _lastPushKey = coalesceKey ?? ""; _lastPushTime = DateTime.Now;
        _undo.Add(Capture(label, chain, volume));
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
    }

    void SetClip(float[] data, int rate, string what, bool keepView = true)
    {
        PushUndo(what);
        if (_slot?.AiVoice != null && (what == "record" || what == "Use original sound")) ForgetAi(_slot);
        _clip = data; _clipRate = rate;
        _dirty = true;
        wave.SetData(_clip, rate, keepView && wave.Data.Length > 0);
        SaveCurrentClip();
        SchedulePreview();
        _advanceAt = what == "record" ? _advanceAt : null;
        lblStatus.Text = what == "record" ? lblStatus.Text : $"{what}  ·  {_clip.Length / (double)rate:0.00}s";
    }

    void Undo()
    {
        if (_undo.Count == 0) { lblStatus.Text = "Nothing to undo."; return; }
        var st = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(Capture(st.Label));
        Restore(st);
        _lastPushKey = "";
        lblStatus.Text = $"Undo: {st.Label}   ({_undo.Count} more)";
    }

    void Redo()
    {
        if (_redo.Count == 0) { lblStatus.Text = "Nothing to redo."; return; }
        var st = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(Capture(st.Label));
        Restore(st);
        _lastPushKey = "";
        lblStatus.Text = $"Redo: {st.Label}";
    }

    void Restore(UndoState st)
    {
        StopPlayback();
        bool audio = !ReferenceEquals(st.Clip, _clip) || st.Rate != _clipRate;
        if (audio)
        {
            _clip = st.Clip; _clipRate = st.Rate;
            _dirty = true;
            wave.SetData(_clip, _clipRate, _clip.Length > 0);
            SaveCurrentClip();
        }
        wave.InPoint = st.In <= _clip.Length ? st.In : -1;
        wave.OutPoint = st.Out <= _clip.Length ? st.Out : -1;
        if (st.Chain != _chain.ToJson())
        {
            int sel = clbChain.SelectedIndex;
            _chain = EffectChain.FromJson(st.Chain);
            _chainSnapshot = st.Chain;
            FillChainList(sel);
            SaveSet();
            if (_set != null) foreach (var s in _set.Slots) s.InstalledAt = null;
        }
        if (_slot != null && Math.Abs(st.Volume - _slot.VolumeDb) > 1e-9) SetVolume(st.Volume, false);
        wave.Invalidate();
        SchedulePreview();
    }

    // ------------------------------------------------------------ line volume

    void SetVolume(double db, bool undoable)
    {
        if (_slot == null) return;
        db = Math.Clamp(db, -24, 24);
        if (undoable && Math.Abs(db - _slot.VolumeDb) > 1e-9) PushUndo($"Volume {db:+0.0;-0.0;0.0} dB", "volume");
        _slot.VolumeDb = db;
        UpdateVolumeUi();
        SaveSet();
        _slot.InstalledAt = null;
        SchedulePreview();
    }

    void UpdateVolumeUi()
    {
        double db = _slot?.VolumeDb ?? 0;
        _loadingVolume = true;
        tbVolume.Value = Math.Clamp((int)Math.Round(db * 2), tbVolume.Minimum, tbVolume.Maximum);
        _loadingVolume = false;
        lblVolume.Text = $"Volume {db:+0.0;-0.0;0.0} dB";
        wave.DisplayGain = (float)DspUtil.FromDb(db);
        wave.Invalidate();
    }
    bool _loadingVolume;

    static float[] WithVolume(float[] x, double db)
    {
        if (Math.Abs(db) < 0.01) return x;
        var y = (float[])x.Clone();
        DspUtil.Gain(y, db);
        return y;
    }

    // ------------------------------------------------------------ original game sounds

    readonly Dictionary<string, (float[] data, int rate)?> _origCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The game's current sound for a line (the one it replaces, else its own name), cached.</summary>
    (float[] data, int rate)? GetOriginal(VoiceSlot? s)
    {
        if (_game == null || s == null) return null;
        foreach (var name in new[] { s.ReplacesName, s.Name })
        {
            if (string.IsNullOrEmpty(name)) continue;
            if (!_origCache.TryGetValue(name, out var o))
            {
                try { var d = _game.LoadOriginal(name, out int r); o = d == null ? null : (d, r); } catch { o = null; }
                _origCache[name] = o;
            }
            if (o != null) return o;
        }
        return null;
    }

    double OriginalSeconds(VoiceSlot? s) { var o = GetOriginal(s); return o == null ? 0 : o.Value.data.Length / (double)o.Value.rate; }

    void UpdateRefMark()
    {
        double sec = OriginalSeconds(_slot);
        wave.RefSample = sec > 0 ? (int)(sec * (_clip.Length > 0 ? _clipRate : wave.Rate)) : -1;
    }

    /// <summary>Longest allowed take for the current line, in seconds.</summary>
    double MaxTakeSeconds()
    {
        int i = cbMaxLen.SelectedIndex;
        double[] fixedLen = { 0, 2, 3, 5, 8, 15, 30, 60 };
        if (i > 0 && i < fixedLen.Length) return fixedLen[i];
        double o = OriginalSeconds(_slot);
        return o > 0 ? Math.Clamp(o * 3, 3, 60) : 10;
    }

    /// <summary>A private copy of the unit's chain, with this line's original sound as the 'Similar to original' reference.</summary>
    EffectChain ChainFor(VoiceSlot? s)
    {
        var c = CloneChain();
        if (s?.AiVoice != null) foreach (var e in c.Effects.OfType<AiVoiceEffect>()) e.Enabled = false;   // already converted
        if (c.Effects.Any(e => e is IReferenceUser && e.Enabled))
        {
            var o = GetOriginal(s);
            if (o != null) { c.Reference = o.Value.data; c.ReferenceRate = o.Value.rate; }
        }
        return c;
    }

    bool NeedClip()
    {
        if (_clip.Length > 0) return true;
        lblStatus.Text = "Nothing recorded yet for this line.";
        return false;
    }

    // ------------------------------------------------------------ recording

    string InDevice => (cbIn.SelectedItem as AudioDevice)?.Id ?? "";
    string OutDevice => (cbOut.SelectedItem as AudioDevice)?.Id ?? "";

    bool _retake;
    VoiceSlot? _lastRecorded;

    /// <summary>Record the last recorded line again (even if auto-advance already moved on); the old take stays in Takes.</summary>
    void Retake()
    {
        if (_rec.IsRecording || _countdownEnd != null) { ToggleRecord(); return; }
        var target = _lastRecorded != null && _set?.Slots.Contains(_lastRecorded) == true ? _lastRecorded : _slot;
        if (target == null) { MessageBox.Show(this, "Pick a line first."); return; }
        _advanceAt = null;
        if (target != _slot) SelectSlotInList(target);
        _retake = true;
        ToggleRecord();
    }

    void ToggleRecord()
    {
        _advanceAt = null;
        if (_rec.IsRecording) { FinishRecording(); return; }
        if (_countdownEnd != null) { _countdownEnd = null; wave.Overlay = ""; btnRec.Text = "●  REC"; wave.Invalidate(); return; }
        if (_slot == null)
        {
            if (_set?.Slots.Count > 0) SelectSlotInList(_set.Slots[0]);
            else { MessageBox.Show(this, _game == null ? "Load your game first (📂 top left), then pick a unit and a voice line." : "Pick a unit and a voice line first (or ➕ Add line).", "Record"); return; }
        }
        StopPlayback();
        if (_rec.Armed) { _rec.Stop(); btnMonitor.Text = "🎚 Test mic"; }
        btnRec.Text = "■  STOP";
        if (chkCountdown.Checked) { _countdownEnd = DateTime.Now.AddSeconds(1.5); wave.Overlay = "3"; wave.Invalidate(); }
        else BeginCapture();
    }

    void BeginCapture()
    {
        _countdownEnd = null;
        try { _rec.Start(InDevice); }
        catch (Exception ex)
        {
            btnRec.Text = "●  REC"; wave.Overlay = "";
            MessageBox.Show(this, "Could not open the microphone:\n" + ex.Message + "\n\nCheck the 🎤 In device and Windows microphone privacy settings.", "Record", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        _recStart = DateTime.Now;
        _heardVoice = false;
        wave.LiveMode = true;
        wave.Overlay = "● REC  —  speak now";
        wave.SetGhost(null);
        wave.LiveWindowSeconds = _maxTake = MaxTakeSeconds();
        wave.SetData(Array.Empty<float>(), _rec.SampleRate);
        double o = OriginalSeconds(_slot);
        wave.RefSample = o > 0 ? (int)(o * _rec.SampleRate) : -1;
        lblStatus.Text = $"Recording {_slot?.Name} at {_rec.SampleRate} Hz - up to {_maxTake:0.#} s" + (o > 0 ? $" (original is {o:0.00} s)" : "") + "...  (R or Space to stop)";
    }

    void FinishRecording()
    {
        var data = _rec.Stop();
        int rate = _rec.SampleRate;
        wave.LiveMode = false; wave.Overlay = "";
        btnRec.Text = "●  REC";
        meter.SetLevel(0);
        UpdateRefMark();
        if (data.Length < rate / 10)
        {
            wave.SetData(_clip, _clipRate);
            lblStatus.Text = "Take too short - ignored.";
            return;
        }
        bool clipped = _rec.Clipped;
        _lastRecorded = _slot;
        // keep the raw take
        if (_ws != null && _unit != null && _slot != null)
        {
            try { WavIO.Save(Path.Combine(_ws.TakesDir(_unit.Id), $"{_slot.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.wav"), data, rate); } catch { }
        }
        DspUtil.RemoveDc(data, rate);
        var notes = new List<string>();
        if (chkAutoDenoise.Checked)
        {
            ApplyNoiseSettings();
            data = _noise.Process(data, rate);
            notes.Add("noise reduced");
        }
        if (chkAutoTrim.Checked)
        {
            var (s, e) = AutoTrim.Detect(data, rate);
            if (e - s > rate / 10 && (s > 0 || e < data.Length))
            {
                data = data[s..e];
                DspUtil.Fade(data, rate / 200, rate / 50);
                notes.Add("trimmed");
            }
        }
        // level quiet takes (the raw take is kept in Takes), so the waveform and playback are never tiny
        float pk = DspUtil.Peak(data);
        if (pk > 1e-4f && pk < 0.5f)
        {
            double boost = DspUtil.ToDb(0.89 / pk);
            DspUtil.Gain(data, boost);
            notes.Add($"levelled +{boost:0} dB");
        }
        SetClip(data, rate, "record", keepView: false);
        wave.Fit(); wave.Invalidate();
        FillTakes();
        double peakDb = DspUtil.ToDb(pk);
        lblStatus.Text = $"Take recorded: {data.Length / (double)rate:0.00}s, peak {peakDb:0.0} dB" + (notes.Count > 0 ? $" ({string.Join(", ", notes)})" : "")
                         + (clipped ? "   ⚠ CLIPPED - lower the gain and record again" : peakDb < -20 ? "   (quiet - raise the gain or move closer)" : "");
        if (chkAdvance.Checked && !_retake) _advanceAt = DateTime.Now.AddSeconds(1.4);
        if (_retake) lblStatus.Text += "   🔁 Retake done - the previous take is in the Takes list.";
        _retake = false;
        if (_set?.AiModelName is { Length: > 0 } ai && _chain.Effects.OfType<AiVoiceEffect>().All(e => !e.Enabled))
            lblStatus.Text += $"   This unit uses an applied AI voice ({ai}) - press ✨ Apply AI voice → this line to convert the new take.";
        FillUnitListLater();
    }

    void FillUnitListLater() => BeginInvoke(new Action(() =>
    {
        // refresh the "recorded" counter of the current unit without rebuilding the whole list
        foreach (ListViewItem it in lvUnits.Items)
            if (it.Tag == _unit && _ws != null && _unit != null && _game != null)
            {
                int voices = _game.Categories.Sum(c => _game.ResolveVoice(_unit, c.Key).Count);
                int rec = Directory.Exists(_ws.UnitDir(_unit.Id)) ? Directory.GetFiles(_ws.UnitDir(_unit.Id), "*.wav").Length : 0;
                it.SubItems[1].Text = $"{_unit.Id} · {voices} voice lines" + (rec > 0 ? $" · 🎙 {rec} recorded" : "");
                it.ForeColor = rec > 0 ? Theme.Accent : Theme.Text;
            }
    }));

    void AdvanceToNextLine()
    {
        if (_set == null || _slot == null || _ws == null || _unit == null) return;
        int i = _set.Slots.IndexOf(_slot);
        var next = _set.Slots.Skip(i + 1).FirstOrDefault(s => !_ws.HasTake(_unit.Id, s.Name))
                   ?? _set.Slots.Take(i).FirstOrDefault(s => !_ws.HasTake(_unit.Id, s.Name));
        if (next != null) { SelectSlotInList(next); lblStatus.Text = $"Next line: {next.Name} - press R when ready."; }
        else lblStatus.Text = "🎉 Every line of this unit has a recording. Go to 💾 Save & install.";
    }

    void ToggleMonitor()
    {
        if (_rec.IsRecording) return;
        if (_rec.Armed) { _rec.Stop(); btnMonitor.Text = "🎚 Test mic"; meter.SetLevel(0); return; }
        try { _rec.Start(InDevice, keep: false); btnMonitor.Text = "🎚 Stop test"; }
        catch (Exception ex) { MessageBox.Show(this, "Could not open the microphone:\n" + ex.Message); }
    }

    void UiTick()
    {
        _tick++;
        if (_rec.IsRecording || _rec.Armed)
        {
            meter.SetLevel(_rec.Level);
            meter.Clip = _rec.Clipped;
        }
        if (_countdownEnd != null)
        {
            double left = (_countdownEnd.Value - DateTime.Now).TotalSeconds;
            if (left <= 0) BeginCapture();
            else { var t = ((int)Math.Ceiling(left / 0.5)).ToString(); if (wave.Overlay != t) { wave.Overlay = t; wave.Invalidate(); } }
        }
        if (_rec.IsRecording && _tick % 2 == 0)
        {
            var snap = _rec.Snapshot();
            wave.SetData(snap, _rec.SampleRate, true);
            wave.ShowEnd();
            double secs = snap.Length / (double)_rec.SampleRate;
            string ov = $"● REC  —  speak now     {secs:0.0} / {_maxTake:0.#} s";
            if (wave.Overlay != ov) wave.Overlay = ov;
            if (chkAutoStop.Checked && secs > 0.4)
            {
                double db = DspUtil.ToDb(DspUtil.Rms(snap, snap.Length - _rec.SampleRate / 20, snap.Length));
                if (db > -34) { _heardVoice = true; _lastVoice = DateTime.Now; }
                if (_heardVoice && (DateTime.Now - _lastVoice).TotalSeconds > (double)nudSilence.Value) { FinishRecording(); return; }
            }
            if (secs >= _maxTake) { FinishRecording(); lblStatus.Text += $"   (stopped at the {_maxTake:0.#} s limit - change 'Max' if you need longer)"; }
        }
        bool playing = _player.IsPlaying;
        if (playing)
        {
            if (_player.Tag as string == "clip") { wave.Playhead = _player.PositionSample; wave.Invalidate(); }
        }
        else if (_wasPlaying)
        {
            wave.Playhead = -1; wave.Invalidate();
            btnPlay.Text = "▶ Play";
        }
        _wasPlaying = playing;
        if (_previewDue != null && DateTime.Now >= _previewDue && !_previewRunning) RunPreview();
        if (_advanceAt != null && DateTime.Now >= _advanceAt && !_rec.IsRecording && !playing) { _advanceAt = null; AdvanceToNextLine(); }
    }

    // ------------------------------------------------------------ playback

    void StopPlayback() { _player.Stop(); wave.Playhead = -1; btnPlay.Text = "▶ Play"; wave.Invalidate(); }

    void StopAll()
    {
        if (_rec.IsRecording) FinishRecording();
        if (_rec.Armed) { _rec.Stop(); btnMonitor.Text = "🎚 Test mic"; }
        _countdownEnd = null; wave.Overlay = "";
        StopPlayback();
    }

    async void TogglePlay()
    {
        _advanceAt = null;
        if (_rec.IsRecording) { FinishRecording(); return; }
        if (_player.IsPlaying) { StopPlayback(); return; }
        if (!NeedClip()) return;
        double vol = _slot?.VolumeDb ?? 0;
        // always the in-game loudness (normalize etc.), with or without FX, so every play button sounds the same
        float[] src = RenderPreview(_clip, _clipRate, new EffectChain(), vol);
        if (chkFx.Checked && _chain.Effects.Any(e => e.Enabled))
        {
            if (_processed == null || _previewDoneVersion != _previewVersion)
            {
                lblStatus.Text = "Processing effects...";
                var v = _previewVersion;
                var chain = ChainFor(_slot); var clip = _clip;
                if (chain.Effects.Any(e => e.Enabled && e is AiVoiceEffect)) lblStatus.Text = "AI voice: converting with VCClient...";
                try { _processed = await Task.Run(() => RenderPreview(clip, _clipRate, chain, vol)); }
                catch (Exception ex) { lblStatus.Text = RenderError(ex); return; }
                _previewDoneVersion = v;
                wave.SetGhost(_processed);
            }
            src = _processed;
        }
        int start = 0, end = src.Length;
        if (wave.HasSelection) { start = wave.SelStart; end = wave.SelEnd; }
        else if (wave.InPoint >= 0 || wave.OutPoint >= 0) { start = Math.Max(0, wave.InPoint); end = wave.OutPoint >= 0 ? wave.OutPoint : src.Length; }
        else if (wave.CursorSample > 0 && wave.CursorSample < src.Length - _clipRate / 20) start = wave.CursorSample;
        start = Math.Clamp(start, 0, src.Length); end = Math.Clamp(end, start, src.Length);
        try
        {
            _player.Play(src, _clipRate, OutDevice, start, end, "clip");
            btnPlay.Text = "■ Stop";
            lblStatus.Text = chkFx.Checked ? "Playing with FX (A = compare clean)" : "Playing clean take (A = hear with FX)";
        }
        catch (Exception ex) { MessageBox.Show(this, "Playback failed: " + ex.Message); }
    }

    void PlayOriginal()
    {
        if (_game == null || _slot == null) return;
        StopPlayback();
        var name = _slot.ReplacesName ?? _slot.Name;
        var o = GetOriginal(_slot);
        if (o == null) { lblStatus.Text = $"No original sound '{name}' in the game to play."; return; }
        var (data, rate) = o.Value;
        try { _player.Play(data, rate, OutDevice, 0, -1, "orig"); lblStatus.Text = $"Playing original {name} ({data.Length / (double)rate:0.00}s)"; }
        catch (Exception ex) { MessageBox.Show(this, "Playback failed: " + ex.Message); }
    }

    void PlayFromList()
    {
        if (rbDblMine.Checked)
        {
            if (_clip.Length > 0) PlayMine();
            else { lblStatus.Text = "No recording for this line yet - playing the original instead."; PlayOriginal(); }
        }
        else PlayOriginal();
    }

    async void PlayMine()
    {
        if (!NeedClip()) return;
        StopPlayback();
        var chain = ChainFor(_slot); var clip = _clip; int rate0 = _clipRate; double vol = _slot?.VolumeDb ?? 0;
        float[] y;
        try { y = await Task.Run(() => RenderPreview(clip, rate0, chain, vol)); }
        catch (Exception ex) { lblStatus.Text = RenderError(ex); return; }
        _player.Play(y, _clipRate, OutDevice, 0, -1, "mine");
        lblStatus.Text = "Playing your line with the unit's FX";
    }

    async void PlayAllMine()
    {
        if (_set == null || _ws == null || _unit == null) return;
        SaveCurrentClip();
        StopPlayback();
        var jobs = _set.Slots.Where(s => File.Exists(_ws.TakePath(_unit.Id, s.Name)))
                             .Select(s => (path: _ws.TakePath(_unit.Id, s.Name), chain: ChainFor(s), vol: s.VolumeDb)).ToList();
        var paths = jobs;
        if (paths.Count == 0) { lblStatus.Text = "No recordings for this unit yet."; return; }
        lblStatus.Text = $"Rendering {paths.Count} lines...";
        bool norm = chkNormalize.Checked;
        const int rate = 44100;
        float[] all;
        try { all = await Task.Run(() =>
        {
            var list = new List<float>();
            foreach (var j in jobs)
            {
                var x = WavIO.Load(j.path, out int r);
                var y = RenderFinal(x, r, j.chain, norm, rate, j.vol);
                list.AddRange(y);
                list.AddRange(new float[rate * 4 / 10]);
            }
            return list.ToArray();
        }); }
        catch (Exception ex) { lblStatus.Text = RenderError(ex); return; }
        _player.Play(all, rate, OutDevice, 0, -1, "all");
        lblStatus.Text = $"Playing all {paths.Count} recorded lines of {_unit.Id}";
    }

    // ------------------------------------------------------------ effect preview

    EffectChain CloneChain() => EffectChain.FromJson(_chain.ToJson());

    void SchedulePreview()
    {
        _previewVersion++;
        _processed = null;
        _previewDue = DateTime.Now.AddMilliseconds(220);
    }

    void RunPreview()
    {
        _previewDue = null;
        if (_clip.Length == 0) { wave.SetGhost(null); return; }
        if (!_chain.Effects.Any(e => e.Enabled)) { _processed = RenderPreview(_clip, _clipRate, new EffectChain(), _slot?.VolumeDb ?? 0); _previewDoneVersion = _previewVersion; wave.SetGhost(null); return; }
        _previewRunning = true;
        int v = _previewVersion;
        var clip = _clip; int rate = _clipRate; var chain = ChainFor(_slot); double vol = _slot?.VolumeDb ?? 0;
        string? err = null;
        bool ai = chain.Effects.Any(e => e.Enabled && e is AiVoiceEffect);
        if (ai) lblStatus.Text = "AI voice: converting with VCClient...";
        Task.Run(() =>
        {
            try { return RenderPreview(clip, rate, chain, vol); }
            catch (Exception ex) { err = RenderError(ex); return null; }
        }).ContinueWith(t =>
        {
            BeginInvoke(new Action(() =>
            {
                _previewRunning = false;
                if (v != _previewVersion) return;
                if (t.Result == null) { if (err != null) lblStatus.Text = err; return; }
                if (ai) lblStatus.Text = "AI voice ready. Space plays the line.";
                _processed = t.Result;
                _previewDoneVersion = v;
                wave.SetGhost(chkFx.Checked ? _processed : null);
            }));
        });
    }

    /// <summary>What the line will sound like, at the recording's rate (for audition and the ghost waveform).</summary>
    float[] RenderPreview(float[] clip, int rate, EffectChain chain, double volumeDb)
    {
        var y = chain.Process(WithVolume(clip, volumeDb), rate);
        if (chkNormalize.Checked) DspUtil.Normalize(y, -1);
        else { float p = DspUtil.Peak(y); if (p > 0.99f) DspUtil.Gain(y, DspUtil.ToDb(0.99 / p)); }
        return y;
    }

    /// <summary>The final sound: effects, loudness, resample to the game rate, de-click fades.</summary>
    static float[] RenderFinal(float[] clip, int rate, EffectChain chain, bool normalize, int outRate, double volumeDb)
    {
        var y = chain.Process(WithVolume(clip, volumeDb), rate);
        if (normalize) DspUtil.Normalize(y, -1);
        else { float p = DspUtil.Peak(y); if (p > 0.99f) DspUtil.Gain(y, DspUtil.ToDb(0.99 / p)); }
        y = DspUtil.Resample(y, rate, outRate);
        float p2 = DspUtil.Peak(y);
        if (p2 > 0.995f) DspUtil.Gain(y, DspUtil.ToDb(0.995 / p2));
        DspUtil.Fade(y, outRate / 400, outRate / 200);
        return y;
    }

    // ------------------------------------------------------------ editing

    (int s, int e) SelOrAll() => wave.HasSelection ? (wave.SelStart, wave.SelEnd) : (0, _clip.Length);

    void SetIn()
    {
        if (!NeedClip()) return;
        PushUndo("Set In flag");
        wave.InPoint = wave.HasSelection ? wave.SelStart : wave.CursorSample;
        if (wave.OutPoint >= 0 && wave.OutPoint <= wave.InPoint) wave.OutPoint = -1;
        if (wave.HasSelection) wave.OutPoint = wave.SelEnd;
        wave.Invalidate();
    }

    void SetOut()
    {
        if (!NeedClip()) return;
        PushUndo("Set Out flag");
        wave.OutPoint = wave.HasSelection ? wave.SelEnd : wave.CursorSample;
        if (wave.InPoint >= wave.OutPoint) wave.InPoint = -1;
        wave.Invalidate();
    }

    void CropToMarkers()
    {
        if (!NeedClip()) return;
        int s = Math.Max(0, wave.InPoint), e = wave.OutPoint >= 0 ? wave.OutPoint : _clip.Length;
        if (wave.InPoint < 0 && wave.OutPoint < 0) { lblStatus.Text = "Set the In (I) and/or Out (O) flags first."; return; }
        if (e - s < 10) return;
        var y = _clip[s..e];
        DspUtil.Fade(y, _clipRate / 400, _clipRate / 200);
        SetClip(y, _clipRate, "Cropped to In/Out", false);
    }

    void CropToSelection()
    {
        if (!NeedClip() || !wave.HasSelection) { lblStatus.Text = "Drag on the waveform to select first."; return; }
        var y = _clip[wave.SelStart..wave.SelEnd];
        DspUtil.Fade(y, _clipRate / 400, _clipRate / 200);
        SetClip(y, _clipRate, "Cropped to selection", false);
    }

    void DeleteSelection()
    {
        if (!NeedClip() || !wave.HasSelection) return;
        int s = wave.SelStart, e = wave.SelEnd;
        var y = new float[_clip.Length - (e - s)];
        Array.Copy(_clip, 0, y, 0, s);
        Array.Copy(_clip, e, y, s, _clip.Length - e);
        // short crossfade over the cut
        int xf = Math.Min(Math.Min(s, _clip.Length - e), _clipRate / 200);
        for (int i = 0; i < xf; i++)
        {
            float t = i / (float)xf;
            y[s - xf + i] = _clip[s - xf + i] * (1 - t) + _clip[e - xf + i] * t;
        }
        wave.ClearSelection();
        SetClip(y, _clipRate, "Deleted selection");
    }

    void SilenceSelection()
    {
        if (!NeedClip() || !wave.HasSelection) return;
        var y = (float[])_clip.Clone();
        int s = wave.SelStart, e = wave.SelEnd, f = Math.Min((e - s) / 4, _clipRate / 200);
        for (int i = s; i < e; i++)
        {
            float g = 0;
            if (i - s < f) g = 1 - (i - s) / (float)f;
            else if (e - i < f) g = 1 - (e - i) / (float)f;
            y[i] *= g;
        }
        SetClip(y, _clipRate, "Silenced selection");
    }

    void FadeSel(bool fadeIn)
    {
        if (!NeedClip()) return;
        var (s, e) = wave.HasSelection ? (wave.SelStart, wave.SelEnd) : fadeIn ? (0, Math.Min(_clip.Length, _clipRate / 10)) : (Math.Max(0, _clip.Length - _clipRate / 5), _clip.Length);
        var y = (float[])_clip.Clone();
        for (int i = s; i < e; i++)
        {
            float t = (i - s) / (float)Math.Max(1, e - s);
            y[i] *= fadeIn ? t * t : (1 - t) * (1 - t);
        }
        SetClip(y, _clipRate, fadeIn ? "Fade in" : "Fade out");
    }

    void DoNormalize()
    {
        if (!NeedClip()) return;
        var y = (float[])_clip.Clone();
        var (s, e) = SelOrAll();
        float p = DspUtil.Peak(y, s, e);
        if (p < 1e-6) return;
        float g = (float)(DspUtil.FromDb(-1) / p);
        for (int i = s; i < e; i++) y[i] *= g;
        SetClip(y, _clipRate, $"Normalized ({DspUtil.ToDb(g):+0.0;-0.0} dB)");
    }

    void DoGain(double db)
    {
        if (!NeedClip()) return;
        var y = (float[])_clip.Clone();
        var (s, e) = SelOrAll();
        float g = (float)DspUtil.FromDb(db);
        for (int i = s; i < e; i++) y[i] *= g;
        SetClip(y, _clipRate, $"Gain {db:+0;-0} dB");
    }

    void DoHighPass()
    {
        if (!NeedClip()) return;
        var y = (float[])_clip.Clone();
        new Biquad(Biquad.Kind.HighPass, _clipRate, 80, 0.707).Apply(y);
        new Biquad(Biquad.Kind.HighPass, _clipRate, 80, 0.707).Apply(y);
        SetClip(y, _clipRate, "Removed rumble below 80 Hz");
    }

    void DoDepop()
    {
        if (!NeedClip()) return;
        var low = (float[])_clip.Clone();
        new Biquad(Biquad.Kind.LowPass, _clipRate, 160, 0.707).Apply(low);
        new Biquad(Biquad.Kind.LowPass, _clipRate, 160, 0.707).Apply(low);
        double rms = DspUtil.Rms(low, 0, low.Length);
        double thr = Math.Max(rms * 2.5, 0.02);
        var y = (float[])_clip.Clone();
        double env = 0, att = Math.Exp(-1.0 / (_clipRate * 0.001)), rel = Math.Exp(-1.0 / (_clipRate * 0.06));
        for (int i = 0; i < y.Length; i++)
        {
            double a = Math.Abs(low[i]);
            env = a > env ? att * env + (1 - att) * a : rel * env + (1 - rel) * a;
            double g = env > thr ? thr / env : 1;
            y[i] = (float)(y[i] - low[i] + low[i] * g);
        }
        SetClip(y, _clipRate, "Softened plosive pops");
    }

    void DoAutoTrim()
    {
        if (!NeedClip()) return;
        var (s, e) = AutoTrim.Detect(_clip, _clipRate);
        if (e - s < _clipRate / 20 || (s == 0 && e == _clip.Length)) { lblStatus.Text = "Nothing to trim."; return; }
        var y = _clip[s..e];
        DspUtil.Fade(y, _clipRate / 200, _clipRate / 50);
        SetClip(y, _clipRate, $"Auto-trimmed {(s + _clip.Length - e) / (double)_clipRate:0.00}s of silence", false);
        wave.Fit(); wave.Invalidate();
    }

    void AutoTrimToFlags()
    {
        if (!NeedClip()) return;
        var (s, e) = AutoTrim.Detect(_clip, _clipRate);
        PushUndo("Auto-trim flags");
        wave.InPoint = s; wave.OutPoint = e; wave.Invalidate();
        lblStatus.Text = "Flags placed around the speech. Drag them to fine-tune, then ✂ Crop to In/Out.";
    }

    void ApplyNoiseSettings()
    {
        _noise.ReductionDb = tbNoiseRed.Value;
        _noise.SensitivityDb = tbNoiseSens.Value;
    }

    void UpdateNoiseLabels()
    {
        lblNoiseRed.Text = $"Reduction {tbNoiseRed.Value} dB";
        lblNoiseSens.Text = $"Sensitivity {tbNoiseSens.Value} dB";
    }

    void ResetNoiseProfile()
    {
        _noise = new NoiseReducer();
        lblProfile.Text = "Noise profile: auto (quietest parts of the clip)";
    }

    void LearnNoiseFromSelection()
    {
        if (!NeedClip()) return;
        if (!wave.HasSelection || wave.SelEnd - wave.SelStart < _clipRate / 10)
        { MessageBox.Show(this, "Select at least 0.1 s of the waveform that contains only background noise (no voice), then click again.", "Learn noise"); return; }
        _noise.LearnProfile(_clip[wave.SelStart..wave.SelEnd], _clipRate);
        lblProfile.Text = $"Noise profile: learned from {(wave.SelEnd - wave.SelStart) / (double)_clipRate:0.00}s selection ✓";
        lblStatus.Text = "Noise profile learned. Now click ✨ Reduce noise (works on the whole line, or on the selection).";
    }

    async void LearnRoomTone()
    {
        if (_rec.IsRecording) return;
        StopAll();
        if (MessageBox.Show(this, "Stay completely quiet for 2 seconds after clicking OK.\nThe tool records your room's background noise and learns it.", "Learn room tone", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        try
        {
            _rec.Start(InDevice);
            wave.Overlay = "🤫 Recording room tone...";
            wave.Invalidate();
            await Task.Delay(2200);
            var data = _rec.Stop();
            int rate = _rec.SampleRate;
            _noise.LearnProfile(data[Math.Min(data.Length, rate / 5)..], rate);
            lblProfile.Text = $"Noise profile: room tone ({DspUtil.ToDb(DspUtil.Rms(data, 0, data.Length)):0} dB) ✓";
            lblStatus.Text = "Room tone learned. ✨ Reduce noise and 'Auto noise-reduce' now use it.";
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not record: " + ex.Message); }
        finally { wave.Overlay = ""; wave.Invalidate(); }
    }

    async void DoDenoise()
    {
        if (!NeedClip()) return;
        ApplyNoiseSettings();
        lblStatus.Text = "Reducing noise...";
        Cursor = Cursors.WaitCursor;
        var clip = _clip; int rate = _clipRate;
        var (s, e) = SelOrAll();
        var nr = _noise;
        bool hadProfile = nr.Profile != null;
        var y = await Task.Run(() =>
        {
            var reducer = hadProfile ? nr : new NoiseReducer { ReductionDb = nr.ReductionDb, SensitivityDb = nr.SensitivityDb };
            if (!hadProfile) reducer.LearnProfileAuto(clip, rate);
            var outp = (float[])clip.Clone();
            var part = reducer.Process(clip[s..e], rate);
            Array.Copy(part, 0, outp, s, Math.Min(part.Length, e - s));
            return outp;
        });
        Cursor = Cursors.Default;
        SetClip(y, rate, $"Noise reduced ({tbNoiseRed.Value} dB, {(hadProfile ? "learned profile" : "auto profile")})");
    }

    void OpenDenoiser()
    {
        if (!NeedClip()) return;
        StopAll();
        int ss = wave.HasSelection ? wave.SelStart : -1, se = wave.HasSelection ? wave.SelEnd : -1;
        using var dlg = new DenoiseDialog(_clip, _clipRate, ss, se, _noise, tbNoiseRed.Value, _player, OutDevice);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result == null) return;
        if (dlg.LearnedProfile != null)
        {
            _noise.SetProfile(dlg.LearnedProfile, _clipRate);
            lblProfile.Text = "Noise profile: from the 🧽 Denoiser ✓";
        }
        tbNoiseRed.Value = (int)Math.Clamp(dlg.ReductionDb, tbNoiseRed.Minimum, tbNoiseRed.Maximum);
        SetClip(dlg.Result, _clipRate, $"Denoiser ({dlg.ReductionDb:0} dB)");
    }

    void ImportAudio()
    {
        if (_slot == null) { MessageBox.Show(this, "Pick a voice line first."); return; }
        using var dlg = new OpenFileDialog { Filter = "Audio|*.wav;*.mp3;*.aiff;*.aif;*.wma;*.aud|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) ImportAudioFile(dlg.FileName);
    }

    void ImportAudioFile(string path)
    {
        if (_slot == null) { MessageBox.Show(this, "Pick a voice line first."); return; }
        try
        {
            float[] data; int rate;
            if (path.EndsWith(".aud", StringComparison.OrdinalIgnoreCase)) data = Formats.AudFile.Decode(File.ReadAllBytes(path), out rate);
            else data = WavIO.Load(path, out rate);
            SetClip(data, rate, "Imported " + Path.GetFileName(path), false);
            wave.Fit(); wave.Invalidate();
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not import: " + ex.Message); }
    }

    void ExportWav()
    {
        if (!NeedClip()) return;
        using var dlg = new SaveFileDialog { Filter = "WAV|*.wav", FileName = (_slot?.Name ?? "voice") + ".wav" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var y = RenderFinal(_clip, _clipRate, ChainFor(_slot), chkNormalize.Checked, OutputRate, _slot?.VolumeDb ?? 0);
        WavIO.Save16(dlg.FileName, DspUtil.ToPcm16(y), OutputRate);
        lblStatus.Text = "Saved " + dlg.FileName;
    }

    void FillTakes()
    {
        _loadingUi = true;
        cbTakes.Items.Clear();
        cbTakes.Items.Add("(current)");
        if (_ws != null && _unit != null && _slot != null && Directory.Exists(_ws.TakesDir(_unit.Id)))
        {
            foreach (var f in Directory.GetFiles(_ws.TakesDir(_unit.Id), _slot.Name + "_*.wav").OrderByDescending(x => x))
            {
                var stamp = Path.GetFileNameWithoutExtension(f)[(_slot.Name.Length + 1)..];
                string label = DateTime.TryParseExact(stamp, "yyyyMMdd_HHmmss", null, System.Globalization.DateTimeStyles.None, out var dt) ? dt.ToString("MMM d  HH:mm:ss") : stamp;
                cbTakes.Items.Add(new TakeItem(f, "raw take  " + label));
            }
        }
        cbTakes.SelectedIndex = 0;
        _loadingUi = false;
        cbTakes.SelectedIndexChanged -= TakeChosen;
        cbTakes.SelectedIndexChanged += TakeChosen;
    }

    void TakeChosen(object? sender, EventArgs e)
    {
        if (_loadingUi || cbTakes.SelectedItem is not TakeItem t) return;
        try
        {
            var data = WavIO.Load(t.Path, out int rate);
            SetClip(data, rate, "Restored " + t.Label, false);
            wave.Fit(); wave.Invalidate();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    record TakeItem(string Path, string Label) { public override string ToString() => Label; }

    int OutputRate => cbRate.SelectedIndex == 1 ? 44100 : cbRate.SelectedIndex == 2 ? 11025 : 22050;

    // ------------------------------------------------------------ keyboard

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool typing = ActiveControl is TextBox || (ActiveControl is ComboBox cb && cb.DropDownStyle == ComboBoxStyle.DropDown) || ActiveControl is NumericUpDown;
        switch (keyData)
        {
            case Keys.Control | Keys.Z when !typing: Undo(); return true;
            case Keys.Control | Keys.Y when !typing: Redo(); return true;
            case Keys.Control | Keys.S: InstallLines(onlyCurrent: true); return true;
            case Keys.Control | Keys.A when !typing: wave.SelectAll(); return true;
        }
        if (!typing)
        {
            switch (keyData)
            {
                case Keys.R: ToggleRecord(); return true;
                case Keys.E: Retake(); return true;
                case Keys.Space: TogglePlay(); return true;
                case Keys.I: SetIn(); return true;
                case Keys.O: SetOut(); return true;
                case Keys.T: DoAutoTrim(); return true;
                case Keys.N: DoDenoise(); return true;
                case Keys.G: PlayOriginal(); return true;
                case Keys.A: chkFx.Checked = !chkFx.Checked; return true;
                case Keys.Delete: DeleteSelection(); return true;
                case Keys.Escape: StopAll(); wave.ClearSelection(); return true;
                case Keys.PageDown: MoveLine(1); return true;
                case Keys.PageUp: MoveLine(-1); return true;
                case Keys.F2: EditScript(); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void MoveLine(int dir)
    {
        if (_set == null || _set.Slots.Count == 0) return;
        int i = _slot == null ? -1 : _set.Slots.IndexOf(_slot);
        int j = Math.Clamp(i + dir, 0, _set.Slots.Count - 1);
        SelectSlotInList(_set.Slots[j]);
    }
}
