using TSVoiceForge.Audio;
using TSVoiceForge.Formats;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Saving lines to the game (AUD/MIX/INI, or RA2 bag/idx) and the help text.</summary>
public partial class MainForm
{
    void Log(string line)
    {
        if (rtbLog == null) return;
        rtbLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        rtbLog.ScrollToCaret();
    }

    void BrowseMix()
    {
        using var dlg = new SaveFileDialog
        {
            Title = _game?.IsRA2 == true ? "Pick or create the audio .idx file" : "Pick a MIX file (or type a new name like ecache99.mix)",
            Filter = _game?.IsRA2 == true ? "Audio index|*.idx" : "MIX files|*.mix",
            OverwritePrompt = false, CheckFileExists = false,
            InitialDirectory = _game?.GameDir, FileName = Path.GetFileName(cbMix.Text)
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) cbMix.Text = dlg.FileName;
    }

    void BrowseExport()
    {
        using var dlg = new FolderBrowserDialog { InitialDirectory = txtExport.Text };
        if (dlg.ShowDialog(this) == DialogResult.OK) txtExport.Text = dlg.SelectedPath;
    }

    static void OpenFolder(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (File.Exists(path)) path = Path.GetDirectoryName(path);
        Directory.CreateDirectory(path!);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Renders the chosen lines and writes them to the game, then (optionally) updates the INIs.</summary>
    async void InstallLines(bool onlyCurrent)
    {
        if (_game == null || _unit == null || _set == null || _ws == null) { MessageBox.Show(this, "Load a game and pick a unit first."); return; }
        StopAll();
        SaveCurrentClip();
        var game = _game; var unit = _unit; var set = _set; var ws = _ws;

        var slots = onlyCurrent ? (_slot != null ? new List<VoiceSlot> { _slot } : new()) : set.Slots.ToList();
        var recorded = slots.Where(s => ws.HasTake(unit.Id, s.Name)).ToList();
        if (recorded.Count == 0) { MessageBox.Show(this, onlyCurrent ? "This line has no recording yet. Press R to record." : "No recorded lines for this unit yet.", "Save"); return; }

        int mode = rbExport.Checked ? 0 : rbLoose.Checked ? 1 : 2;
        string target = mode == 2 ? cbMix.Text.Trim() : mode == 0 ? txtExport.Text.Trim() : game.GameDir;
        if (string.IsNullOrEmpty(target)) { MessageBox.Show(this, "Choose where to save (MIX file or folder) on the 💾 Save & install tab."); return; }
        if (mode == 2 && !game.IsRA2 && !target.EndsWith(".mix", StringComparison.OrdinalIgnoreCase)) { MessageBox.Show(this, "The MIX path must end in .mix"); return; }

        // Replacing a sound other units share? Ask first.
        var replacing = recorded.Where(s => !s.IsNew).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (replacing.Count > 0)
        {
            var users = new List<string>();
            foreach (var name in replacing)
            {
                var others = game.Units.Where(u => u != unit && game.Categories.Any(c => game.ResolveVoice(u, c.Key).Contains(name, StringComparer.OrdinalIgnoreCase))).Select(u => u.Id).ToList();
                if (others.Count > 0) users.Add($"{name}: also used by {string.Join(", ", others.Take(8))}{(others.Count > 8 ? $" and {others.Count - 8} more" : "")}");
            }
            if (users.Count > 0 && MessageBox.Show(this,
                    "These lines REPLACE existing game sounds that other units share:\n\n" + string.Join("\n", users) +
                    "\n\nThose units will speak with your voice too. Continue?\n(Choose No and use ✨ Make own voice set to give this unit its own sounds.)",
                    "Shared sounds", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        }

        bool normalize = chkNormalize.Checked;
        int rate = OutputRate;
        var chains = recorded.ToDictionary(s => s, s => ChainFor(s));
        lblStatus.Text = $"Rendering {recorded.Count} line(s)...";
        Cursor = Cursors.WaitCursor;
        var report = new List<string>();
        try
        {
            var rendered = await Task.Run(() =>
            {
                var dict = new Dictionary<string, short[]>();
                foreach (var s in recorded)
                {
                    var x = WavIO.Load(ws.TakePath(unit.Id, s.Name), out int r);
                    dict[s.Name] = DspUtil.ToPcm16(RenderFinal(x, r, chains[s], normalize, rate, s.VolumeDb));
                }
                return dict;
            });

            if (!game.IsRA2) WriteTs(rendered, mode, target, rate, report);
            else WriteRa2(rendered, mode, target, rate, report);

            if (chkIni.Checked && mode != 0) UpdateInis(onlyCurrent ? recorded : set.Slots, report);
            else if (chkIni.Checked && mode == 0) report.Add("INIs not changed in 'export only' mode - see ❓ Help for the manual INI steps.");

            var now = DateTime.Now;
            if (mode != 0) foreach (var s in recorded) s.InstalledAt = now;
            SaveSet();
            FillLines();
            if (_slot != null) foreach (ListViewItem it in lvLines.Items) if (it.Tag == _slot) it.Selected = true;
            foreach (var r in report) Log(r);
            lblStatus.Text = $"✓ Saved {recorded.Count} line(s) of {unit.Id}" + (mode == 2 ? $" into {Path.GetFileName(target)}" : mode == 1 ? " into the game folder" : $" to {target}");
            if (mode != 0) Log("Done. Start the game and select the unit to hear it (restart the game if it was running).");
        }
        catch (IOException ex)
        {
            Log("ERROR: " + ex.Message);
            MessageBox.Show(this, "Could not write the file - is the game (or XCC Mixer) still running with it open?\n\n" + ex.Message, "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex);
            MessageBox.Show(this, "Saving failed:\n" + ex.Message, "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { Cursor = Cursors.Default; }
    }

    void WriteTs(Dictionary<string, short[]> rendered, int mode, string target, int rate, List<string> report)
    {
        var files = rendered.ToDictionary(kv => kv.Key.ToUpperInvariant() + ".AUD", kv => AudFile.Encode(kv.Value, rate));
        switch (mode)
        {
            case 0:
                Directory.CreateDirectory(target);
                foreach (var (n, d) in files) File.WriteAllBytes(Path.Combine(target, n), d);
                report.Add($"Exported {files.Count} .aud file(s) to {target}");
                break;
            case 1:
                foreach (var (n, d) in files)
                {
                    var p = Path.Combine(_game!.GameDir, n);
                    if (File.Exists(p) && !File.Exists(p + ".orig")) File.Copy(p, p + ".orig");
                    File.WriteAllBytes(p, d);
                }
                report.Add($"Copied {files.Count} loose .aud file(s) into {_game!.GameDir} (loose files override MIX contents).");
                break;
            default:
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                bool existed = File.Exists(target);
                var backup = MixFile.AddOrReplace(target, files);
                report.Add($"{(existed ? "Updated" : "Created")} {target}: {string.Join(", ", files.Keys)}");
                if (backup.Length > 0) report.Add($"  backup: {Path.GetFileName(backup)}");
                var name = Path.GetFileName(target).ToLowerInvariant();
                if (!existed && !(name.StartsWith("ecache") || name.StartsWith("expand")))
                    report.Add("  ⚠ The game only loads MIX files named ecache##.mix / expand##.mix by itself (## = 00-99).");
                break;
        }
    }

    void WriteRa2(Dictionary<string, short[]> rendered, int mode, string target, int rate, List<string> report)
    {
        if (mode == 0)
        {
            Directory.CreateDirectory(target);
            foreach (var (n, d) in rendered) WavIO.Save16(Path.Combine(target, n + ".wav"), d, rate);
            report.Add($"Exported {rendered.Count} WAV file(s) to {target}");
            return;
        }
        string idx = target.EndsWith(".idx", StringComparison.OrdinalIgnoreCase) ? target : Path.ChangeExtension(target, ".idx");
        string bag = Path.ChangeExtension(idx, ".bag");
        if (!File.Exists(idx) && File.Exists(bag)) throw new IOException($"{bag} exists without its .idx");
        if (!File.Exists(idx))
        {
            // Start from the game's own index+bag so nothing goes missing when this pair overrides it.
            var gi = _game!.Files.Load(Path.GetFileName(idx)) ?? _game.Files.Load("audiomd.idx") ?? _game.Files.Load("audio.idx");
            var gbLoc = _game.Files.Locate(Path.GetFileName(bag)) ?? _game.Files.Locate("audiomd.bag") ?? _game.Files.Locate("audio.bag");
            if (gi != null && gbLoc != null)
            {
                File.WriteAllBytes(idx, gi);
                using var src = new FileStream(gbLoc.HostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = new FileStream(bag, FileMode.Create);
                src.Position = gbLoc.Offset;
                var buf = new byte[1 << 20];
                long left = gbLoc.Size;
                while (left > 0) { int n = src.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (n <= 0) break; dst.Write(buf, 0, n); left -= n; }
                report.Add($"Started {Path.GetFileName(idx)}/.bag from the game's own audio ({AudioBag.ReadIndex(gi).Count} sounds).");
            }
        }
        AudioBag.AddOrReplace(bag, idx, rendered, rate);
        report.Add($"Wrote {rendered.Count} sound(s) into {bag}. Put both files where the game loads them (e.g. inside an expandmd##.mix as audiomd.bag/.idx).");
    }

    void UpdateInis(IEnumerable<VoiceSlot> slotsToSave, List<string> report)
    {
        var game = _game!; var unit = _unit!; var set = _set!; var ws = _ws!;
        var backed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Only categories touched by these slots are rewritten; unrecorded NEW lines are left out (they would be silent).
        var cats = slotsToSave.Select(s => s.Category).Distinct().ToList();
        var skipped = new List<string>();
        foreach (var key in cats)
        {
            var names = new List<string>();
            foreach (var s in set.Slots.Where(s => s.Category == key))
            {
                bool usable = ws.HasTake(unit.Id, s.Name) || (!s.IsNew && game.SoundExistsInGame(s.Name));
                if (usable) names.Add(s.Name); else skipped.Add(s.Name);
            }
            if (names.Count == 0) continue;
            var cat = game.Categories.FirstOrDefault(c => c.Key == key);
            bool scream = cat?.Scream ?? false;
            if (!game.IsRA2)
            {
                var current = game.ResolveVoice(unit, key);
                if (!current.SequenceEqual(names, StringComparer.OrdinalIgnoreCase))
                    game.SetUnitKey(unit, key, string.Join(",", names), report, backed);
                var unknown = names.Where(n => !game.KnownSounds.Contains(n)).Select(n => (n, scream)).ToList();
                if (unknown.Count > 0) game.RegisterTsSounds(unknown, report, backed);
            }
            else
            {
                unit.Keys.TryGetValue(key, out var entry);
                bool sharedEntry = string.IsNullOrEmpty(entry) || entry.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                                   game.Units.Any(u => u != unit && u.Keys.TryGetValue(key, out var e2) && e2.Equals(entry, StringComparison.OrdinalIgnoreCase));
                string newEntry = sharedEntry ? $"{unit.Id}{key.Replace("Voice", "")}" : entry!;
                var currentFiles = string.IsNullOrEmpty(entry) ? new List<string>() : game.Ra2SoundFiles(entry);
                if (!currentFiles.SequenceEqual(names, StringComparer.OrdinalIgnoreCase) || sharedEntry)
                    game.SetRa2SoundEntry(newEntry, names, scream, report, backed);
                if (!newEntry.Equals(entry, StringComparison.OrdinalIgnoreCase))
                    game.SetUnitKey(unit, key, newEntry, report, backed);
            }
        }
        if (skipped.Count > 0) report.Add($"Not yet in the INI (no recording): {string.Join(", ", skipped.Distinct())}");
        if (backed.Count > 0) report.Add($"INI backups: {string.Join(", ", backed.Select(Path.GetFileName))} (.bak_date)");
    }

    // ------------------------------------------------------------ help

    void ShowHelp()
    {
        var f = new Form { Text = "TS Voice Forge - help", Width = 900, Height = 760, StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Panel };
        var r = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Theme.Panel, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 10f), Text = HelpText };
        f.Controls.Add(r);
        f.Show(this);
    }

    const string HelpText = @"TS VOICE FORGE - QUICK START
=============================

1. LOAD YOUR GAME
   Click '📂 Load game / mod' and pick the folder with your game exe and MIX files
   (Tiberian Sun, Firestorm, a TS mod, Red Alert 2 or Yuri's Revenge).
   The tool reads rules / art / sound INIs (loose files, the INI\ folder, or inside the MIXes),
   every MIX (also MIXes inside MIXes) and shows all units with their cameos.

2. PICK A UNIT, THEN A LINE
   The list in the middle shows the unit's voice keys from the rules INI:
     VoiceSelect (clicked), VoiceMove, VoiceAttack, VoiceFeedback (under fire), VoiceDie ...
   Double-click a line (or press G) to hear the ORIGINAL game sound as a reference.
   ➕ Add line adds more variety; the game picks one of the list at random.

   SHARED SOUNDS: vanilla infantry share files (e.g. 15-I000 is used by many soldiers).
   Recording over such a line changes every unit using it. Click '✨ Make own voice set'
   to give this unit its own new sound names (PREFIX + code + number, e.g. E1SL1).

3. RECORD
   Pick your microphone (🎤 In) and speakers (🔊 Out) at the top. Use '🎚 Test mic' and the
   gain slider so your loudest words peak around -6 dB (never in the red / CLIP).
   Press R (or ● REC), speak, press R again - or let 'Auto-stop after X s silence' stop for you.
   'Max' sets the longest take (auto = 3x the original sound, at least 3 s); the dashed
   orange line on the waveform shows how long the original is.
   Options: Countdown, Auto-trim (cuts silence), Auto noise-reduce, Next line after take.
   Every take is kept: the Take box brings older ones back.
   Undo/redo (Ctrl+Z / Ctrl+Y) covers edits, In/Out flags, volume and effect changes.
   'Double-click a line to play' (above the list) chooses Original or Mine.
   '💬 Edit text' (F2) changes the 'Say something like...' text of a line (your script).

4. CLEAN UP (✂ Edit & clean tab)
   Drag on the waveform to select, I / O set the green In and red Out flags,
   '✂ Crop to In/Out' keeps only the part between them. T = auto-trim.
   NOISE: for best results select a bit of pure background noise and click
   '👂 Learn from selection' (or '🎙 Learn room tone'), then '✨ Reduce noise' (N).
   Raise Sensitivity if hiss remains, lower it if word endings get swallowed.
   '🧽 Denoiser...': select pure noise first, then drag the red line on the spectrum -
   every frequency under it is removed from the whole line. The blue line on the level
   graph is a gate that silences the quiet gaps. ▶ Before / ▶ After to compare.
   VOLUME: per-line slider (non-destructive, applied before the effects).
   'Remove rumble' and 'De-pop' fix desk thumps and P/B breath blasts.

5. VOICE FX (🎛 Voice FX tab)
   Pick a preset (Field radio, Cyborg, Cyborg commando, Mutant, Robot, Alien hive,
   Giant, Demonic, Ghost, Megaphone ...) and 'Apply preset'. The chain is per UNIT, so
   all its lines sound like the same character. Add / remove / reorder effects and move
   the sliders - the orange shape behind the waveform is the processed result.
   A toggles 'Hear FX' so you can compare clean vs processed. Save your own presets.
   Two radios: 'Radio / comms' (classic) and 'Walkie-talkie / tactical' (digital codec,
   short static burst on release). Both clean mic noise in the gaps before saturating.
   '🪞 Similar to original' reshapes every line to its original game sound: EQ/tone and
   radio band, compression and loudness (pitch and length are optional settings).
   Untick 'Normalize every line' on the Save tab to keep the matched loudness.
   '📻 Radio click' adds a press-to-talk click before and/or after every line: soft tick,
   squelch, double click, digital chirp or 'Copy from original'; loudness, tone, length
   and gap are on the Voice FX tab.

SESSIONS: '🗂 Session ▾' (top bar) saves everything of this game/mod - every unit's lines,
   texts, effects and recordings (optionally all old raw takes) - into one .tvfsession file,
   and loads it back (also on another PC; your current work folder is backed up first).
   Pitch & Formant: pitch changes the note, formant changes the 'body size' -
   formant down = bigger / deeper, without the slowed-down cartoon sound.

6. SAVE & INSTALL (💾 tab)
   Output is the game's own format: Westwood AUD, 16-bit IMA ADPCM, 22050 Hz mono
   (RA2/YR: WAV-style PCM in audio.bag/.idx).
   • Add into a MIX file (recommended): pick your ecache##.mix / expand##.mix, or type a
     new name like ecache99.mix. Existing files stay; a .bak_date backup is made first.
   • Loose .aud files in the game folder: quickest for testing (loose files win over MIXes).
   • Export only: writes the files to a folder for you to install yourself.
   With 'Update the INIs' on, the tool also
     - adds new sound names to [SoundList] in sound.ini / sound01.ini (with Priority=100)
     - sets the unit's keys in the rules file that defines them, e.g.
         [E1]  VoiceSelect=E1SL1,E1SL2,E1SL3
     - makes .bak_date backups of every INI it touches.
   Close the game before saving (Windows locks open MIX files).

MANUAL INSTALL (if you used 'Export only')
   Tiberian Sun / Firestorm:
     1. Put the .aud files into a MIX the game loads (XCC Mixer: open ecache##.mix /
        expand##.mix, drag the files in) or loose next to the game exe.
     2. sound.ini (TS) or sound01.ini (Firestorm), add each name to the list:
          [SoundList]
          344=E1SL1
        and optionally a section:   [E1SL1]  Priority=100
     3. rules.ini / firestrm.ini, in the unit's section:
          VoiceSelect=E1SL1,E1SL2
   Red Alert 2 / Yuri's Revenge:
     Add the WAVs to audio.bag/.idx (XCC Sound Editor), then in sound(md).ini:
          [E1Select]
          Sounds=e1sl1 e1sl2
          Control=random
     and in rules(md).ini:  VoiceSelect=E1Select

KEYS
   R record/stop · Space play/stop · G play original · A FX on/off · I / O flags
   T auto-trim · N reduce noise · Del delete selection · Ctrl+A select all
   Ctrl+Z / Ctrl+Y undo/redo · Ctrl+S save line · PgUp / PgDn previous / next line
   Mouse wheel = zoom, Shift+wheel = scroll, double-click = select all.
   Drop a WAV/MP3/AUD on the waveform to import it.

FILES
   Your recordings: Documents\TS Voice Forge\<mod>\<unit>\  (clean WAV per line +
   voiceset.json with the line list and effect chain; raw takes in 'takes').
   Settings: %APPDATA%\TSVoiceForge\settings.json

Credits: NAudio (MIT) for audio I/O, NWaves (MIT) for WSOLA / phase-vocoder time
stretching. MIX decryption ported from World-Altering Editor (GPL-3); AUD codec details
checked against OpenTS. Noise reduction, formant shifting and the effects are built in.";
}
