using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Searchable unit list with cameos (used by the unit picker and the copy-from-mod window).</summary>
public class UnitListPanel : Panel
{
    readonly TextBox _search = new() { PlaceholderText = "Search name or ID..." };
    readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly CheckBox _voiced = new() { Text = "Only with voices", AutoSize = true, Checked = true };
    readonly ListView _list;
    readonly ImageList _img = new() { ImageSize = new Size(64, 48), ColorDepth = ColorDepth.Depth32Bit };
    GameMod? _game;
    UnitInfo? _exclude;

    public event Action? SelectionChanged;
    /// <summary>How many lines of a unit you recorded (shown in green, like the main list).</summary>
    public Func<UnitInfo, int>? RecordedCount { get; set; }
    public UnitInfo? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as UnitInfo : null;

    public UnitListPanel()
    {
        BackColor = Theme.Panel;
        _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Tile, TileSize = new Size(300, 54), LargeImageList = _img, MultiSelect = false,
            HideSelection = false, FullRowSelect = true, BackColor = Theme.Panel, ForeColor = Theme.Text, BorderStyle = BorderStyle.None
        };
        _list.Columns.Add("Name"); _list.Columns.Add("Info");
        _filter.Items.AddRange(new object[] { "Infantry", "Vehicles", "Aircraft", "All units" });
        _filter.SelectedIndex = 0;
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 62, ColumnCount = 1, Padding = new Padding(2) };
        _search.Dock = DockStyle.Fill;
        top.Controls.Add(_search);
        var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        _voiced.Margin = new Padding(8, 4, 0, 0);
        fl.Controls.Add(_filter); fl.Controls.Add(_voiced);
        top.Controls.Add(fl);
        Controls.Add(_list);
        Controls.Add(top);
        _search.TextChanged += (s, e) => Fill();
        _filter.SelectedIndexChanged += (s, e) => Fill();
        _voiced.CheckedChanged += (s, e) => Fill();
        _list.SelectedIndexChanged += (s, e) => SelectionChanged?.Invoke();
    }

    public void SetGame(GameMod? game, UnitKind kind = UnitKind.Infantry, UnitInfo? exclude = null)
    {
        _game = game; _exclude = exclude;
        _filter.SelectedIndex = kind switch { UnitKind.Vehicle => 1, UnitKind.Aircraft => 2, _ => 0 };
        Fill();
    }

    public void Select(UnitInfo u)
    {
        foreach (ListViewItem it in _list.Items) if (it.Tag == u) { it.Selected = true; it.EnsureVisible(); }
    }

    void Fill()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        _img.Images.Clear();
        if (_game != null)
        {
            var blank = new Bitmap(64, 48);
            using (var g = Graphics.FromImage(blank)) { g.Clear(Color.FromArgb(30, 34, 30)); g.DrawString("?", Theme.Title, Brushes.Gray, 24, 12); }
            _img.Images.Add("_blank", blank);
            string q = _search.Text.Trim();
            int f = _filter.SelectedIndex;
            foreach (var u in _game.Units)
            {
                if (u == _exclude) continue;
                if (f == 0 && u.Kind != UnitKind.Infantry || f == 1 && u.Kind != UnitKind.Vehicle || f == 2 && u.Kind != UnitKind.Aircraft) continue;
                if (q.Length > 0 && !u.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && !u.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                int voices = _game.Categories.Sum(c => _game.ResolveVoice(u, c.Key).Count);
                if (_voiced.Checked && voices == 0) continue;
                string key = "_blank";
                if (u.Cameo != null) { key = u.Id; if (!_img.Images.ContainsKey(key)) _img.Images.Add(key, u.Cameo); }
                var it = new ListViewItem(u.Name) { ImageKey = key, Tag = u };
                int rec = RecordedCount?.Invoke(u) ?? 0;
                it.SubItems.Add($"{u.Id} · {voices} voice line{(voices == 1 ? "" : "s")}" + (rec > 0 ? $" · 🎙 {rec} recorded" : ""));
                if (rec > 0) it.ForeColor = Theme.Accent;
                _list.Items.Add(it);
            }
        }
        _list.EndUpdate();
        SelectionChanged?.Invoke();
    }

    public event EventHandler? ItemActivate { add => _list.ItemActivate += value; remove => _list.ItemActivate -= value; }
}

/// <summary>Pick a unit of the loaded game (target of 'Copy all voices to another unit').</summary>
public class UnitPickerDialog : Form
{
    readonly UnitListPanel _units = new() { Dock = DockStyle.Fill };
    readonly CheckBox _chain = new() { Text = "Also copy the effect chain (untick to keep the target's own FX)", AutoSize = true, Margin = new Padding(6, 9, 6, 0) };
    public UnitInfo? Picked => _units.Selected;
    public bool CopyChain => _chain.Checked;

    public UnitPickerDialog(GameMod game, string title, UnitKind kind, UnitInfo? exclude, Func<UnitInfo, int>? recorded = null)
    {
        _units.RecordedCount = recorded;
        Text = title; Width = 560; Height = 640; StartPosition = FormStartPosition.CenterParent; MinimizeBox = false;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = Theme.Ui;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 76, FlowDirection = FlowDirection.TopDown, BackColor = Theme.Panel, Padding = new Padding(6) };
        bottom.Controls.Add(_chain);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var ok = Theme.Btn("📋 Copy voices to this unit", null, 0); ok.DialogResult = DialogResult.OK; ok.Font = Theme.UiBold; ok.Enabled = false;
        var cancel = Theme.Btn("Cancel", null, 80); cancel.DialogResult = DialogResult.Cancel;
        row.Controls.Add(ok); row.Controls.Add(cancel);
        bottom.Controls.Add(row);
        Controls.Add(_units);
        Controls.Add(bottom);
        AcceptButton = ok; CancelButton = cancel;
        Theme.Style(this);
        _units.SelectionChanged += () =>
        {
            ok.Enabled = Picked != null;
            ok.Text = Picked == null ? "📋 Copy voices to this unit" : $"📋 Copy voices to {Picked.Name} ({Picked.Id})";
        };
        _units.ItemActivate += (s, e) => { if (Picked != null) { DialogResult = DialogResult.OK; Close(); } };
        _units.SetGame(game, kind, exclude);
    }
}

/// <summary>
/// 'Copy from other mod': your mod on the left (copy TO), another mod or game on the right (copy FROM).
/// Copies the source unit's game sounds into the target unit as its new voice set.
/// </summary>
public class CopyFromModDialog : Form
{
    readonly MainForm _main;
    readonly AppSettings _s;
    readonly Player _player;
    readonly string _outDevice;
    GameMod _dest;
    GameMod? _src;
    readonly UnitListPanel _left = new() { Dock = DockStyle.Fill }, _right = new() { Dock = DockStyle.Fill };
    readonly Label _lblDest = Theme.Lbl("", true, Theme.Gold), _lblSrc = Theme.Lbl("Pick a mod or game to copy from →", true, Theme.Gold);
    readonly Label _srcLines = new() { Dock = DockStyle.Bottom, Height = 44, ForeColor = Theme.Dim, Padding = new Padding(4) };
    readonly Button _go;
    readonly CheckBox _chain = new() { Text = "Start the copied voices with NO effects (they already sound like the original) - untick to keep the target unit's own FX chain", AutoSize = true, Checked = true };

    public CopyFromModDialog(MainForm main, GameMod dest, AppSettings s, Player player, string outDevice)
    {
        _main = main; _dest = dest; _s = s; _player = player; _outDevice = outDevice;
        Text = "Copy voices from another mod / game"; Width = 1100; Height = 760; StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = Theme.Ui; MinimumSize = new Size(800, 500);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Back };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        // left: your mod (copy TO)
        var lp = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        var lhead = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 66, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Panel };
        lhead.Controls.Add(Theme.Lbl("COPY TO - your mod", true, Theme.Accent));
        var lrow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        lrow.Controls.Add(_lblDest);
        lrow.Controls.Add(Theme.Btn("📂 Load another mod...", (o, e) => PickDest(), 0));
        lhead.Controls.Add(lrow);
        lp.Controls.Add(_left); lp.Controls.Add(lhead);

        // right: other mod (copy FROM)
        var rp = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        var rhead = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 66, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Panel };
        rhead.Controls.Add(Theme.Lbl("COPY FROM - another mod or game", true, Theme.Accent));
        var rrow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        rrow.Controls.Add(Theme.Btn("📂 Browse mod / game...", (o, e) => PickSource(null), 0));
        var recent = Theme.Btn("Recent ▾", null, 0);
        recent.Click += (o, e) =>
        {
            var m = new ContextMenuStrip();
            foreach (var d in _s.RecentGames) m.Items.Add(d, null, (o2, e2) => PickSource(d));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("This same mod (copy between its own units)", null, (o2, e2) => { _src = _dest; AfterSourceLoaded(); });
            m.Show(recent, new Point(0, recent.Height));
        };
        rrow.Controls.Add(recent);
        rrow.Controls.Add(_lblSrc);
        rhead.Controls.Add(rrow);
        var hear = Theme.Btn("▶ Hear its voices", (o, e) => HearSource(), 0);
        var srcBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Panel };
        srcBar.Controls.Add(hear);
        srcBar.Controls.Add(Theme.Btn("■", (o, e) => _player.Stop(), 34));
        rp.Controls.Add(_right); rp.Controls.Add(_srcLines); rp.Controls.Add(srcBar); rp.Controls.Add(rhead);

        grid.Controls.Add(lp, 0, 0);
        grid.Controls.Add(rp, 1, 0);

        // bottom: the big button
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 96, ColumnCount = 1, BackColor = Theme.Panel, Padding = new Padding(8) };
        bottom.Controls.Add(_chain);
        _go = new Button
        {
            Dock = DockStyle.Fill, Height = 48, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 110, 50), ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 13f), Text = "Pick a unit on both sides", Enabled = false, Cursor = Cursors.Hand
        };
        _go.Click += (o, e) => DoCopy();
        bottom.Controls.Add(_go);

        Controls.Add(grid);
        Controls.Add(bottom);
        Theme.Style(this);
        _chain.ForeColor = Theme.Text;

        _left.SelectionChanged += UpdateButton;
        _right.SelectionChanged += () => { UpdateButton(); ShowSourceLines(); };
        _right.ItemActivate += (o, e) => HearSource();
        FormClosing += (o, e) => _player.Stop();
        SetDest(dest);
    }

    void SetDest(GameMod g)
    {
        _dest = g;
        _lblDest.Text = $"{g.KindLabel} · {g.ModName}";
        _left.RecordedCount = _main.RecordedCount;
        _left.SetGame(g);
        if (_main.CurrentUnit != null) _left.Select(_main.CurrentUnit);
        UpdateButton();
    }

    void PickDest()
    {
        using var dlg = new FolderBrowserDialog { Description = "Your mod / game folder (copy TO)", InitialDirectory = _dest.GameDir, UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!GameMod.LooksLikeGameDir(dlg.SelectedPath)) { MessageBox.Show(this, "That folder does not look like a TS / RA2 game or mod folder."); return; }
        _main.ReloadGameFromDialog(dlg.SelectedPath);
        if (_main.CurrentGame != null) SetDest(_main.CurrentGame);
    }

    void PickSource(string? dir)
    {
        if (dir == null)
        {
            using var dlg = new FolderBrowserDialog { Description = "Mod / game folder to copy voices FROM", UseDescriptionForTitle = true, InitialDirectory = _src?.GameDir ?? Path.GetDirectoryName(_dest.GameDir) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            dir = dlg.SelectedPath;
        }
        if (!GameMod.LooksLikeGameDir(dir)) { MessageBox.Show(this, "That folder does not look like a TS / RA2 game or mod folder (no game exe / MIX files)."); return; }
        if (dir.TrimEnd('\\', '/').Equals(_dest.GameDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) { _src = _dest; AfterSourceLoaded(); return; }
        Cursor = Cursors.WaitCursor;
        try
        {
            var g = new GameMod();
            g.Load(dir, st => { _lblSrc.Text = st; _lblSrc.Refresh(); });
            _src = g;
            AfterSourceLoaded();
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not load that folder:\n" + ex.Message); _lblSrc.Text = "Pick a mod or game to copy from →"; }
        finally { Cursor = Cursors.Default; }
    }

    void AfterSourceLoaded()
    {
        if (_src == null) return;
        _lblSrc.Text = $"{_src.KindLabel} · {_src.ModName} · {_src.Units.Count} units";
        _right.SetGame(_src);
        if (_src.IsRA2 != _dest.IsRA2)
            _srcLines.Text = "Note: copying between TS and RA2 works - only voice keys both games use are copied.";
    }

    void ShowSourceLines()
    {
        var u = _right.Selected;
        if (_src == null || u == null) { _srcLines.Text = ""; return; }
        var parts = _src.Categories.Select(c => (c.Key, n: _src.ResolveVoice(u, c.Key).Count)).Where(x => x.n > 0).Select(x => $"{x.Key.Replace("Voice", "")} {x.n}");
        _srcLines.Text = $"{u.Name} ({u.Id}): " + string.Join(" · ", parts);
    }

    void UpdateButton()
    {
        var to = _left.Selected; var from = _right.Selected;
        _go.Enabled = to != null && from != null && !(to == from && _src == _dest);
        _go.Text = to == null || from == null ? "Pick a unit on both sides"
            : $"Copy  {from.Name} ({from.Id})   →   {to.Name} ({to.Id})";
    }

    List<CopyLine> SourceLines(UnitInfo u)
    {
        var list = new List<CopyLine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in _src!.Categories)
            foreach (var name in _src.ResolveVoice(u, c.Key))
            {
                if (!seen.Add(c.Key + "|" + name)) continue;
                var d = _src.LoadOriginal(name, out int r);
                if (d != null && d.Length > 0) list.Add(new CopyLine(c.Key, d, r, null, name));
            }
        return list;
    }

    void HearSource()
    {
        var u = _right.Selected;
        if (_src == null || u == null) return;
        var lines = SourceLines(u);
        if (lines.Count == 0) { _srcLines.Text = "This unit has no sounds that could be read."; return; }
        const int rate = 44100;
        var all = new List<float>();
        foreach (var l in lines.Take(12)) { all.AddRange(l.Rate == rate ? l.Data : DspUtil.Resample(l.Data, l.Rate, rate)); all.AddRange(new float[rate * 3 / 10]); }
        try { _player.Play(all.ToArray(), rate, _outDevice, 0, -1, "copysrc"); } catch (Exception ex) { MessageBox.Show(this, "Playback failed: " + ex.Message); }
    }

    void DoCopy()
    {
        var to = _left.Selected; var from = _right.Selected;
        if (to == null || from == null || _src == null) return;
        _player.Stop();
        Cursor = Cursors.WaitCursor;
        List<CopyLine> lines;
        try { lines = SourceLines(from); } finally { Cursor = Cursors.Default; }
        if (lines.Count == 0) { MessageBox.Show(this, $"No sounds of {from.Id} could be read from {_src.ModName}."); return; }
        string? chain = _chain.Checked ? "[]" : null;
        bool same = _src == _dest;
        if (_main.CopyLinesToUnit(to, lines, chain, same ? $"{from.Name} ({from.Id})" : $"{from.Name} ({from.Id}) of {_src.ModName}", sameGame: same, owner: this))
        {
            _left.SetGame(_dest, to.Kind);   // refresh the green 'recorded' marks
            _left.Select(to);
        }
    }
}
