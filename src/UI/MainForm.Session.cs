using System.IO.Compression;
using System.Text.Json;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Save / load a whole session: every unit's line list, effect chain, recordings and (optionally) raw takes, in one .tvfsession zip.</summary>
public partial class MainForm
{
    const string SessionFilter = "TS Voice Forge session (*.tvfsession)|*.tvfsession|Zip (*.zip)|*.zip";

    class SessionInfo
    {
        public int Version { get; set; } = 1;
        public string ModName { get; set; } = "";
        public string GameDir { get; set; } = "";
        public string GameKind { get; set; } = "";
        public string? Unit { get; set; }
        public string? Slot { get; set; }
        public DateTime Saved { get; set; }
        public bool IncludesRawTakes { get; set; }
        public string CustomPresetsJson { get; set; } = "";
        public int Files { get; set; }
    }

    void ShowSessionMenu(Control anchor)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("💾  Save session...", null, (s, e) => SaveSession());
        m.Items.Add("📂  Load session...", null, (s, e) => LoadSession());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Open work folder", null, (s, e) => OpenFolder(_ws?.Root));
        m.Show(anchor, new Point(0, anchor.Height));
    }

    async void SaveSession()
    {
        if (_game == null || _ws == null) { MessageBox.Show(this, "Load a game first - a session holds the recordings of one game / mod."); return; }
        StopAll();
        SaveCurrentClip(); SaveSet();
        var raw = MessageBox.Show(this,
            "Also include the older raw takes (every recording you ever made)?\n\nYes = everything (bigger file)\nNo = only the current recording of each line",
            "Save session", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (raw == DialogResult.Cancel) return;
        using var dlg = new SaveFileDialog
        {
            Filter = SessionFilter,
            FileName = $"{_game.ModName} {DateTime.Now:yyyy-MM-dd HHmm}.tvfsession",
            InitialDirectory = Path.GetDirectoryName(_ws.Root)
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool withRaw = raw == DialogResult.Yes;
        var info = new SessionInfo
        {
            ModName = _game.ModName, GameDir = _game.GameDir, GameKind = _game.KindLabel,
            Unit = _unit?.Id, Slot = _slot?.Name, Saved = DateTime.Now, IncludesRawTakes = withRaw,
            CustomPresetsJson = _s.CustomPresetsJson
        };
        var root = _ws.Root; var target = dlg.FileName;
        lblStatus.Text = "Saving session...";
        Cursor = Cursors.WaitCursor;
        try
        {
            int n = await Task.Run(() =>
            {
                var tmp = target + ".tmp";
                int count = 0;
                using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                        if (rel.StartsWith("_export/", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!withRaw && rel.Contains("/takes/", StringComparison.OrdinalIgnoreCase)) continue;
                        zip.CreateEntryFromFile(f, "workspace/" + rel, CompressionLevel.Optimal);
                        count++;
                    }
                    info.Files = count;
                    var e = zip.CreateEntry("session.json");
                    using var w = new StreamWriter(e.Open());
                    w.Write(JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
                return count;
            });
            var size = new FileInfo(target).Length / 1048576.0;
            lblStatus.Text = $"Session saved: {Path.GetFileName(target)} ({n} files, {size:0.0} MB)";
            Log($"Session saved to {target} ({n} files, {size:0.0} MB{(withRaw ? ", with raw takes" : "")})");
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not save the session:\n" + ex.Message, "Save session", MessageBoxButtons.OK, MessageBoxIcon.Error); lblStatus.Text = "Session not saved."; }
        finally { Cursor = Cursors.Default; }
    }

    void LoadSession()
    {
        StopAll();
        SaveCurrentClip(); SaveSet();
        using var dlg = new OpenFileDialog { Filter = SessionFilter };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SessionInfo? info;
        try
        {
            using var zip = ZipFile.OpenRead(dlg.FileName);
            var e = zip.GetEntry("session.json") ?? throw new InvalidDataException("This is not a TS Voice Forge session (no session.json).");
            using var r = new StreamReader(e.Open());
            info = JsonSerializer.Deserialize<SessionInfo>(r.ReadToEnd()) ?? throw new InvalidDataException("session.json is empty.");
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not read the session:\n" + ex.Message, "Load session", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }

        // 1. the game folder: as saved, or ask (the session may come from another PC)
        string dir = info.GameDir;
        if (!Directory.Exists(dir))
        {
            MessageBox.Show(this, $"This session was made for '{info.ModName}' ({info.GameKind}) in\n{info.GameDir}\n\nThat folder is not here. Pick where this game / mod is on this PC.", "Load session");
            using var fd = new FolderBrowserDialog { Description = $"Where is '{info.ModName}' on this PC?", UseDescriptionForTitle = true, InitialDirectory = _s.LastGameDir };
            if (fd.ShowDialog(this) != DialogResult.OK) return;
            dir = fd.SelectedPath;
        }
        LoadGame(dir);
        if (_game == null || _ws == null) return;

        // 2. back up what is in the work folder now, then unpack
        var root = _ws.Root;
        try
        {
            _unit = null; _set = null; _slot = null; ClearClip();
            string? backup = null;
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            {
                backup = root.TrimEnd('\\', '/') + $" (before session {DateTime.Now:yyyy-MM-dd HHmmss})";
                Directory.Move(root, backup);
            }
            Directory.CreateDirectory(root);
            int n = 0;
            using (var zip = ZipFile.OpenRead(dlg.FileName))
            {
                var full = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
                foreach (var e in zip.Entries)
                {
                    if (!e.FullName.StartsWith("workspace/") || e.FullName.EndsWith("/")) continue;
                    var dest = Path.GetFullPath(Path.Combine(root, e.FullName["workspace/".Length..]));
                    if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue; // no ../ tricks
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    e.ExtractToFile(dest, true);
                    n++;
                }
            }
            // custom presets from the session are added to this PC's list
            if (!string.IsNullOrEmpty(info.CustomPresetsJson))
            {
                try
                {
                    var mine = CustomPresets;
                    foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(info.CustomPresetsJson) ?? new()) mine.TryAdd(kv.Key, kv.Value);
                    CustomPresets = mine; _s.Save(); RefreshPresetList();
                }
                catch { }
            }
            _origCache.Clear();
            LoadGame(dir);
            Log($"Session loaded: {Path.GetFileName(dlg.FileName)} ({n} files, saved {info.Saved:g})" + (backup != null ? $"; previous work folder kept as {backup}" : ""));
            lblStatus.Text = $"Session loaded ({n} files)." + (backup != null ? " Your previous recordings were moved to a backup folder (see Save & install log)." : "");

            // 3. reopen the unit and line that were open
            if (info.Unit != null && _game != null)
            {
                var u = _game.Units.FirstOrDefault(x => x.Id.Equals(info.Unit, StringComparison.OrdinalIgnoreCase));
                if (u != null)
                {
                    if (!lvUnits.Items.Cast<ListViewItem>().Any(it => it.Tag == u)) { cbFilter.SelectedIndex = 3; txtSearch.Text = ""; }
                    foreach (ListViewItem it in lvUnits.Items)
                        if (it.Tag == u) { it.Selected = true; it.EnsureVisible(); break; }
                    var slot = _set?.Slots.FirstOrDefault(sl => sl.Name == info.Slot);
                    if (slot != null) SelectSlotInList(slot);
                }
            }
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not unpack the session:\n" + ex.Message, "Load session", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
