using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Startup, game loading, unit browser and the voice-line list.</summary>
public partial class MainForm
{
    GameMod? _game;
    Workspace? _ws;
    UnitInfo? _unit;
    UnitVoiceSet? _set;
    VoiceSlot? _slot;
    bool _loadingUi;

    readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 33 };

    void OnStartup()
    {
        _loadingUi = true;
        _rightSplit.SplitterDistance = Math.Max(200, _rightSplit.Height * 34 / 100);
        foreach (var d in Devices.Inputs()) cbIn.Items.Add(d);
        foreach (var d in Devices.Outputs()) cbOut.Items.Add(d);
        cbIn.DisplayMember = cbOut.DisplayMember = "Name";
        cbIn.SelectedIndex = Math.Max(0, cbIn.Items.Cast<AudioDevice>().ToList().FindIndex(d => d.Id == _s.InputDevice));
        cbOut.SelectedIndex = Math.Max(0, cbOut.Items.Cast<AudioDevice>().ToList().FindIndex(d => d.Id == _s.OutputDevice));
        tbGain.Value = (int)Math.Clamp(_s.InputGain * 100, tbGain.Minimum, tbGain.Maximum);
        chkCountdown.Checked = _s.Countdown; chkAutoStop.Checked = _s.AutoStop; chkAutoTrim.Checked = _s.AutoTrim;
        chkAutoDenoise.Checked = _s.AutoDenoise; chkAdvance.Checked = _s.AutoAdvance;
        AiVoiceEffect.ServerUrl = string.IsNullOrWhiteSpace(_s.VcUrl) ? "http://127.0.0.1:18888" : _s.VcUrl.Trim();
        AiVoiceEffect.Token = _s.VcToken;
        AiVoiceEffect.DefaultModelId = _s.VcModelId; AiVoiceEffect.DefaultModelName = _s.VcModelName;
        rbDblMine.Checked = _s.DoubleClickPlaysMine; rbDblOrig.Checked = !_s.DoubleClickPlaysMine;
        cbMaxLen.SelectedIndex = Math.Max(0, Array.IndexOf(new double[] { 0, 2, 3, 5, 8, 15, 30, 60 }, _s.MaxRecordSec));
        nudSilence.Value = (decimal)Math.Clamp(_s.AutoStopSilence, 0.3, 5);
        rbExport.Checked = _s.InstallMode == 0; rbLoose.Checked = _s.InstallMode == 1; rbMix.Checked = _s.InstallMode == 2;
        txtExport.Text = _s.ExportDir;
        chkIni.Checked = _s.UpdateIni; chkNormalize.Checked = _s.Normalize;
        cbRate.SelectedIndex = _s.OutputRate == 44100 ? 1 : _s.OutputRate == 11025 ? 2 : 0;
        tbNoiseRed.Value = (int)Math.Clamp(_s.NoiseReduction, tbNoiseRed.Minimum, tbNoiseRed.Maximum);
        tbNoiseSens.Value = (int)Math.Clamp(_s.NoiseSensitivity, tbNoiseSens.Minimum, tbNoiseSens.Maximum);
        UpdateNoiseLabels();
        RefreshPresetList();
        _loadingUi = false;
        _uiTimer.Start();
        Log("TS Voice Forge ready. Load your game or mod folder to begin (📂 top left).");

        if (_s.LastGameDir.Length > 0 && Directory.Exists(_s.LastGameDir)) LoadGame(_s.LastGameDir);
        else ShowWelcome();
    }

    void OnClosingApp()
    {
        SaveCurrentClip();
        SaveSet();
        _rec.Dispose(); _player.Dispose();
        _s.InputDevice = (cbIn.SelectedItem as AudioDevice)?.Id ?? "";
        _s.OutputDevice = (cbOut.SelectedItem as AudioDevice)?.Id ?? "";
        _s.InputGain = tbGain.Value / 100f;
        _s.Countdown = chkCountdown.Checked; _s.AutoStop = chkAutoStop.Checked; _s.AutoTrim = chkAutoTrim.Checked;
        _s.AutoDenoise = chkAutoDenoise.Checked; _s.AutoAdvance = chkAdvance.Checked;
        _s.InstallMode = rbExport.Checked ? 0 : rbLoose.Checked ? 1 : 2;
        _s.ExportDir = txtExport.Text;
        if (_game != null) _s.MixPathPerGame[_game.GameDir] = cbMix.Text;
        _s.UpdateIni = chkIni.Checked; _s.Normalize = chkNormalize.Checked;
        _s.OutputRate = cbRate.SelectedIndex == 1 ? 44100 : cbRate.SelectedIndex == 2 ? 11025 : 22050;
        _s.NoiseReduction = tbNoiseRed.Value; _s.NoiseSensitivity = tbNoiseSens.Value;
        _s.Save();
    }

    void WireEvents()
    {
        txtSearch.TextChanged += (s, e) => FillUnitList();
        cbFilter.SelectedIndexChanged += (s, e) => FillUnitList();
        chkVoiced.CheckedChanged += (s, e) => FillUnitList();
        lvUnits.SelectedIndexChanged += (s, e) =>
        {
            if (lvUnits.SelectedItems.Count == 1 && lvUnits.SelectedItems[0].Tag is UnitInfo u && u != _unit) SelectUnit(u);
        };
        lvLines.SelectedIndexChanged += (s, e) =>
        {
            if (lvLines.SelectedItems.Count == 1 && lvLines.SelectedItems[0].Tag is VoiceSlot v && v != _slot) SelectSlot(v);
        };
        lvLines.DoubleClick += (s, e) => PlayFromList();
        lvLines.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { PlayFromList(); e.Handled = true; } };
        rbDblMine.CheckedChanged += (s, e) => { if (!_loadingUi) { _s.DoubleClickPlaysMine = rbDblMine.Checked; _s.Save(); } };
        chkMatch.CheckedChanged += (s, e) => ToggleMatchOriginal();
        chkClick.CheckedChanged += (s, e) => ToggleRadioClick();
        chkAi.CheckedChanged += (s, e) => ToggleAiVoice();
        tbVolume.Scroll += (s, e) => { if (!_loadingVolume) SetVolume(tbVolume.Value / 2.0, true); };
        tbVolume.MouseDoubleClick += (s, e) => SetVolume(0, true);
        wave.MarkersChanging += () => PushUndo("Move flag");
        cbMaxLen.SelectedIndexChanged += (s, e) => { if (!_loadingUi) { _s.MaxRecordSec = new double[] { 0, 2, 3, 5, 8, 15, 30, 60 }[Math.Max(0, cbMaxLen.SelectedIndex)]; } };
        nudSilence.ValueChanged += (s, e) => { if (!_loadingUi) _s.AutoStopSilence = (double)nudSilence.Value; };
        txtPrefix.Leave += (s, e) => { if (_set != null) { _set.Prefix = CleanPrefix(txtPrefix.Text); txtPrefix.Text = _set.Prefix; SaveSet(); } };
        tbGain.ValueChanged += (s, e) => { _rec.InputGain = tbGain.Value / 100f; UpdateGainLabel(); };
        tbGain.MouseDoubleClick += (s, e) => tbGain.Value = 100;
        chkFx.CheckedChanged += (s, e) => { wave.SetGhost(chkFx.Checked ? _processed : null); };
        cbPreset.SelectedIndexChanged += (s, e) =>
        {
            lblPresetDesc.Text = PresetDescription(cbPreset.Text);
            if (!_loadingUi && !_presetSync && _set != null && cbPreset.Text != _set.Preset) ApplyPreset();
        };
        clbChain.SelectedIndexChanged += (s, e) => ShowEffectParams();
        clbChain.ItemCheck += (s, e) =>
        {
            if (_loadingUi || e.Index < 0 || e.Index >= _chain.Effects.Count) return;
            var fx = _chain.Effects[e.Index];
            fx.Enabled = e.NewValue == CheckState.Checked;
            ChainChanged($"{fx.Type} {(fx.Enabled ? "on" : "off")}");
            BeginInvoke(new Action(SyncFxToggles));
        };
        tbNoiseRed.ValueChanged += (s, e) => UpdateNoiseLabels();
        tbNoiseSens.ValueChanged += (s, e) => UpdateNoiseLabels();
        wave.DragEnter += (s, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        wave.DragDrop += (s, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) ImportAudioFile(files[0]);
        };
        rbMix.CheckedChanged += (s, e) => UpdateInstallUi();
        rbLoose.CheckedChanged += (s, e) => UpdateInstallUi();
        rbExport.CheckedChanged += (s, e) => UpdateInstallUi();
        _uiTimer.Tick += (s, e) => UiTick();
        _rec.InputGain = tbGain.Value / 100f;
        UpdateGainLabel();
    }

    void ShowWelcome()
    {
        lblUnitName.Text = "Welcome!  Step 1: 📂 Load game / mod";
        lblUnitInfo.Text = "Pick the folder of your TS / Firestorm / RA2 / YR game or mod. All units load with their cameos, ready to record.";
    }

    // ------------------------------------------------------------ game

    void PickGame()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Select your Tiberian Sun / Firestorm / Red Alert 2 / Yuri's Revenge game or mod folder",
            UseDescriptionForTitle = true,
            InitialDirectory = _s.LastGameDir
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var dir = dlg.SelectedPath;
        if (!GameMod.LooksLikeGameDir(dir) &&
            MessageBox.Show(this, "This folder has no tibsun.mix / ra2.mix / game exe. Load it anyway?", "Load game", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        LoadGame(dir);
    }

    void ShowRecent(Control anchor)
    {
        var m = new ContextMenuStrip();
        foreach (var r in _s.RecentGames.Where(Directory.Exists)) m.Items.Add(r, null, (s, e) => LoadGame(r));
        if (m.Items.Count == 0) m.Items.Add("(no recent games)").Enabled = false;
        m.Show(anchor, new Point(0, anchor.Height));
    }

    void LoadGame(string dir)
    {
        SaveCurrentClip(); SaveSet();
        Cursor = Cursors.WaitCursor;
        try
        {
            var g = new GameMod();
            g.Load(dir, s => { lblStatus.Text = s; lblStatus.Refresh(); });
            _game = g; _origCache.Clear();
            _ws = new Workspace(g.ModName);
            _unit = null; _set = null; _slot = null;
            _s.LastGameDir = dir;
            _s.RecentGames.Remove(dir); _s.RecentGames.Insert(0, dir);
            if (_s.RecentGames.Count > 10) _s.RecentGames.RemoveRange(10, _s.RecentGames.Count - 10);
            lblGame.Text = $"{g.KindLabel}  ·  {g.ModName}  ·  {g.Units.Count} units";
            _tt.SetToolTip(lblGame, dir);
            rbLoose.Enabled = !g.IsRA2;
            if (g.IsRA2 && rbLoose.Checked) rbMix.Checked = true;
            rbMix.Text = g.IsRA2 ? "Add into an audio.bag / audio.idx pair (pick the .idx)" : "Add into a MIX file (recommended - e.g. your ecache##.mix / expand##.mix)";
            rbExport.Text = g.IsRA2 ? "Only export WAV files + INI lines to a folder" : "Only export .aud files + INI lines to a folder (install them yourself)";
            FillMixChoices();
            if (string.IsNullOrWhiteSpace(txtExport.Text)) txtExport.Text = _ws.ExportDir;
            FillUnitList();
            lvLines.Items.Clear();
            lblUnitName.Text = "Pick a unit on the left";
            lblUnitInfo.Text = $"{g.Units.Count(u => u.Kind == UnitKind.Infantry)} infantry loaded. Recordings are kept in {_ws.Root}";
            picUnit.Image = null;
            Log($"Loaded {g.KindLabel} from {dir}");
            Log($"  rules: {string.Join(", ", g.RulesFiles.Select(f => f.Name + (f.LoosePath != null ? "" : " (inside MIX)")))};  sounds: {g.SoundIni?.Name ?? "none"};  {g.Files.Mixes.Count} MIX files");
            foreach (var w in g.Warnings.Take(8)) Log("  note: " + w);
            lblStatus.Text = $"Loaded {g.Units.Count} units.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not load this game folder:\n\n" + ex.Message, "Load game", MessageBoxButtons.OK, MessageBoxIcon.Error);
            lblStatus.Text = "Load failed.";
        }
        finally { Cursor = Cursors.Default; }
    }

    void FillMixChoices()
    {
        cbMix.Items.Clear();
        if (_game == null) return;
        if (_game.IsRA2)
        {
            foreach (var f in Directory.GetFiles(_game.GameDir, "*.idx", SearchOption.AllDirectories).Take(30)) cbMix.Items.Add(f);
            cbMix.Items.Add(Path.Combine(_game.GameDir, "audiomd.idx"));
        }
        else
        {
            var mixes = Directory.GetFiles(_game.GameDir, "*.mix", SearchOption.TopDirectoryOnly)
                .Concat(Directory.Exists(Path.Combine(_game.GameDir, "MIX")) ? Directory.GetFiles(Path.Combine(_game.GameDir, "MIX"), "*.mix") : Array.Empty<string>())
                .Where(p => { var n = Path.GetFileName(p).ToLowerInvariant(); return n.StartsWith("ecache") || n.StartsWith("expand") || n.StartsWith("elocal"); })
                .OrderByDescending(p => p).ToList();
            foreach (var m in mixes) cbMix.Items.Add(m);
            var newMix = Path.Combine(Directory.Exists(Path.Combine(_game.GameDir, "MIX")) && mixes.Any(m => m.Contains(Path.DirectorySeparatorChar + "MIX" + Path.DirectorySeparatorChar))
                ? Path.Combine(_game.GameDir, "MIX") : _game.GameDir, "ecache99.mix");
            if (!mixes.Contains(newMix, StringComparer.OrdinalIgnoreCase)) cbMix.Items.Add(newMix);
        }
        if (_s.MixPathPerGame.TryGetValue(_game.GameDir, out var saved) && saved.Length > 0) cbMix.Text = saved;
        else if (cbMix.Items.Count > 0) cbMix.SelectedIndex = 0;
    }

    void UpdateInstallUi()
    {
        cbMix.Enabled = rbMix.Checked;
        txtExport.Enabled = rbExport.Checked;
    }

    void FillUnitList()
    {
        lvUnits.BeginUpdate();
        lvUnits.Items.Clear();
        _imgUnits.Images.Clear();
        if (_game != null)
        {
            string q = txtSearch.Text.Trim();
            int filter = cbFilter.SelectedIndex;
            var blank = new Bitmap(64, 48);
            using (var g = Graphics.FromImage(blank)) { g.Clear(Color.FromArgb(30, 34, 30)); g.DrawString("?", Theme.Title, Brushes.Gray, 24, 12); }
            _imgUnits.Images.Add("_blank", blank);
            foreach (var u in _game.Units)
            {
                if (filter == 0 && u.Kind != UnitKind.Infantry) continue;
                if (filter == 1 && u.Kind != UnitKind.Vehicle) continue;
                if (filter == 2 && u.Kind != UnitKind.Aircraft) continue;
                if (q.Length > 0 && !u.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && !u.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                int voices = _game.Categories.Sum(c => _game.ResolveVoice(u, c.Key).Count);
                if (chkVoiced.Checked && voices == 0) continue;
                string key = "_blank";
                if (u.Cameo != null) { key = u.Id; if (!_imgUnits.Images.ContainsKey(key)) _imgUnits.Images.Add(key, u.Cameo); }
                int recorded = _ws != null && Directory.Exists(_ws.UnitDir(u.Id)) ? Directory.GetFiles(_ws.UnitDir(u.Id), "*.wav").Length : 0;
                var it = new ListViewItem(u.Name) { ImageKey = key, Tag = u };
                it.SubItems.Add($"{u.Id} · {voices} voice line{(voices == 1 ? "" : "s")}" + (recorded > 0 ? $" · 🎙 {recorded} recorded" : ""));
                if (recorded > 0) it.ForeColor = Theme.Accent;
                lvUnits.Items.Add(it);
                if (u == _unit) it.Selected = true;
            }
        }
        lvUnits.EndUpdate();
    }

    // ------------------------------------------------------------ unit / voice set

    void SelectUnit(UnitInfo u)
    {
        if (_game == null || _ws == null) return;
        StopAll();
        SaveCurrentClip(); SaveSet();
        _unit = u;
        _set = _ws.LoadSet(u.Id) ?? BuildSetFromRules(u);
        if (string.IsNullOrEmpty(_set.Prefix)) _set.Prefix = DefaultPrefix(u.Id);
        txtPrefix.Text = _set.Prefix;
        picUnit.Image = u.Cameo;
        lblUnitName.Text = $"{u.Name}  ({u.Id})";
        int shared = _set.Slots.Count(s => !s.IsNew);
        lblUnitInfo.Text = $"{u.Kind}" + (shared > 0 ? $" · {shared} line(s) use existing game sounds - re-recording them changes every unit that shares them (use ✨ Make own voice set to avoid that)." : " · all lines are this unit's own.");
        LoadChainForUnit();
        FillLines();
        _slot = null;
        var first = _set.Slots.FirstOrDefault(s => !_ws.HasTake(u.Id, s.Name)) ?? _set.Slots.FirstOrDefault();
        if (first != null) SelectSlotInList(first);
        else ClearClip();
    }

    UnitVoiceSet BuildSetFromRules(UnitInfo u)
    {
        var set = new UnitVoiceSet { UnitId = u.Id, Prefix = DefaultPrefix(u.Id) };
        foreach (var cat in _game!.Categories)
            foreach (var name in _game.ResolveVoice(u, cat.Key))
                if (!set.Slots.Any(s => s.Category == cat.Key && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    set.Slots.Add(new VoiceSlot { Category = cat.Key, Name = name, IsNew = false });
        set.Preset = u.Kind == UnitKind.Infantry ? "Field radio (C&C infantry)" : "Helmet comms";
        set.ChainJson = EffectChain.FromPreset(set.Preset).ToJson();
        return set;
    }

    void ResetSetFromRules()
    {
        if (_unit == null || _game == null) return;
        if (MessageBox.Show(this, "Rebuild this unit's line list from the rules INI? Recordings on disk are kept.", "Reset", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var chain = _set?.ChainJson;
        _set = BuildSetFromRules(_unit);
        if (chain != null) _set.ChainJson = chain;
        SaveSet();
        FillLines();
    }

    static string DefaultPrefix(string id)
    {
        var p = new string(id.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return p.Length > 4 ? p[..4] : p.Length == 0 ? "VX" : p;
    }

    static string CleanPrefix(string s)
    {
        var p = new string(s.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        return p.Length == 0 ? "VX" : p;
    }

    static readonly Dictionary<string, string> CatCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VoiceSelect"] = "SL", ["VoiceMove"] = "MV", ["VoiceAttack"] = "AT", ["VoiceFeedback"] = "FB", ["VoiceDie"] = "DI",
        ["VoiceSpecialAttack"] = "SP", ["VoiceEnter"] = "EN", ["VoiceCapture"] = "CP", ["VoiceDeploy"] = "DP", ["DieSound"] = "DS",
        ["VoiceUndeploy"] = "UD", ["VoiceCrashing"] = "CR"
    };

    string NextName(string category) => NextName(category, _set!, null);

    /// <summary>A free new sound name for a line of <paramref name="set"/> (also avoiding <paramref name="taken"/>).</summary>
    string NextName(string category, UnitVoiceSet set, ISet<string>? taken)
    {
        string prefix = CleanPrefix(set.Prefix);
        int maxLen = _game!.IsRA2 ? 15 : 8;
        string code = CatCode.TryGetValue(category, out var c) ? c : "VX";
        for (int n = 1; n < 1000; n++)
        {
            string num = n.ToString();
            string p = prefix;
            if (p.Length + code.Length + num.Length > maxLen) p = p[..Math.Max(1, maxLen - code.Length - num.Length)];
            string name = p + code + num;
            if (_game.IsRA2) name = name.ToLowerInvariant();
            bool used = set.Slots.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                         || (taken?.Contains(name) ?? false)
                         || _game.KnownSounds.Contains(name)
                         || (_game.IsRA2 ? false : _game.Files.Exists(name + ".aud"));
            if (!used) return name;
        }
        return prefix + code + Guid.NewGuid().ToString("N")[..2];
    }

    void MakeUnique()
    {
        if (_set == null || _unit == null || _ws == null) return;
        var shared = _set.Slots.Where(s => !s.IsNew).ToList();
        if (shared.Count == 0) { MessageBox.Show(this, "All lines of this unit already have their own sound names.", "Own voice set"); return; }
        if (MessageBox.Show(this, $"Give {shared.Count} line(s) new sound names starting with '{_set.Prefix}'?\n\nThe game's original sounds stay untouched; when you save with 'Update the INIs' on, this unit's Voice keys will point to your new sounds.",
                "Make own voice set", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        SaveCurrentClip();
        MakeUniqueCore(shared);
        SaveSet();
        FillLines();
        if (_slot != null) SelectSlotInList(_slot);
        Log($"{_unit.Id}: {shared.Count} lines renamed to a new voice set ({_set.Prefix}...).");
    }

    void MakeUniqueCore(List<VoiceSlot> shared)
    {
        var taken = WorkspaceSoundNames(_unit!.Id);
        var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in shared)
        {
            string old = s.Name;
            s.Name = NextName(s.Category, _set!, taken);
            taken.Add(s.Name);
            s.ReplacesName ??= old;
            s.IsNew = true;
            var oldTake = _ws!.TakePath(_unit.Id, old);
            // copy, not move: the same game sound can be in two lines (e.g. Select and Feedback)
            if (File.Exists(oldTake) && !File.Exists(_ws.TakePath(_unit.Id, s.Name))) { File.Copy(oldTake, _ws.TakePath(_unit.Id, s.Name)); moved.Add(old); }
        }
        foreach (var old in moved)
            if (!_set!.Slots.Any(x => x.Name.Equals(old, StringComparison.OrdinalIgnoreCase))) try { File.Delete(_ws!.TakePath(_unit.Id, old)); } catch { }
    }

    void UpdateGainLabel()
    {
        double db = 20 * Math.Log10(tbGain.Value / 100.0);
        lblGain.Text = $"{tbGain.Value}%  ({(db >= 0 ? "+" : "")}{db:0.#} dB)";
        lblGain.ForeColor = tbGain.Value == 100 ? Theme.Text : Theme.Gold;
    }

    void FillLines()
    {
        lvLines.BeginUpdate();
        lvLines.Items.Clear();
        if (_set != null && _game != null && _unit != null)
        {
            var cats = _game.Categories.ToList();
            foreach (var key in _set.Slots.Select(s => s.Category).Distinct())
                if (!cats.Any(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    cats.Add(new VoiceCategory(key, key, "", Array.Empty<string>()));
            foreach (var cat in cats)
            {
                var slots = _set.Slots.Where(s => s.Category.Equals(cat.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                bool core = Array.IndexOf(_game.Categories, cat) is >= 0 and < 5;
                if (slots.Count == 0 && !core) continue;
                // category header row (own colours: the system group headers were dark blue on dark green)
                var head = new ListViewItem($"▸ {cat.Label}") { Tag = cat, ForeColor = Theme.Gold, BackColor = Color.FromArgb(44, 56, 44), Font = Theme.UiBold, UseItemStyleForSubItems = true };
                head.SubItems.Add($"({cat.Key})"); head.SubItems.Add(""); head.SubItems.Add(cat.When);
                lvLines.Items.Add(head);
                foreach (var s in slots)
                {
                    var it = new ListViewItem("    " + s.Name) { Tag = s };
                    it.SubItems.Add(StatusText(s, out var col));
                    it.SubItems.Add(LengthText(s));
                    it.SubItems.Add(ScriptText(s));
                    it.ForeColor = col;
                    lvLines.Items.Add(it);
                    if (s == _slot) it.Selected = true;
                }
                if (slots.Count == 0)
                {
                    var it = new ListViewItem("    (none - click ➕ Add line)") { ForeColor = Theme.Dim, Tag = cat };
                    it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add(cat.Examples.FirstOrDefault() ?? "");
                    lvLines.Items.Add(it);
                }
            }
        }
        lvLines.EndUpdate();
    }

    /// <summary>The 'Say something like...' text: the user's own, else an example for the category.</summary>
    string ScriptText(VoiceSlot s)
    {
        if (!string.IsNullOrWhiteSpace(s.Script)) return s.Script!;
        var cat = _game?.Categories.FirstOrDefault(c => c.Key.Equals(s.Category, StringComparison.OrdinalIgnoreCase));
        if (cat == null || cat.Examples.Length == 0 || _set == null) return "";
        int idx = Math.Max(0, _set.Slots.Where(x => x.Category == s.Category).ToList().IndexOf(s));
        return cat.Examples[idx % cat.Examples.Length];
    }

    void EditScript()
    {
        if (_slot == null || _set == null) { MessageBox.Show(this, "Select a voice line first."); return; }
        var t = InputBox.Show(this, "What to say", $"Text / direction for {_slot.Name} (shown in 'Say something like...').\nLeave empty to get the example back.", ScriptText(_slot));
        if (t == null) return;
        _slot.Script = string.IsNullOrWhiteSpace(t) ? null : t.Trim();
        SaveSet();
        RefreshSlotRow(_slot);
        SelectSlot(_slot, force: true);
    }

    string StatusText(VoiceSlot s, out Color col)
    {
        bool take = _ws!.HasTake(_unit!.Id, s.Name);
        if (take && s.InstalledAt != null && File.GetLastWriteTime(_ws.TakePath(_unit.Id, s.Name)) <= s.InstalledAt)
        { col = Color.FromArgb(120, 200, 255); return "✓ Recorded & installed" + (s.IsNew ? " (new)" : ""); }
        string ai = s.AiVoice != null ? $"  🎭 {s.AiVoice}" : "";
        if (take && s.InstalledAt != null && ai.Length > 0 && File.GetLastWriteTime(_ws.TakePath(_unit.Id, s.Name)) <= s.InstalledAt) { col = Color.FromArgb(120, 200, 255); return "✓ Installed" + ai; }
        if (take) { col = Theme.Accent; return (ai.Length > 0 ? "🎙 Recorded" + ai : "🎙 Recorded - not saved to game") + (s.IsNew ? " (new)" : ""); }
        if (s.IsNew) { col = Theme.Gold; return "✚ New - needs recording"; }
        bool inGame = _game!.SoundExistsInGame(s.Name);
        col = inGame ? Theme.Text : Theme.Red;
        return inGame ? "Original game sound" : "⚠ Missing in game";
    }

    string LengthText(VoiceSlot s)
    {
        var p = _ws!.TakePath(_unit!.Id, s.Name);
        if (!File.Exists(p)) return "";
        try { using var r = new NAudio.Wave.WaveFileReader(p); return $"{r.TotalTime.TotalSeconds:0.00}s"; } catch { return ""; }
    }

    void RefreshSlotRow(VoiceSlot s)
    {
        foreach (ListViewItem it in lvLines.Items)
            if (it.Tag == s)
            {
                it.Text = "    " + s.Name;
                it.SubItems[3].Text = ScriptText(s);
                it.SubItems[1].Text = StatusText(s, out var col);
                it.SubItems[2].Text = LengthText(s);
                it.ForeColor = col;
            }
    }

    void SelectSlotInList(VoiceSlot s)
    {
        foreach (ListViewItem it in lvLines.Items)
            if (it.Tag == s) { it.Selected = true; it.Focused = true; it.EnsureVisible(); SelectSlot(s); return; }
    }

    VoiceCategory? SelectedCategory()
    {
        if (lvLines.SelectedItems.Count == 1)
        {
            var it = lvLines.SelectedItems[0];
            if (it.Tag is VoiceCategory c) return c;
        }
        if (_slot != null) return _game?.Categories.FirstOrDefault(c => c.Key == _slot.Category);
        return _game?.Categories[0];
    }

    void AddLine()
    {
        if (_set == null || _game == null) return;
        var cat = SelectedCategory() ?? _game.Categories[0];
        var m = new ContextMenuStrip();
        foreach (var c in _game.Categories)
        {
            var item = m.Items.Add($"{c.Label}  ({c.Key})", null, (s, e) => DoAddLine(c.Key));
            if (c == cat) item.Font = new Font(item.Font, FontStyle.Bold);
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Other INI key...", null, (s, e) =>
        {
            var k = InputBox.Show(this, "Voice key", "INI key of the unit to fill (e.g. VoiceSpecialAttack):", "");
            if (!string.IsNullOrWhiteSpace(k)) DoAddLine(k.Trim());
        });
        m.Show(Cursor.Position);
    }

    void DoAddLine(string key)
    {
        var s = new VoiceSlot { Category = key, Name = NextName(key), IsNew = true };
        int idx = _set!.Slots.FindLastIndex(x => x.Category == key);
        _set.Slots.Insert(idx < 0 ? _set.Slots.Count : idx + 1, s);
        SaveSet();
        FillLines();
        SelectSlotInList(s);
    }

    void RemoveLine()
    {
        if (_set == null || _slot == null) return;
        var s = _slot;
        if (MessageBox.Show(this, $"Remove '{s.Name}' from {_unit!.Id}'s {s.Category} list?\n(The recording stays in the work folder.)", "Remove line", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        SaveCurrentClip();
        _set.Slots.Remove(s);
        _slot = null;
        ClearClip();
        SaveSet();
        FillLines();
    }

    void RenameLine()
    {
        if (_set == null || _slot == null || _game == null || _ws == null || _unit == null) return;
        int max = _game.IsRA2 ? 15 : 8;
        var name = InputBox.Show(this, "Rename sound", $"New sound name (letters, digits, - and _, max {max} characters):", _slot.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = new string(name.Trim().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (name.Length == 0 || name.Length > max) { MessageBox.Show(this, $"Use 1-{max} letters/digits."); return; }
        if (_game.IsRA2) name = name.ToLowerInvariant(); else name = name.ToUpperInvariant();
        if (_set.Slots.Any(s => s != _slot && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { MessageBox.Show(this, "That name is already used by another line of this unit."); return; }
        bool exists = _game.KnownSounds.Contains(name) || _game.SoundExistsInGame(name);
        if (exists && MessageBox.Show(this, $"'{name}' already exists in the game. Recording it will REPLACE that sound for every unit using it. Continue?", "Rename", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        SaveCurrentClip();
        var oldTake = _ws.TakePath(_unit.Id, _slot.Name);
        if (File.Exists(oldTake) && !File.Exists(_ws.TakePath(_unit.Id, name))) File.Move(oldTake, _ws.TakePath(_unit.Id, name));
        if (!_slot.IsNew) _slot.ReplacesName ??= _slot.Name;
        _slot.Name = name;
        _slot.IsNew = !exists;
        SaveSet();
        RefreshSlotRow(_slot);
        SelectSlot(_slot, force: true);
    }

    void SaveSet()
    {
        if (_set == null || _ws == null) return;
        _set.ChainJson = _chain.ToJson();
        try { _ws.SaveSet(_set); } catch (Exception ex) { Log("Could not save voice set: " + ex.Message); }
    }
}

/// <summary>Tiny text prompt.</summary>
public static class InputBox
{
    public static string? Show(IWin32Window owner, string title, string prompt, string value)
    {
        using var f = new Form { Text = title, Width = 460, Height = 170, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, BackColor = Theme.Panel, ForeColor = Theme.Text };
        var l = new Label { Text = prompt, Left = 12, Top = 12, Width = 420, Height = 34 };
        var t = new TextBox { Text = value, Left = 12, Top = 50, Width = 420, BackColor = Theme.Panel2, ForeColor = Theme.Text };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 270, Top = 84, Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 357, Top = 84, Width = 75 };
        f.Controls.AddRange(new Control[] { l, t, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? t.Text : null;
    }
}
