using TSVoiceForge.Audio;
using TSVoiceForge.Game;

namespace TSVoiceForge.UI;

/// <summary>Developer check of the voice tools (--featuretest dir): runs in a throwaway workspace and writes featuretest.log.</summary>
public partial class MainForm
{
    internal async void FeatureTest()
    {
        var log = new List<string>();
        void L(string s) => log.Add(s);
        try
        {
            if (_game == null || _ws == null) { L("no game loaded"); return; }
            L($"workspace: {_ws.Root}");
            var inf = _game.Units.Where(u => u.Kind == UnitKind.Infantry && _game.Categories.Sum(c => _game.ResolveVoice(u, c.Key).Count) > 3).ToList();
            var a = inf[0]; var b = inf[1];
            SelectUnit(a); Application.DoEvents();
            L($"unit A {a.Id}: {_set!.Slots.Count} lines, takes {_set.Slots.Count(s => _ws.HasTake(a.Id, s.Name))}");

            // 1. original as recording (current line, then all)
            UseOriginalForLine(); Application.DoEvents();
            L($"use original (line {_slot?.Name}): clip {_clip.Length / (double)_clipRate:0.00}s @ {_clipRate}, saved={_ws.HasTake(a.Id, _slot!.Name)}");
            UseOriginalForAll(false); Application.DoEvents();
            L($"use original (all): takes {_set.Slots.Count(s => _ws.HasTake(a.Id, s.Name))}/{_set.Slots.Count}");

            // 2. clone as new voice
            CloneAsNewVoice(); Application.DoEvents();
            L($"clone: new={_set.Slots.Count(s => s.IsNew)}/{_set.Slots.Count}, takes {_set.Slots.Count(s => _ws.HasTake(a.Id, s.Name))}, names {string.Join(",", _set.Slots.Take(4).Select(s => s.Name + "<" + s.ReplacesName))}, reference ok={GetOriginal(_set.Slots[0]) != null}");

            // 3. preset auto-apply + AI preset
            cbPreset.SelectedItem = "Robot voice";
            if (cbPreset.SelectedItem == null) cbPreset.SelectedIndex = 6;
            Application.DoEvents();
            L($"preset auto-apply '{cbPreset.Text}': set.Preset='{_set.Preset}', chain={string.Join(">", _chain.Effects.Select(e => e.Type))}");
            cbPreset.SelectedItem = "AI Voice (VCClient)"; Application.DoEvents();
            L($"AI preset: chain={string.Join(">", _chain.Effects.Select(e => e.Type))}, selected fx={clbChain.SelectedIndex}");
            cbPreset.SelectedItem = "(none - raw voice)"; Application.DoEvents();

            // 4. copy all voices to unit B (same game)
            var linesA = CollectLines(a, _set);
            CopyLinesToUnit(b, linesA, null, a.Id, sameGame: true); Application.DoEvents();
            var setB = _ws.LoadSet(b.Id)!;
            L($"copy A->B {b.Id}: {setB.Slots.Count} lines, new {setB.Slots.Count(s => s.IsNew)}, takes {setB.Slots.Count(s => _ws.HasTake(b.Id, s.Name))}, names {string.Join(",", setB.Slots.Take(3).Select(s => s.Name))}");
            var dupe = _ws.LoadSet(a.Id)!.Slots.Select(s => s.Name).Intersect(setB.Slots.Select(s => s.Name), StringComparer.OrdinalIgnoreCase).ToList();
            L($"  name clash between A and B: {dupe.Count}");

            // 5. copy from 'another mod' (a second load of the same folder)
            var other = new GameMod(); other.Load(_game.GameDir);
            var srcUnit = other.Units.First(u => u.Id == inf[2].Id);
            var lines = new List<CopyLine>();
            foreach (var c in other.Categories) foreach (var n in other.ResolveVoice(srcUnit, c.Key)) { var d = other.LoadOriginal(n, out int r); if (d != null) lines.Add(new CopyLine(c.Key, d, r, null, n)); }
            var target = inf[3];
            CopyLinesToUnit(target, lines, "[]", $"{srcUnit.Id} of other", sameGame: false); Application.DoEvents();
            var setT = _ws.LoadSet(target.Id)!;
            L($"copy from mod {srcUnit.Id}->{target.Id}: {lines.Count} source lines, target {setT.Slots.Count} lines, new {setT.Slots.Count(s => s.IsNew)}, preset '{setT.Preset}', chain '{setT.ChainJson}'");

            // 6. export INI snippet
            var snip = BuildIniSnippet(_game, target, setT, _ws, setT.Slots);
            File.WriteAllText(Path.Combine(ShotDir!, "snippet.ini"), snip);
            L($"INI snippet: {snip.Split('\n').Length} lines -> snippet.ini");

            // 7. AI voice apply / own voice back (needs TSVF_TEST_VC=url|token|model)
            var vc = Environment.GetEnvironmentVariable("TSVF_TEST_VC");
            if (!string.IsNullOrEmpty(vc))
            {
                var parts = vc.Split('|');
                AiVoiceEffect.ServerUrl = parts[0]; AiVoiceEffect.Token = parts[1];
                AiVoiceEffect.DefaultModelId = parts[2]; AiVoiceEffect.DefaultModelName = parts[2];
                SelectUnit(a); Application.DoEvents();
                cbPreset.SelectedItem = "AI Voice (VCClient)"; Application.DoEvents();
                var slot0 = _set!.Slots[0];
                SelectSlotInList(slot0); Application.DoEvents();
                var before = WavIO.Load(_ws.TakePath(a.Id, slot0.Name), out int rr);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await ApplyAiVoiceAsync(false);
                var after = WavIO.Load(_ws.TakePath(a.Id, slot0.Name), out _);
                double corr = 0, e1 = 0, e2 = 0; for (int i = 0; i < Math.Min(before.Length, after.Length); i++) { corr += before[i] * after[i]; e1 += before[i] * before[i]; e2 += after[i] * after[i]; }
                L($"apply AI (line {slot0.Name}): {sw.ElapsedMilliseconds} ms, AiVoice={slot0.AiVoice}, own kept={File.Exists(OwnPath(a.Id, slot0.Name))}, corr own/ai={corr / Math.Sqrt(e1 * e2 + 1e-12):0.00}, live AI effect enabled={_chain.Effects.OfType<AiVoiceEffect>().Any(e => e.Enabled)}, status '{lblStatus.Text}'");
                chkAi.Checked = true; Application.DoEvents();
                L($"  re-enabled live AI: ChainFor(converted line) AI enabled={ChainFor(slot0).Effects.OfType<AiVoiceEffect>().Any(e => e.Enabled)}, other line={ChainFor(_set.Slots[1]).Effects.OfType<AiVoiceEffect>().Any(e => e.Enabled)}");
                using (var c = new VcClient(AiVoiceEffect.ServerUrl, AiVoiceEffect.Token))
                {
                    var st = await new HttpClient { DefaultRequestHeaders = { { "Authorization", "Bearer " + parts[1] } } }.GetStringAsync(parts[0] + "/api/v1/status");
                    var rt = await new HttpClient { DefaultRequestHeaders = { { "Authorization", "Bearer " + parts[1] } } }.GetStringAsync(parts[0] + "/api/v1/route");
                    L($"  VCClient after: state {System.Text.Json.Nodes.JsonNode.Parse(st)?["state"]}, route {rt}");
                }
                RestoreOwnVoice(false);
                var back = WavIO.Load(_ws.TakePath(a.Id, slot0.Name), out _);
                L($"own voice back: identical={back.Length == before.Length && back.SequenceEqual(before)}, AiVoice={slot0.AiVoice ?? "null"}");
                chkAi.Checked = false; Application.DoEvents();
            }

            // screenshots of the new menus / windows
            SelectUnit(a); Application.DoEvents();
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(Path.Combine(ShotDir!, "ft_main.png")); }
            using (var dlg = new CopyFromModDialog(this, _game, _s, _player, OutDevice))
            {
                dlg.Show(this); Application.DoEvents();
                using var bmp = new Bitmap(dlg.Width, dlg.Height); dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height)); bmp.Save(Path.Combine(ShotDir!, "ft_copymod.png"));
                dlg.Close();
            }
            using (var dlg = new UnitPickerDialog(_game, "Copy the voices of X to which unit?", UnitKind.Infantry, a))
            {
                dlg.Show(this); Application.DoEvents();
                using var bmp = new Bitmap(dlg.Width, dlg.Height); dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height)); bmp.Save(Path.Combine(ShotDir!, "ft_picker.png"));
                dlg.Close();
            }
        }
        catch (Exception ex) { L("ERROR " + ex); }
        finally
        {
            File.WriteAllLines(Path.Combine(ShotDir!, "featuretest.log"), log);
            _dirty = false;
            Close();
        }
    }
}
