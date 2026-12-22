using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Main window: layout. Behaviour lives in MainForm.*.cs.</summary>
public partial class MainForm : Form
{
    readonly AppSettings _s = AppSettings.Load();
    readonly ToolTip _tt = new() { AutoPopDelay = 15000, InitialDelay = 400 };

    // toolbar
    ComboBox cbIn = null!, cbOut = null!;
    Label lblGame = null!;
    TrackBar tbGain = null!;
    Label lblGain = null!;
    // unit browser
    TextBox txtSearch = null!;
    ComboBox cbFilter = null!;
    CheckBox chkVoiced = null!;
    ListView lvUnits = null!;
    readonly ImageList _imgUnits = new() { ImageSize = new Size(64, 48), ColorDepth = ColorDepth.Depth32Bit };
    // voice lines
    PictureBox picUnit = null!;
    Label lblUnitName = null!, lblUnitInfo = null!;
    TextBox txtPrefix = null!;
    ListView lvLines = null!;
    // studio
    WaveformView wave = null!;
    LevelMeter meter = null!;
    Button btnRec = null!, btnPlay = null!, btnMonitor = null!;
    CheckBox chkFx = null!, chkCountdown = null!, chkAutoStop = null!, chkAutoTrim = null!, chkAutoDenoise = null!, chkAdvance = null!;
    Label lblSlot = null!, lblHint = null!, lblStatus = null!;
    ComboBox cbTakes = null!;
    CheckBox chkMatch = null!, chkClick = null!, chkAi = null!;
    ComboBox cbMaxLen = null!;
    NumericUpDown nudSilence = null!;
    RadioButton rbDblOrig = null!, rbDblMine = null!;
    TrackBar tbVolume = null!;
    Label lblVolume = null!;
    // clean tab
    TrackBar tbNoiseRed = null!, tbNoiseSens = null!;
    Label lblNoiseRed = null!, lblNoiseSens = null!, lblProfile = null!;
    // fx tab
    ComboBox cbPreset = null!;
    Label lblPresetDesc = null!, lblFxDesc = null!;
    CheckedListBox clbChain = null!;
    FlowLayoutPanel pnlParams = null!;
    // save tab
    RadioButton rbExport = null!, rbLoose = null!, rbMix = null!;
    TextBox txtExport = null!;
    ComboBox cbMix = null!;
    CheckBox chkIni = null!, chkNormalize = null!;
    ComboBox cbRate = null!;
    RichTextBox rtbLog = null!;

    public MainForm()
    {
        Text = "TS Voice Forge - record infantry voices for Tiberian Sun / Red Alert 2";
        Width = 1500; Height = 950; MinimumSize = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = Theme.Ui;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildLayout();
        Theme.Style(this);
        WireEvents();
        Load += (s, e) => OnStartup();
        FormClosing += (s, e) => OnClosingApp();
    }

    void BuildLayout()
    {
        // ------------------------------------------------ top bar
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6, 5, 6, 0), BackColor = Theme.Panel, WrapContents = false };
        top.Controls.Add(Theme.Btn("📂  Load game / mod...", (s, e) => PickGame(), 0, "Pick the folder of your Tiberian Sun / Firestorm / RA2 / YR game or mod (the one with the game exe and MIX files).", _tt));
        var recent = Theme.Btn("▾", null, 26, "Recent games", _tt);
        recent.Click += (s, e) => ShowRecent(recent);
        top.Controls.Add(recent);
        var sess = Theme.Btn("🗂 Session ▾", null, 0, "Save the whole session (all units' lines, effects and recordings) to one file, or load one - e.g. to continue on another PC or share with a friend.", _tt);
        sess.Click += (s, e) => ShowSessionMenu(sess);
        top.Controls.Add(sess);
        top.Controls.Add(Theme.Btn("⇄ Copy from other mod", (s, e) => OpenCopyFromMod(), 0, "Copy a unit's voices from another mod or game (or between units of this mod): pick the unit there, pick your unit here, one click.", _tt));
        lblGame = Theme.Lbl("No game loaded", true, Theme.Gold);
        lblGame.MinimumSize = new Size(250, 0);
        top.Controls.Add(lblGame);
        top.Controls.Add(Theme.Lbl("🎤 In:"));
        cbIn = new ComboBox { Width = 190, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 6, 2, 2) };
        top.Controls.Add(cbIn);
        top.Controls.Add(Theme.Lbl("Gain:"));
        tbGain = new TrackBar { Minimum = 10, Maximum = 400, Value = 100, TickStyle = TickStyle.None, Width = 110, Height = 26, AutoSize = false, Margin = new Padding(0, 6, 0, 0) };
        _tt.SetToolTip(tbGain, "Input gain (software). Keep peaks out of the red; aim for around -6 dB. Double-click to reset to 100%.");
        top.Controls.Add(tbGain);
        lblGain = new Label { AutoSize = false, Width = 92, Height = 20, ForeColor = Theme.Text, Margin = new Padding(0, 9, 4, 0), Text = "100%" };
        _tt.SetToolTip(lblGain, "Input gain. Double-click the slider to reset to 100%.");
        top.Controls.Add(lblGain);
        top.Controls.Add(Theme.Lbl("🔊 Out:"));
        cbOut = new ComboBox { Width = 190, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 6, 2, 2) };
        top.Controls.Add(cbOut);
        top.Controls.Add(Theme.Btn("❓ Help", (s, e) => ShowHelp()));

        // ------------------------------------------------ main split: units | right
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, BackColor = Theme.Back, SplitterWidth = 5 };
        Controls.Add(split);
        Controls.Add(top);
        split.SplitterDistance = 330;

        // units panel
        var unitsTop = new TableLayoutPanel { Dock = DockStyle.Top, Height = 92, ColumnCount = 1, Padding = new Padding(4), BackColor = Theme.Panel };
        unitsTop.Controls.Add(Theme.Lbl("1. Pick a unit", true, Theme.Accent));
        txtSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search name or ID..." };
        unitsTop.Controls.Add(txtSearch);
        var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 30, WrapContents = false, Margin = new Padding(0) };
        cbFilter = new ComboBox { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList };
        cbFilter.Items.AddRange(new object[] { "Infantry", "Vehicles", "Aircraft", "All units" });
        cbFilter.SelectedIndex = 0;
        chkVoiced = new CheckBox { Text = "Only with voices", AutoSize = true, Margin = new Padding(8, 4, 0, 0) };
        fl.Controls.Add(cbFilter); fl.Controls.Add(chkVoiced);
        unitsTop.Controls.Add(fl);
        lvUnits = new ListView
        {
            Dock = DockStyle.Fill, View = View.Tile, TileSize = new Size(290, 54), LargeImageList = _imgUnits,
            MultiSelect = false, HideSelection = false, FullRowSelect = true, Font = Theme.Ui
        };
        lvUnits.Columns.Add("Name"); lvUnits.Columns.Add("Info");
        split.Panel1.Controls.Add(lvUnits);
        split.Panel1.Controls.Add(unitsTop);

        // right: lines (top) | studio (bottom)
        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = Theme.Back, SplitterWidth = 5 };
        split.Panel2.Controls.Add(right);
        _rightSplit = right;

        // unit header
        var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 66, ColumnCount = 3, RowCount = 2, BackColor = Theme.Panel, Padding = new Padding(4) };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        picUnit = new PictureBox { Size = new Size(64, 48), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Margin = new Padding(3) };
        head.Controls.Add(picUnit, 0, 0);
        head.SetRowSpan(picUnit, 2);
        lblUnitName = new Label { Text = "2. Pick a voice line", Font = Theme.Title, ForeColor = Theme.Accent, AutoSize = true, Margin = new Padding(3, 4, 3, 0) };
        lblUnitInfo = new Label { Text = "Load your game, pick a unit on the left, then select the line you want to record.", ForeColor = Theme.Dim, AutoSize = true };
        head.Controls.Add(lblUnitName, 1, 0);
        head.Controls.Add(lblUnitInfo, 1, 1);
        var pfx = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        pfx.Controls.Add(Theme.Lbl("Name prefix:"));
        txtPrefix = new TextBox { Width = 60, MaxLength = 6, CharacterCasing = CharacterCasing.Upper, Margin = new Padding(2, 5, 2, 2) };
        _tt.SetToolTip(txtPrefix, "New sound names are built as PREFIX + line code + number, e.g. E1SL1 (TS names must fit 8 characters).");
        pfx.Controls.Add(txtPrefix);
        head.Controls.Add(pfx, 2, 0);
        var hb = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        hb.Controls.Add(Theme.Btn("✨ Make own voice set", (s, e) => MakeUnique(), 0,
            "Give every line of this unit a NEW sound name, so your recordings don't replace sounds other units share (e.g. 15-I000 is used by many infantry).", _tt));
        var voicesBtn = Theme.Btn("🧬 Voices ▾", null, 0, "Use the game's original sounds as recordings, clone them as a new voice set, or copy all voices to another unit.", _tt);
        voicesBtn.Click += (s, e) => ShowVoicesMenu(voicesBtn);
        hb.Controls.Add(voicesBtn);
        hb.Controls.Add(Theme.Btn("↺ Reset from rules", (s, e) => ResetSetFromRules(), 0, "Throw away the line list for this unit and rebuild it from the rules INI (your recordings stay on disk).", _tt));
        head.Controls.Add(hb, 2, 1);

        var linesBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, BackColor = Theme.Panel, Padding = new Padding(3, 3, 3, 0), WrapContents = false };
        linesBar.Controls.Add(Theme.Btn("➕ Add line", (s, e) => AddLine(), 0, "Add a new sound to the selected category (more variety = less repetitive in game).", _tt));
        linesBar.Controls.Add(Theme.Btn("✖ Remove", (s, e) => RemoveLine(), 0, "Remove the selected line from this unit's list.", _tt));
        linesBar.Controls.Add(Theme.Btn("✎ Rename", (s, e) => RenameLine(), 0, "Change the sound name of the selected line.", _tt));
        linesBar.Controls.Add(Theme.Btn("💬 Edit text", (s, e) => EditScript(), 0, "Change the 'Say something like...' text of the selected line (your script / direction). F2", _tt));
        linesBar.Controls.Add(Theme.Btn("▶ Original  (G)", (s, e) => PlayOriginal(), 0, "Hear the sound the game plays now for this line (great as a reference).", _tt));
        linesBar.Controls.Add(Theme.Btn("🎞 Use original", (s, e) => UseOriginalForLine(), 0, "Put the game's original sound in as this line's recording, so you can edit it or put effects over it. (More options: 🧬 Voices ▾)", _tt));
        linesBar.Controls.Add(Theme.Btn("▶ Mine", (s, e) => PlayMine(), 0, "Hear your recording with the unit's effects, as it will sound in game.", _tt));
        linesBar.Controls.Add(Theme.Btn("▶▶ Play all mine", (s, e) => PlayAllMine(), 0, "Audition all recorded lines of this unit one after another.", _tt));

        var dbl = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, BackColor = Theme.Panel, Padding = new Padding(4, 3, 3, 0), WrapContents = false };
        dbl.Controls.Add(Theme.Lbl("Double-click a line to play:"));
        rbDblOrig = new RadioButton { Text = "▶ Original", Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(4, 1, 0, 0), Checked = true };
        rbDblMine = new RadioButton { Text = "▶ Mine (with FX)", Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(2, 1, 0, 0) };
        _tt.SetToolTip(rbDblOrig, "Double-click (or Enter) on a line plays the game's original sound.");
        _tt.SetToolTip(rbDblMine, "Double-click (or Enter) on a line plays your recording with the unit's effects.");
        foreach (var rb in new[] { rbDblOrig, rbDblMine }) { rb.FlatAppearance.CheckedBackColor = Color.FromArgb(40, 120, 50); rb.FlatAppearance.BorderColor = Color.FromArgb(70, 90, 70); }
        dbl.Controls.Add(rbDblOrig); dbl.Controls.Add(rbDblMine);

        lvLines = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Font = Theme.Ui, ShowGroups = false };
        lvLines.Columns.Add("Sound", 140);
        lvLines.Columns.Add("Status", 190);
        lvLines.Columns.Add("Length", 70);
        lvLines.Columns.Add("Say something like...", 420);
        right.Panel1.Controls.Add(lvLines);
        right.Panel1.Controls.Add(linesBar);
        right.Panel1.Controls.Add(dbl);
        right.Panel1.Controls.Add(head);

        // ------------------------------------------------ studio
        var studioTop = new TableLayoutPanel { Dock = DockStyle.Top, Height = 76, ColumnCount = 1, RowCount = 2, BackColor = Theme.Panel, Padding = new Padding(4, 2, 4, 2) };
        var row1 = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 38, WrapContents = false, Margin = new Padding(0) };
        btnRec = Theme.Btn("●  REC", (s, e) => ToggleRecord(), 96, "Record / stop (R). Records over the selected line - previous takes are kept in the Takes list.", _tt);
        btnRec.BackColor = Color.FromArgb(120, 30, 28); btnRec.Font = Theme.UiBold; btnRec.Height = 32;
        row1.Controls.Add(btnRec);
        row1.Controls.Add(Theme.Btn("🔁 Retake", (s, e) => Retake(), 0, "Record the last recorded line again (E) - also after 'Next line after take' already jumped on. The old take stays in the Takes list.", _tt));
        btnPlay = Theme.Btn("▶ Play", (s, e) => TogglePlay(), 80, "Play / stop (Space). Plays the selection if there is one. With 'Hear FX' on, you hear the processed voice.", _tt);
        btnPlay.Height = 32;
        row1.Controls.Add(btnPlay);
        row1.Controls.Add(Theme.Btn("⟲", (s, e) => Undo(), 34, "Undo (Ctrl+Z)", _tt));
        row1.Controls.Add(Theme.Btn("⟳", (s, e) => Redo(), 34, "Redo (Ctrl+Y)", _tt));
        row1.Controls.Add(Theme.Btn("🔍 Fit", (s, e) => { wave.Fit(); wave.Invalidate(); }, 0, "Zoom to fit (mouse wheel zooms, Shift+wheel scrolls)", _tt));
        chkFx = new CheckBox { Text = "🎛 Hear FX", AutoSize = true, Checked = true, Margin = new Padding(10, 8, 4, 0), Font = Theme.UiBold };
        _tt.SetToolTip(chkFx, "A/B switch (A key): hear the voice with the unit's effect chain, or the clean recording. The processed result is drawn in orange behind the waveform.");
        row1.Controls.Add(chkFx);
        chkAi = new CheckBox { Text = "🎭 AI voice", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
        _tt.SetToolTip(chkAi, "Turns your voice into a completely different voice with AI (RVC), using the free VCClient app on this PC.\nAdds the 'AI voice' effect at the START of the chain - pick the voice on the Voice FX tab.");
        row1.Controls.Add(chkAi);
        chkMatch = new CheckBox { Text = "🪞 Similar to original", AutoSize = true, Margin = new Padding(6, 8, 4, 0) };
        _tt.SetToolTip(chkMatch, "Reshapes each line to resemble the game's original sound for that line: tone/EQ, radio band, compression and loudness (pitch and length optional).\nAdds the 'Similar to original' effect at the end of the chain - fine-tune it on the Voice FX tab.");
        row1.Controls.Add(chkMatch);
        chkClick = new CheckBox { Text = "📻 Radio click", AutoSize = true, Margin = new Padding(4, 8, 4, 0) };
        _tt.SetToolTip(chkClick, "Adds a press-to-talk click before and/or after every line, like the original voices.\nStyle (soft tick, squelch, double click, chirp, or copied from the original), loudness, tone and gap are on the Voice FX tab.");
        row1.Controls.Add(chkClick);
        row1.Controls.Add(Theme.Lbl("Take:"));
        cbTakes = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 6, 2, 2) };
        _tt.SetToolTip(cbTakes, "Every recording is kept. Pick an older take to bring it back.");
        row1.Controls.Add(cbTakes);
        btnMonitor = Theme.Btn("🎚 Test mic", (s, e) => ToggleMonitor(), 0, "Show the input level without recording, to set your gain.", _tt);
        row1.Controls.Add(btnMonitor);
        meter = new LevelMeter { Width = 230, Margin = new Padding(6, 10, 2, 2) };
        row1.Controls.Add(meter);
        var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 30, WrapContents = false, Margin = new Padding(0) };
        chkCountdown = new CheckBox { Text = "Countdown", AutoSize = true, Margin = new Padding(3, 5, 6, 0) };
        chkAutoStop = new CheckBox { Text = "Auto-stop after", AutoSize = true, Margin = new Padding(3, 5, 0, 0) };
        nudSilence = new NumericUpDown { Minimum = 0.3m, Maximum = 5m, DecimalPlaces = 1, Increment = 0.1m, Value = 1.2m, Width = 46, Margin = new Padding(0, 3, 0, 0) };
        _tt.SetToolTip(nudSilence, "Seconds of silence after you speak before recording stops by itself.");
        var lblSil = Theme.Lbl("s silence"); lblSil.Margin = new Padding(1, 6, 8, 0);
        cbMaxLen = new ComboBox { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(2, 3, 6, 0) };
        cbMaxLen.Items.AddRange(new object[] { "Max: auto (3× original)", "Max 2 s", "Max 3 s", "Max 5 s", "Max 8 s", "Max 15 s", "Max 30 s", "Max 60 s" });
        _tt.SetToolTip(cbMaxLen, "Longest a take may be. Auto = three times the original sound (at least 3 s, 10 s if there is no original).");
        chkAutoTrim = new CheckBox { Text = "Auto-trim", AutoSize = true, Margin = new Padding(3, 5, 6, 0) };
        chkAutoDenoise = new CheckBox { Text = "Auto noise-reduce", AutoSize = true, Margin = new Padding(3, 5, 6, 0) };
        chkAdvance = new CheckBox { Text = "Next line after take", AutoSize = true, Margin = new Padding(3, 5, 6, 0) };
        _tt.SetToolTip(chkAutoStop, "Stops recording by itself once you have spoken and then stay quiet for ~0.7 s.");
        _tt.SetToolTip(chkAutoTrim, "Cuts the silence before and after your line right after recording.");
        _tt.SetToolTip(chkAutoDenoise, "Runs the noise reducer after each take (learned room tone, or the quiet parts of the take).");
        _tt.SetToolTip(chkAdvance, "After a take is saved, select the next line that still needs recording - read your script top to bottom.");
        row2.Controls.AddRange(new Control[] { chkCountdown, chkAutoStop, nudSilence, lblSil, cbMaxLen, chkAutoTrim, chkAutoDenoise, chkAdvance });
        lblSlot = Theme.Lbl("", true, Theme.Gold); lblSlot.Margin = new Padding(16, 6, 3, 0);
        lblHint = Theme.Lbl("", false, Theme.Dim);
        row2.Controls.Add(lblSlot); row2.Controls.Add(lblHint);
        studioTop.Controls.Add(row1, 0, 0);
        studioTop.Controls.Add(row2, 0, 1);

        wave = new WaveformView { Dock = DockStyle.Fill, AllowDrop = true };

        var tabs = new TabControl { Dock = DockStyle.Bottom, Height = 255, Font = Theme.Ui };
        tabs.TabPages.Add(BuildCleanTab());
        tabs.TabPages.Add(BuildFxTab());
        tabs.TabPages.Add(BuildSaveTab());
        tabs.SelectedIndex = 1;
        _tabs = tabs;

        lblStatus = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Dim, BackColor = Theme.Panel, Padding = new Padding(6, 3, 0, 0), Text = "Ready." };

        right.Panel2.Controls.Add(wave);
        right.Panel2.Controls.Add(studioTop);
        right.Panel2.Controls.Add(tabs);
        right.Panel2.Controls.Add(lblStatus);
    }

    SplitContainer _rightSplit = null!;
    TabControl _tabs = null!;

    /// <summary>Developer hook (--shot dir): renders the window for each tab and the denoiser to PNGs, then closes.</summary>
    public string? ShotDir { get; set; }

    internal void TakeShots()
    {
        try
        {
            if (_game != null && lvUnits.Items.Count > 0) { lvUnits.Items[0].Selected = true; Application.DoEvents(); }
            if (_set?.Slots.Count > 0) { SelectSlotInList(_set.Slots[0]); Application.DoEvents(); }
            var o = GetOriginal(_slot);
            if (o != null && _clip.Length == 0) { _clip = DspUtil.Resample(o.Value.data, o.Value.rate, 44100); _clipRate = 44100; wave.SetData(_clip, 44100); SchedulePreview(); }
            for (int t = 0; t < _tabs.TabCount; t++)
            {
                _tabs.SelectedIndex = t;
                Application.DoEvents();
                using var bmp = new Bitmap(Width, Height);
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(Path.Combine(ShotDir!, $"main_tab{t}.png"));
            }
            if (_set != null)
            {   // AI voice panel (temporary effect, never saved)
                bool was = _loadingUi; _loadingUi = true;
                var ai = new AiVoiceEffect { ModelId = "demo", ModelName = "Demo voice" };
                _chain.Effects.Insert(0, ai);
                _tabs.SelectedIndex = FxTabIndex();
                FillChainList(0); ShowEffectParams();
                for (int k = 0; k < 40; k++) { Application.DoEvents(); Thread.Sleep(50); }
                using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(Path.Combine(ShotDir!, "main_ai.png")); }
                _chain.Effects.Remove(ai); FillChainList(-1);
                _loadingUi = was;
            }
            if (_clip.Length > 0)
            {
                using var dlg = new DenoiseDialog(_clip, _clipRate, 0, _clipRate / 8, _noise, 18, _player, "");
                dlg.Show(this);
                Application.DoEvents();
                using var bmp = new Bitmap(dlg.Width, dlg.Height);
                dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                bmp.Save(Path.Combine(ShotDir!, "denoiser.png"));
                dlg.Close();
            }
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(ShotDir!, "shot_error.txt"), ex.ToString()); }
        _clip = Array.Empty<float>(); _dirty = false;   // never save the borrowed sound as a take
        Close();
    }

    TabPage NewTab(string title) => new(title) { BackColor = Theme.Panel, ForeColor = Theme.Text, Padding = new Padding(4) };

    static Label Section(string t) => new() { Text = t, AutoSize = false, Width = 90, Height = 24, ForeColor = Theme.Accent, Font = Theme.UiBold, Margin = new Padding(3, 8, 3, 0) };

    TabPage BuildCleanTab()
    {
        var tab = NewTab("✂  Edit & clean");
        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true };
        void Row(params Control[] cs) { foreach (var c in cs) f.Controls.Add(c); f.SetFlowBreak(cs[^1], true); }

        Row(Section("Markers"),
            Theme.Btn("[ Set In  (I)", (s, e) => SetIn(), 0, "Put the green In flag at the cursor / selection start.", _tt),
            Theme.Btn("Set Out (O) ]", (s, e) => SetOut(), 0, "Put the red Out flag at the cursor / selection end.", _tt),
            Theme.Btn("✂ Crop to In/Out", (s, e) => CropToMarkers(), 0, "Keep only what is between the flags.", _tt),
            Theme.Btn("Clear flags", (s, e) => { PushUndo("Clear flags"); wave.InPoint = wave.OutPoint = -1; wave.Invalidate(); }),
            Theme.Btn("⤢ Auto-trim  (T)", (s, e) => DoAutoTrim(), 0, "Detect where you start and stop speaking and cut the silence (keeps a short breath before and a natural tail after).", _tt),
            Theme.Btn("Auto-trim → flags", (s, e) => AutoTrimToFlags(), 0, "Only place the In/Out flags where speech is detected, so you can fine-tune before cropping.", _tt));
        Row(Section("Selection"),
            Theme.Btn("✂ Crop to selection", (s, e) => CropToSelection()),
            Theme.Btn("🗑 Delete (Del)", (s, e) => DeleteSelection()),
            Theme.Btn("Silence", (s, e) => SilenceSelection(), 0, "Replace the selection with silence (removes a click or breath without changing timing).", _tt),
            Theme.Btn("Fade in", (s, e) => FadeSel(true)),
            Theme.Btn("Fade out", (s, e) => FadeSel(false)),
            Theme.Btn("Select all (Ctrl+A)", (s, e) => wave.SelectAll()));
        tbVolume = new TrackBar { Minimum = -48, Maximum = 48, Value = 0, Width = 200, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Margin = new Padding(3, 6, 3, 0) };
        lblVolume = Theme.Lbl("Volume  0.0 dB"); lblVolume.MinimumSize = new Size(110, 0);
        _tt.SetToolTip(tbVolume, "Volume of this line (applied before the effects, so it also drives them harder or softer). Double-click to reset. Undo works.");
        Row(Section("Volume"), lblVolume, tbVolume,
            Theme.Btn("0 dB", (s, e) => SetVolume(0, true)),
            Theme.Btn("🪞 Similar to original", (s, e) => chkMatch.Checked = !chkMatch.Checked, 0, "Toggle matching the original game sound (tone, band, compression, loudness; pitch and length optional).", _tt));
        Row(Section("Level"),
            Theme.Btn("📈 Normalize", (s, e) => DoNormalize(), 0, "Make the loudest peak -1 dB.", _tt),
            Theme.Btn("+3 dB", (s, e) => DoGain(3)),
            Theme.Btn("-3 dB", (s, e) => DoGain(-3)),
            Theme.Btn("Remove rumble", (s, e) => DoHighPass(), 0, "High-pass at 80 Hz: removes desk thumps, traffic rumble and DC offset.", _tt),
            Theme.Btn("De-pop", (s, e) => DoDepop(), 0, "Softens plosive pops (P, B breath blasts) with a gentle low-frequency limiter.", _tt));
        lblProfile = Theme.Lbl("Noise profile: auto (quietest parts of the clip)", false, Theme.Dim);
        Row(Section("Noise"),
            Theme.Btn("👂 Learn from selection", (s, e) => LearnNoiseFromSelection(), 0, "Select a part with ONLY background noise (no voice), then click this. Best results.", _tt),
            Theme.Btn("🎙 Learn room tone (2 s)", (s, e) => LearnRoomTone(), 0, "Records 2 seconds of silence from your mic and learns that as the noise to remove. Stay quiet!", _tt),
            Theme.Btn("✨ Reduce noise  (N)", (s, e) => DoDenoise(), 0, "Spectral noise reduction (like Audacity's) using the learned profile, or the quietest parts of the clip.", _tt),
            Theme.Btn("🧽 Denoiser...", (s, e) => OpenDenoiser(), 0, "Select a piece with only noise first: then see its spectrum and drag a threshold line - everything under it is removed from the whole line. Also has a level gate line.", _tt),
            Theme.Btn("Reset profile", (s, e) => ResetNoiseProfile()),
            lblProfile);
        tbNoiseRed = new TrackBar { Minimum = 3, Maximum = 40, Value = 18, Width = 160, TickStyle = TickStyle.None, AutoSize = false, Height = 26 };
        tbNoiseSens = new TrackBar { Minimum = 0, Maximum = 24, Value = 6, Width = 160, TickStyle = TickStyle.None, AutoSize = false, Height = 26 };
        lblNoiseRed = Theme.Lbl("Reduction 18 dB"); lblNoiseSens = Theme.Lbl("Sensitivity 6 dB");
        _tt.SetToolTip(tbNoiseRed, "How much quieter the noise gets. 12-24 dB is natural; higher can sound watery.");
        _tt.SetToolTip(tbNoiseSens, "How far above the noise profile counts as voice. Raise it if noise remains, lower it if word endings get eaten.");
        Row(Section(""), lblNoiseRed, tbNoiseRed, lblNoiseSens, tbNoiseSens);
        Row(Section("File"),
            Theme.Btn("📥 Import audio...", (s, e) => ImportAudio(), 0, "Load a WAV/MP3 instead of recording (or drop a file on the waveform).", _tt),
            Theme.Btn("📤 Export WAV...", (s, e) => ExportWav(), 0, "Save the processed voice as a WAV.", _tt),
            Theme.Btn("📂 Open work folder", (s, e) => OpenFolder(_ws?.Root)));
        tab.Controls.Add(f);
        return tab;
    }

    TabPage BuildFxTab()
    {
        var tab = NewTab("🎛  Voice FX");
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.Add(Theme.Lbl("Voice preset (whole unit)", true, Theme.Accent));
        cbPreset = new ComboBox { Width = 280, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 25 };
        left.Controls.Add(cbPreset);
        lblPresetDesc = new Label { Width = 285, Height = 36, ForeColor = Theme.Dim };
        left.Controls.Add(lblPresetDesc);
        var pb = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        pb.Controls.Add(Theme.Btn("↺ Re-apply", (s, e) => ApplyPreset(), 0, "Picking a preset applies it at once. This puts the preset back, throwing away your tweaks (Ctrl+Z undoes).", _tt));
        pb.Controls.Add(Theme.Btn("💾 Save as preset...", (s, e) => SaveCustomPreset(), 0, "Store your tweaked chain as a preset for other units.", _tt));
        left.Controls.Add(pb);
        left.Controls.Add(new Label { Width = 285, Height = 70, ForeColor = Theme.Dim, Text = "The chain applies to every line of this unit, so all its voices sound like the same character. Toggle 'Hear FX' (A) to compare with the clean take." });

        var mid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        mid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        mid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        mid.Controls.Add(Theme.Lbl("Effect chain (top → bottom)", true, Theme.Accent), 0, 0);
        clbChain = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        mid.Controls.Add(clbChain, 0, 1);
        var cb = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        var add = Theme.Btn("➕ Add", null, 0, "Add an effect to the chain", _tt);
        add.Click += (s, e) => ShowAddEffectMenu(add);
        cb.Controls.Add(add);
        cb.Controls.Add(Theme.Btn("✖", (s, e) => RemoveEffect(), 30, "Remove the selected effect", _tt));
        cb.Controls.Add(Theme.Btn("▲", (s, e) => MoveEffect(-1), 30, "Move up", _tt));
        cb.Controls.Add(Theme.Btn("▼", (s, e) => MoveEffect(1), 30, "Move down", _tt));
        cb.Controls.Add(Theme.Btn("↺", (s, e) => ResetEffect(), 30, "Reset this effect's settings", _tt));
        mid.Controls.Add(cb, 0, 2);

        var rightP = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        rightP.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rightP.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lblFxDesc = new Label { AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = Theme.Dim, Margin = new Padding(3, 6, 3, 3), Text = "Select an effect in the chain to edit it." };
        rightP.Controls.Add(lblFxDesc, 0, 0);
        pnlParams = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        rightP.Controls.Add(pnlParams, 0, 1);

        t.Controls.Add(left, 0, 0); t.Controls.Add(mid, 1, 0); t.Controls.Add(rightP, 2, 0);
        tab.Controls.Add(t);
        return tab;
    }

    TabPage BuildSaveTab()
    {
        var tab = NewTab("💾  Save & install");
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 580));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        f.Controls.Add(Theme.Lbl("Where should the sounds go?", true, Theme.Accent));
        rbMix = new RadioButton { Text = "Add into a MIX file (recommended - e.g. your ecache##.mix / expand##.mix)", AutoSize = true };
        var mixRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(20, 0, 0, 0) };
        cbMix = new ComboBox { Width = 420, DropDownStyle = ComboBoxStyle.DropDown };
        _tt.SetToolTip(cbMix, "The MIX the sounds are added to. A backup (.bak_date) is made first. Close the game while saving.");
        mixRow.Controls.Add(cbMix);
        mixRow.Controls.Add(Theme.Btn("...", (s, e) => BrowseMix(), 30));
        rbLoose = new RadioButton { Text = "Copy loose .aud files into the game folder (quick testing)", AutoSize = true };
        rbExport = new RadioButton { Text = "Only export files to a folder (install them yourself)", AutoSize = true };
        var exRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(20, 0, 0, 0) };
        txtExport = new TextBox { Width = 420 };
        exRow.Controls.Add(txtExport);
        exRow.Controls.Add(Theme.Btn("...", (s, e) => BrowseExport(), 30));
        f.Controls.AddRange(new Control[] { rbMix, mixRow, rbLoose, rbExport, exRow });
        chkIni = new CheckBox { Text = "Update the INIs: add new names to [SoundList] and set this unit's Voice keys", AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        _tt.SetToolTip(chkIni, "Backups (.bak_date) are made before any INI is changed.");
        chkNormalize = new CheckBox { Text = "Normalize every line to -1 dB (even loudness)", AutoSize = true };
        var rr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        rr.Controls.Add(Theme.Lbl("Sample rate:"));
        cbRate = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        cbRate.Items.AddRange(new object[] { "22050 Hz (game standard)", "44100 Hz (big files)", "11025 Hz (lo-fi, tiny)" });
        rr.Controls.Add(cbRate);
        f.Controls.AddRange(new Control[] { chkIni, chkNormalize, rr });
        var btns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        var b1 = Theme.Btn("💾 Save this line  (Ctrl+S)", (s, e) => InstallLines(onlyCurrent: true));
        var b2 = Theme.Btn("💾 Save ALL recorded lines of this unit", (s, e) => InstallLines(onlyCurrent: false));
        b1.Font = b2.Font = Theme.UiBold; b1.BackColor = b2.BackColor = Color.FromArgb(30, 90, 40);
        btns.Controls.Add(b1); btns.Controls.Add(b2);
        btns.Controls.Add(Theme.Btn("📂", (s, e) => OpenFolder(rbExport.Checked ? txtExport.Text : _game?.GameDir), 34, "Open the output folder", _tt));
        f.Controls.Add(btns);
        rtbLog = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, Font = new Font("Consolas", 8.5f), DetectUrls = false };
        t.Controls.Add(f, 0, 0);
        t.Controls.Add(rtbLog, 1, 0);
        tab.Controls.Add(t);
        return tab;
    }
}
