using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>One voice line being copied: its category, audio and (optional) script and reference sound.</summary>
public record CopyLine(string Category, float[] Data, int Rate, string? Script, string? Reference);

/// <summary>Using the game's original sounds as recordings, cloning a unit's voice set, copying voices to other units.</summary>
public partial class MainForm
{
    const int WorkRate = 44100;

    /// <summary>Test mode: confirmations answer yes by themselves.</summary>
    internal static bool AutoConfirm;

    static DialogResult Ask(IWin32Window owner, string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        AutoConfirm ? (buttons == MessageBoxButtons.OKCancel ? DialogResult.OK : DialogResult.Yes) : MessageBox.Show(owner, text, title, buttons, icon);

    void ShowVoicesMenu(Control anchor)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("🎞  Use the original sound as this line's recording", null, (s, e) => UseOriginalForLine());
        m.Items.Add("🎞  Use the original sounds for all lines without a recording", null, (s, e) => UseOriginalForAll(false));
        m.Items.Add("🎞  Use the original sounds for ALL lines (replaces recordings - old ones stay in Takes)", null, (s, e) => UseOriginalForAll(true));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("🧬  Clone the original voices as a new voice set (then put any FX over all of them)", null, (s, e) => CloneAsNewVoice());
        m.Items.Add("📋  Copy all voices of this unit to another unit...", null, (s, e) => CopyVoicesToUnit());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("⇄  Copy a unit's voices from another mod / game...", null, (s, e) => OpenCopyFromMod());
        m.Show(anchor, new Point(0, anchor.Height));
    }

    /// <summary>Moves the current take of a line into Takes (with a time stamp) before it gets replaced.</summary>
    void KeepOldTake(string unitId, string sound, string why)
    {
        var path = _ws!.TakePath(unitId, sound);
        if (!File.Exists(path)) return;
        Directory.CreateDirectory(_ws.TakesDir(unitId));
        var dst = Path.Combine(_ws.TakesDir(unitId), $"{sound}_{DateTime.Now:yyyyMMdd_HHmmss}_{why}.wav");
        try { File.Copy(path, dst, true); } catch { }
    }

    static float[] ToWorkRate(float[] data, int rate) => rate == WorkRate ? (float[])data.Clone() : DspUtil.Resample(data, rate, WorkRate);

    // ------------------------------------------------------------ original sound as recording

    void UseOriginalForLine()
    {
        if (_slot == null || _unit == null) { MessageBox.Show(this, "Pick a unit and a line first."); return; }
        var o = GetOriginal(_slot);
        if (o == null) { MessageBox.Show(this, $"'{_slot.Name}' has no original sound in the game to use."); return; }
        StopAll();
        KeepOldTake(_unit.Id, _slot.Name, "before_original");
        wave.InPoint = wave.OutPoint = -1;
        SetClip(ToWorkRate(o.Value.data, o.Value.rate), WorkRate, "Use original sound", keepView: false);
        FillTakes();
        lblStatus.Text = $"{_slot.Name}: the game's original sound is now the recording - edit it, or put effects over it on the 🎛 Voice FX tab.";
    }

    void UseOriginalForAll(bool replace)
    {
        if (_set == null || _unit == null || _ws == null) { MessageBox.Show(this, "Pick a unit first."); return; }
        if (replace && Ask(this, $"Replace the recordings of ALL lines of {_unit.Name} with the game's original sounds?\n\nYour current recordings are kept in the Takes list of each line.",
                "Use original sounds", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        StopAll();
        SaveCurrentClip();
        int done = 0, missing = 0;
        foreach (var s in _set.Slots)
        {
            if (!replace && _ws.HasTake(_unit.Id, s.Name)) continue;
            var o = GetOriginal(s);
            if (o == null) { missing++; continue; }
            KeepOldTake(_unit.Id, s.Name, "before_original");
            WavIO.Save(_ws.TakePath(_unit.Id, s.Name), ToWorkRate(o.Value.data, o.Value.rate), WorkRate);
            done++;
        }
        AfterBulkChange();
        lblStatus.Text = $"{done} line(s) now use the game's original sound as recording" + (missing > 0 ? $" ({missing} had no original)." : ".") + " The unit's FX chain goes over all of them.";
        Log($"{_unit.Id}: original sounds copied into {done} line(s).");
    }

    /// <summary>Reloads the line list and the selected line after takes changed on disk.</summary>
    void AfterBulkChange()
    {
        _dirty = false;
        SaveSet();
        FillLines();
        if (_slot != null) { var s = _slot; _slot = null; SelectSlot(s, force: true); SelectSlotInList(s); }
        FillUnitList();
    }

    // ------------------------------------------------------------ clone as a new voice

    void CloneAsNewVoice()
    {
        if (_set == null || _unit == null || _ws == null || _game == null) { MessageBox.Show(this, "Pick a unit first."); return; }
        int originals = _set.Slots.Count(s => !_ws.HasTake(_unit.Id, s.Name) && GetOriginal(s) != null);
        int shared = _set.Slots.Count(s => !s.IsNew);
        if (Ask(this,
                $"Clone the voice of {_unit.Name} as its own new voice set?\n\n" +
                $"• {originals} line(s) get the game's original sound as their recording (lines you recorded yourself stay as they are).\n" +
                $"• {shared} line(s) get new sound names starting with '{_set.Prefix}', so the original sounds and the other units that use them stay untouched.\n\n" +
                "Then pick any preset / effects: they go over ALL lines of this unit, and 'Save' writes them as this unit's new voice.",
                "Clone as new voice", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        StopAll();
        SaveCurrentClip();
        foreach (var s in _set.Slots)
        {
            if (_ws.HasTake(_unit.Id, s.Name)) continue;
            var o = GetOriginal(s);
            if (o != null) WavIO.Save(_ws.TakePath(_unit.Id, s.Name), ToWorkRate(o.Value.data, o.Value.rate), WorkRate);
        }
        var toRename = _set.Slots.Where(s => !s.IsNew).ToList();
        if (toRename.Count > 0) MakeUniqueCore(toRename);
        AfterBulkChange();
        Log($"{_unit.Id}: cloned as a new voice set ({_set.Prefix}...), {originals} original sound(s) copied.");
        bool hasFx = _chain.Effects.Any(e => e.Enabled);
        lblStatus.Text = $"✓ {_unit.Name} now has its own voice set made from the original voices." +
                         (hasFx ? " The current FX chain plays on top of them - pick '(none - raw voice)' to hear them unchanged, or any other preset." : " Pick a preset on the 🎛 Voice FX tab to change all lines at once.");
    }

    // ------------------------------------------------------------ copy voices to another unit

    /// <summary>The lines of a unit: your recording where there is one, else the game's original sound.</summary>
    List<CopyLine> CollectLines(UnitInfo unit, UnitVoiceSet set)
    {
        var list = new List<CopyLine>();
        foreach (var s in set.Slots)
        {
            float[]? data = null; int rate = 0;
            var take = _ws!.TakePath(unit.Id, s.Name);
            if (File.Exists(take)) { try { data = WavIO.Load(take, out rate); } catch { } }
            if (data == null) { var o = GetOriginal(s); if (o != null) (data, rate) = o.Value; }
            if (data == null) continue;
            list.Add(new CopyLine(s.Category, data, rate, s.Script, s.ReplacesName ?? (s.IsNew ? null : s.Name)));
        }
        return list;
    }

    void CopyVoicesToUnit()
    {
        if (_set == null || _unit == null || _ws == null || _game == null) { MessageBox.Show(this, "Pick the unit to copy FROM first."); return; }
        SaveCurrentClip(); SaveSet();
        var src = _unit;
        using var dlg = new UnitPickerDialog(_game, $"Copy the voices of {src.Name} ({src.Id}) to which unit?", src.Kind, exclude: src, recorded: RecordedCount);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Picked == null) return;
        var lines = CollectLines(src, _set);
        if (lines.Count == 0) { MessageBox.Show(this, "This unit has no voice lines to copy."); return; }
        CopyLinesToUnit(dlg.Picked, lines, dlg.CopyChain ? _chain.ToJson() : null, $"{src.Name} ({src.Id})", sameGame: true);
    }

    /// <summary>
    /// Gives <paramref name="target"/> new voice lines made from <paramref name="lines"/>: new sound names with the target's prefix,
    /// the audio as recordings (so its own FX chain applies). Categories the copy has no lines for keep the target's old lines.
    /// Old recordings of the target are kept in Takes.
    /// </summary>
    internal bool CopyLinesToUnit(UnitInfo target, List<CopyLine> lines, string? chainJson, string fromLabel, bool sameGame, IWin32Window? owner = null)
    {
        if (_game == null || _ws == null) return false;
        owner ??= this;
        var cats = _game.Categories.Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usable = lines.Where(l => cats.Contains(l.Category)).ToList();
        int dropped = lines.Count - usable.Count;
        if (usable.Count == 0) { MessageBox.Show(owner, "None of these voice lines fit this game's voice keys."); return false; }

        bool isCurrent = target == _unit;
        if (isCurrent) { StopAll(); SaveCurrentClip(); SaveSet(); }
        var old = _ws.LoadSet(target.Id) ?? BuildSetFromRules(target);
        int oldTakes = old.Slots.Count(s => _ws.HasTake(target.Id, s.Name));
        var covered = usable.Select(l => l.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string msg = $"Copy {usable.Count} voice line(s) from {fromLabel} to {target.Name} ({target.Id})?\n\n" +
                     $"Lines of {target.Id} in {covered.Count} voice key(s) ({string.Join(", ", covered)}) are replaced by new lines named {CleanPrefix(old.Prefix)}...; " +
                     "the copied sounds become their recordings, so you can put a different preset / FX over them." +
                     (oldTakes > 0 ? $"\n\n{target.Id} has {oldTakes} recording(s) of its own - they are kept in the Takes folder." : "") +
                     (chainJson != null ? "\n\nThe effect chain is copied too." : "") +
                     (dropped > 0 ? $"\n\n({dropped} line(s) have voice keys this game does not use and are left out.)" : "");
        if (Ask(owner, msg, "Copy voices", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return false;

        foreach (var s in old.Slots) KeepOldTake(target.Id, s.Name, "before_copy");
        foreach (var s in old.Slots.Where(s => covered.Contains(s.Category)))
        {
            var p = _ws.TakePath(target.Id, s.Name);
            if (File.Exists(p)) File.Delete(p);
        }
        var set = new UnitVoiceSet
        {
            UnitId = target.Id,
            Prefix = string.IsNullOrEmpty(old.Prefix) ? DefaultPrefix(target.Id) : old.Prefix,
            Preset = chainJson == "[]" ? "(none - raw voice)" : old.Preset,
            ChainJson = chainJson ?? old.ChainJson
        };
        var taken = WorkspaceSoundNames(target.Id);
        foreach (var cat in _game.Categories)
        {
            if (!covered.Contains(cat.Key)) { set.Slots.AddRange(old.Slots.Where(s => s.Category == cat.Key)); continue; }
            foreach (var l in usable.Where(l => l.Category.Equals(cat.Key, StringComparison.OrdinalIgnoreCase)))
            {
                var name = NextName(cat.Key, set, taken);
                taken.Add(name);
                set.Slots.Add(new VoiceSlot { Category = cat.Key, Name = name, IsNew = true, Script = l.Script, ReplacesName = sameGame ? l.Reference : null });
                WavIO.Save(_ws.TakePath(target.Id, name), ToWorkRate(l.Data, l.Rate), WorkRate);
            }
        }
        _ws.SaveSet(set);
        Log($"Copied {usable.Count} voice line(s) from {fromLabel} to {target.Id}.");
        if (isCurrent) { _set = null; _slot = null; _dirty = false; }
        FillUnitList();
        if (isCurrent) { SelectUnit(target); lblStatus.Text = $"✓ {target.Id} now has {usable.Count} copied line(s)."; }
        else if (!AutoConfirm && MessageBox.Show(owner, $"✓ {target.Name} ({target.Id}) now has {usable.Count} copied line(s).\n\nGo to {target.Id} now?", "Copy voices", MessageBoxButtons.YesNo) == DialogResult.Yes)
            SelectUnitInList(target);
        return true;
    }

    void SelectUnitInList(UnitInfo u)
    {
        foreach (ListViewItem it in lvUnits.Items)
            if (it.Tag == u) { it.Selected = true; it.EnsureVisible(); return; }
        SelectUnit(u);   // filtered out of the list: select it anyway
    }

    /// <summary>Sound names already used by the voice sets in this workspace (except one unit), so new names never collide.</summary>
    HashSet<string> WorkspaceSoundNames(string exceptUnit)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_ws == null || !Directory.Exists(_ws.Root)) return names;
        foreach (var dir in Directory.GetDirectories(_ws.Root))
        {
            var id = Path.GetFileName(dir);
            if (id.Equals(exceptUnit, StringComparison.OrdinalIgnoreCase) || id.StartsWith('_')) continue;
            var set = _ws.LoadSet(id);
            if (set != null) foreach (var s in set.Slots.Where(s => s.IsNew)) names.Add(s.Name);
        }
        return names;
    }

    void OpenCopyFromMod()
    {
        if (_game == null) { MessageBox.Show(this, "Load your game / mod first (📂 Load game / mod) - that is where the voices are copied to."); return; }
        SaveCurrentClip(); SaveSet();
        using var dlg = new CopyFromModDialog(this, _game, _s, _player, OutDevice);
        dlg.ShowDialog(this);
    }

    internal void ReloadGameFromDialog(string dir) => LoadGame(dir);
    internal GameMod? CurrentGame => _game;
    internal UnitInfo? CurrentUnit => _unit;
    internal int RecordedCount(UnitInfo u) => _ws != null && Directory.Exists(_ws.UnitDir(u.Id)) ? Directory.GetFiles(_ws.UnitDir(u.Id), "*.wav").Length : 0;
}
