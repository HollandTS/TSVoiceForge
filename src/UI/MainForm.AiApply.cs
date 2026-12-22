using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>
/// 'Apply AI voice': converts the recordings themselves (your own voice is kept in the unit's 'own' folder),
/// so playback and saving no longer need VCClient. 'My own voice back' undoes it.
/// </summary>
public partial class MainForm
{
    string OwnDir(string unitId) => Path.Combine(_ws!.UnitDir(unitId), "own");
    string OwnPath(string unitId, string sound) => Path.Combine(OwnDir(unitId), sound + ".wav");

    /// <summary>The line's recording is no longer an AI conversion (new take / original): drop the kept own-voice copy.</summary>
    void ForgetAi(VoiceSlot s)
    {
        s.AiVoice = null;
        if (_unit != null) try { File.Delete(OwnPath(_unit.Id, s.Name)); } catch { }
    }

    bool _applyingAi;

    async void ApplyAiVoice(bool allLines) => await ApplyAiVoiceAsync(allLines);

    async Task ApplyAiVoiceAsync(bool allLines)
    {
        if (_applyingAi) return;
        if (_set == null || _unit == null || _ws == null) { MessageBox.Show(this, "Pick a unit first."); return; }
        var ai = _chain.Effects.OfType<AiVoiceEffect>().FirstOrDefault();
        if (ai == null || string.IsNullOrEmpty(ai.ModelId)) { MessageBox.Show(this, "Pick a voice in the AI voice panel first."); return; }
        StopAll();
        SaveCurrentClip();
        var unit = _unit; var ws = _ws;
        var slots = (allLines ? _set.Slots : _slot != null ? new List<VoiceSlot> { _slot } : new()).Where(s => ws.HasTake(unit.Id, s.Name)).ToList();
        if (slots.Count == 0) { MessageBox.Show(this, allLines ? "This unit has no recordings yet." : "This line has no recording yet."); return; }

        // the AI effect alone, with the panel's settings
        var conv = (AiVoiceEffect)EffectChain.FromJson(new EffectChain { Effects = { ai } }.ToJson()).Effects[0];
        conv.Enabled = true;
        _applyingAi = true;
        Cursor = Cursors.WaitCursor;
        int done = 0;
        string? error = null;
        try
        {
            foreach (var s in slots)
            {
                lblStatus.Text = $"🎭 Applying AI voice '{conv.ModelName}': {s.Name} ({done + 1}/{slots.Count})...";
                lblStatus.Refresh();
                string take = ws.TakePath(unit.Id, s.Name), own = OwnPath(unit.Id, s.Name);
                // always convert YOUR voice (not an earlier AI result)
                string source = s.AiVoice != null && File.Exists(own) ? own : take;
                var x = WavIO.Load(source, out int rate);
                float[] y;
                try { y = await Task.Run(() => conv.Process(x, rate)); }
                catch (Exception ex) { error = RenderError(ex); break; }
                if (source == take) { Directory.CreateDirectory(OwnDir(unit.Id)); File.Copy(take, own, true); }
                WavIO.Save(take, y, rate);
                s.AiVoice = conv.ModelName;
                s.InstalledAt = null;
                done++;
            }
        }
        finally { _applyingAi = false; Cursor = Cursors.Default; }

        if (done > 0)
        {
            // the recordings ARE the AI voice now: switch the live effect off (it keeps its settings for the next apply)
            foreach (var e in _chain.Effects.OfType<AiVoiceEffect>()) e.Enabled = false;
            _set.AiModelName = conv.ModelName;
            FillChainList(_chain.Effects.IndexOf(ai));
            ChainChanged("Apply AI voice");
            SyncFxToggles();
            AfterBulkChange();
        }
        lblStatus.Text = error != null
            ? $"AI voice applied to {done} of {slots.Count} line(s), then stopped: {error}"
            : $"✓ AI voice '{conv.ModelName}' applied to {done} line(s). They play and save without VCClient now. (↩ My own voice puts your voice back.)";
        if (error != null && !AutoConfirm) MessageBox.Show(this, error, "Apply AI voice", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void RestoreOwnVoice(bool allLines)
    {
        if (_set == null || _unit == null || _ws == null) return;
        StopAll();
        SaveCurrentClip();
        var slots = (allLines ? _set.Slots : _slot != null ? new List<VoiceSlot> { _slot } : new()).Where(s => s.AiVoice != null).ToList();
        if (slots.Count == 0) { lblStatus.Text = "No AI-converted lines here."; return; }
        int done = 0;
        foreach (var s in slots)
        {
            var own = OwnPath(_unit.Id, s.Name);
            if (!File.Exists(own)) { s.AiVoice = null; continue; }
            KeepOldTake(_unit.Id, s.Name, "ai");
            File.Copy(own, _ws.TakePath(_unit.Id, s.Name), true);
            File.Delete(own);
            s.AiVoice = null; s.InstalledAt = null;
            done++;
        }
        if (_set.Slots.All(s => s.AiVoice == null)) _set.AiModelName = null;
        AfterBulkChange();
        lblStatus.Text = $"↩ Your own voice is back on {done} line(s) (the AI versions are in the Takes list). Tick 🎭 AI voice to hear the AI live again.";
    }

    /// <summary>Before saving: lines that still need VCClient for the AI voice.</summary>
    bool CheckAiBeforeSave(List<VoiceSlot> recorded, Dictionary<VoiceSlot, EffectChain> chains)
    {
        var live = recorded.Where(s => chains[s].Effects.Any(e => e is AiVoiceEffect && e.Enabled)).ToList();
        if (live.Count == 0) return true;
        try
        {
            using var c = new VcClient(AiVoiceEffect.ServerUrl, AiVoiceEffect.Token);
            c.InfoAsync().Wait(TimeSpan.FromSeconds(4));
            return true;
        }
        catch
        {
            MessageBox.Show(this,
                $"{live.Count} line(s) use the AI voice live, but VCClient is not running, so they cannot be converted.\n\n" +
                "Either press ▶ Start VCClient in the AI voice panel (🎛 Voice FX tab), or - easier - press ✨ Apply to all lines there once: " +
                "then the recordings themselves have the AI voice and saving never needs VCClient again.",
                "AI voice", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
    }
}
