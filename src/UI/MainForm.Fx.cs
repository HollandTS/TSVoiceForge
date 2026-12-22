using System.Text.Json;
using TSVoiceForge.Audio;

namespace TSVoiceForge.UI;

/// <summary>The effect rack: presets, chain editing and parameter sliders.</summary>
public partial class MainForm
{
    EffectChain _chain = new();
    const string CustomMark = "★ ";

    Dictionary<string, string> CustomPresets
    {
        get
        {
            try { return string.IsNullOrEmpty(_s.CustomPresetsJson) ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(_s.CustomPresetsJson) ?? new(); }
            catch { return new(); }
        }
        set => _s.CustomPresetsJson = JsonSerializer.Serialize(value);
    }

    bool _presetSync;   // true while the preset box is set from code (no auto-apply)

    void RefreshPresetList()
    {
        _presetSync = true;
        var keep = cbPreset.Text;
        cbPreset.Items.Clear();
        foreach (var n in EffectChain.PresetNames) cbPreset.Items.Add(n);
        foreach (var n in CustomPresets.Keys) cbPreset.Items.Add(CustomMark + n);
        int i = cbPreset.Items.IndexOf(keep);
        cbPreset.SelectedIndex = i >= 0 ? i : Math.Min(2, cbPreset.Items.Count - 1);
        _presetSync = false;
    }

    string PresetDescription(string name) =>
        name.StartsWith(CustomMark) ? "Your saved preset." : EffectChain.PresetDescription(name);

    EffectChain ChainFromPreset(string name)
    {
        if (name.StartsWith(CustomMark) && CustomPresets.TryGetValue(name[CustomMark.Length..], out var json)) return EffectChain.FromJson(json);
        return EffectChain.FromPreset(name);
    }

    void LoadChainForUnit()
    {
        if (_set == null) return;
        _chain = !string.IsNullOrEmpty(_set.ChainJson) ? EffectChain.FromJson(_set.ChainJson) : ChainFromPreset(_set.Preset);
        _chainSnapshot = _chain.ToJson();
        _undo.Clear(); _redo.Clear();
        int i = cbPreset.Items.IndexOf(_set.Preset);
        _presetSync = true;
        if (i >= 0) cbPreset.SelectedIndex = i;
        _presetSync = false;
        FillChainList();
    }

    void ApplyPreset()
    {
        if (_set == null) { MessageBox.Show(this, "Pick a unit first - presets apply to all lines of a unit."); return; }
        _chain = ChainFromPreset(cbPreset.Text);
        _set.Preset = cbPreset.Text;
        var ai = _chain.Effects.OfType<AiVoiceEffect>().FirstOrDefault();
        FillChainList(ai != null ? _chain.Effects.IndexOf(ai) : -1);
        ChainChanged($"Preset {cbPreset.Text}");
        SyncFxToggles();
        lblStatus.Text = ai != null && string.IsNullOrEmpty(ai.ModelId)
            ? $"Preset '{cbPreset.Text}' applied - pick the AI voice in the panel on the right (VCClient must be started with ▶ Start VCClient)."
            : $"Preset '{cbPreset.Text}' applied to {_unit?.Id}. Press Space to hear it (Ctrl+Z undoes).";
    }

    void SaveCustomPreset()
    {
        var name = InputBox.Show(this, "Save preset", "Name for this effect chain:", _unit != null ? _unit.Name : "My voice");
        if (string.IsNullOrWhiteSpace(name)) return;
        var all = CustomPresets;
        all[name.Trim()] = _chain.ToJson();
        CustomPresets = all;
        _s.Save();
        RefreshPresetList();
        if (_set != null) _set.Preset = CustomMark + name.Trim();
        _presetSync = true;
        cbPreset.SelectedItem = CustomMark + name.Trim();
        _presetSync = false;
    }

    void FillChainList(int select = -1)
    {
        _loadingUi = true;
        clbChain.Items.Clear();
        foreach (var e in _chain.Effects) clbChain.Items.Add(e.Type, e.Enabled);
        _loadingUi = false;
        if (clbChain.Items.Count > 0) clbChain.SelectedIndex = Math.Clamp(select < 0 ? 0 : select, 0, clbChain.Items.Count - 1);
        else ShowEffectParams();
        SyncFxToggles();
    }

    void ShowAddEffectMenu(Control anchor)
    {
        var m = new ContextMenuStrip();
        foreach (var (name, make) in EffectChain.Catalog)
        {
            var sample = make();
            var it = m.Items.Add(name, null, (s, e) =>
            {
                int at = clbChain.SelectedIndex >= 0 ? clbChain.SelectedIndex + 1 : _chain.Effects.Count;
                _chain.Effects.Insert(at, make());
                FillChainList(at);
                ChainChanged();
            });
            it.ToolTipText = sample.Description;
        }
        m.ShowItemToolTips = true;
        m.Show(anchor, new Point(0, anchor.Height));
    }

    void RemoveEffect()
    {
        int i = clbChain.SelectedIndex;
        if (i < 0) return;
        _chain.Effects.RemoveAt(i);
        FillChainList(i - 1);
        ChainChanged();
    }

    void MoveEffect(int d)
    {
        int i = clbChain.SelectedIndex, j = i + d;
        if (i < 0 || j < 0 || j >= _chain.Effects.Count) return;
        (_chain.Effects[i], _chain.Effects[j]) = (_chain.Effects[j], _chain.Effects[i]);
        FillChainList(j);
        ChainChanged();
    }

    void ResetEffect()
    {
        int i = clbChain.SelectedIndex;
        if (i < 0) return;
        foreach (var p in _chain.Effects[i].Params) p.Value = p.Default;
        ShowEffectParams();
        ChainChanged();
    }

    void ShowEffectParams()
    {
        pnlParams.SuspendLayout();
        foreach (Control c in pnlParams.Controls) c.Dispose();
        pnlParams.Controls.Clear();
        int i = clbChain.SelectedIndex;
        if (i < 0 || i >= _chain.Effects.Count)
        {
            lblFxDesc.Text = _chain.Effects.Count == 0 ? "No effects: the clean voice is used. Pick a preset or ➕ Add an effect." : "Select an effect in the chain to edit it.";
            pnlParams.ResumeLayout();
            return;
        }
        var fx = _chain.Effects[i];
        lblFxDesc.Text = $"{fx.Type}: {fx.Description}";
        if (fx is AiVoiceEffect ai) pnlParams.Controls.Add(BuildAiPanel(ai));
        foreach (var p in fx.Params)
        {
            var box = new Panel { Width = 205, Height = 52, Margin = new Padding(3) };
            var lbl = new Label { Left = 0, Top = 0, Width = 205, Height = 18, ForeColor = Theme.Text };
            box.Controls.Add(lbl);
            if (p.Choices != null)
            {
                var cb = new ComboBox { Left = 0, Top = 20, Width = 195, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Panel2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
                cb.Items.AddRange(p.Choices);
                cb.SelectedIndex = Math.Clamp((int)Math.Round(p.Value), 0, p.Choices.Length - 1);
                lbl.Text = p.Label;
                cb.SelectedIndexChanged += (s, e) => { p.Value = cb.SelectedIndex; ChainChanged($"{fx.Type}: {p.Label}"); };
                box.Controls.Add(cb);
            }
            else
            {
                var tb = new TrackBar { Left = 0, Top = 18, Width = 200, Height = 30, AutoSize = false, Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None };
                tb.Value = (int)Math.Round((p.Value - p.Min) / (p.Max - p.Min) * 1000);
                void UpdateLabel() => lbl.Text = $"{p.Label}:  {p.Value.ToString("F" + p.Decimals)}{p.Unit}";
                UpdateLabel();
                tb.ValueChanged += (s, e) =>
                {
                    double v = p.Min + (p.Max - p.Min) * tb.Value / 1000.0;
                    double step = Math.Pow(10, -p.Decimals);
                    p.Value = Math.Round(v / step) * step;
                    UpdateLabel();
                    ChainChanged($"{fx.Type}: {p.Label}", "param:" + fx.GetHashCode() + p.Key);
                };
                tb.MouseDoubleClick += (s, e) => { tb.Value = (int)Math.Round((p.Default - p.Min) / (p.Max - p.Min) * 1000); p.Value = p.Default; UpdateLabel(); ChainChanged($"{fx.Type}: reset {p.Label}"); };
                _tt.SetToolTip(tb, "Double-click to reset");
                box.Controls.Add(tb);
            }
            pnlParams.Controls.Add(box);
        }
        pnlParams.ResumeLayout();
    }

    void ChainChanged(string what = "Effect change", string? key = null)
    {
        if (_loadingUi) return;
        var now = _chain.ToJson();
        if (now != _chainSnapshot) { PushUndo(what, key, chain: _chainSnapshot); _chainSnapshot = now; }
        SaveSet();
        SchedulePreview();
        // Recordings changed sound -> previously installed lines need a re-save
        if (_set != null) foreach (var s in _set.Slots) s.InstalledAt = null;
    }

    void SyncFxToggles()
    {
        bool was = _loadingUi;
        _loadingUi = true;
        chkMatch.Checked = _chain.Effects.Any(e => e is MatchOriginalEffect && e.Enabled);
        chkClick.Checked = _chain.Effects.Any(e => e is RadioClickEffect && e.Enabled);
        chkAi.Checked = _chain.Effects.Any(e => e is AiVoiceEffect && e.Enabled);
        _loadingUi = was;
    }

    /// <summary>Turns an effect of type T on (adding it at the end of the chain) or off, for the quick checkboxes.</summary>
    T? ToggleEffect<T>(bool on, string label, bool first = false) where T : Effect, new()
    {
        if (_set == null) { SyncFxToggles(); MessageBox.Show(this, "Pick a unit first."); return null; }
        var m = _chain.Effects.OfType<T>().FirstOrDefault();
        if (on)
        {
            if (m == null) { m = new T(); if (first) _chain.Effects.Insert(0, m); else _chain.Effects.Add(m); }
            m.Enabled = true;
        }
        else if (m != null) m.Enabled = false;
        FillChainList(m != null ? _chain.Effects.IndexOf(m) : -1);
        ChainChanged($"{label} {(on ? "on" : "off")}");
        if (on) chkFx.Checked = true;
        return m;
    }

    void ToggleAiVoice()
    {
        if (_loadingUi) return;
        bool on = chkAi.Checked;
        var m = ToggleEffect<AiVoiceEffect>(on, "AI voice", first: true);
        if (m == null || !on) return;
        _tabs.SelectedIndex = Math.Min(_tabs.TabCount - 1, FxTabIndex());
        lblStatus.Text = string.IsNullOrEmpty(m.ModelId)
            ? "AI voice on - now pick a voice in the AI voice panel (VCClient must be running)."
            : $"AI voice on: {m.ModelName}.";
    }

    int FxTabIndex()
    {
        for (int i = 0; i < _tabs.TabCount; i++) if (_tabs.TabPages[i].Text.Contains("Voice FX")) return i;
        return 0;
    }

    void ToggleRadioClick()
    {
        if (_loadingUi) return;
        bool on = chkClick.Checked;
        if (ToggleEffect<RadioClickEffect>(on, "Radio click") != null && on)
            lblStatus.Text = "Radio click on: a soft press-to-talk click before and after each line. Change style / loudness / gap on the 🎛 Voice FX tab ('Copy from original' reuses the game's own click).";
    }

    void ToggleMatchOriginal()
    {
        if (_loadingUi) return;
        bool on = chkMatch.Checked;
        if (ToggleEffect<MatchOriginalEffect>(on, "Similar to original") == null) return;
        if (on)
        {
            lblStatus.Text = GetOriginal(_slot) == null
                ? "Similar to original is on - but this line has no original game sound, so it stays unchanged. Other lines will be matched."
                : "Similar to original is on: tone, band, compression and loudness now follow the original (pitch and length are optional). Tweak it on the 🎛 Voice FX tab." + (chkNormalize.Checked ? " (Tip: untick 'Normalize every line' on the Save tab to keep the original's loudness.)" : "");
        }
    }
}
