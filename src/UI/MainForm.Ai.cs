using System.Diagnostics;
using TSVoiceForge.Audio;

namespace TSVoiceForge.UI;

/// <summary>The AI voice (VCClient) panel: connection status, voice picker, start VCClient, server settings.</summary>
public partial class MainForm
{
    const string VcDownloadUrl = "https://github.com/w-okada/voice-changer/releases";

    Control BuildAiPanel(AiVoiceEffect ai)
    {
        var box = new Panel { Width = 560, Height = 132, Margin = new Padding(3, 3, 3, 8), BackColor = Theme.Panel2 };
        var status = new Label { Left = 8, Top = 4, Width = 544, Height = 32, ForeColor = Theme.Dim, Text = "Connecting to VCClient...", AutoEllipsis = true };
        box.Controls.Add(status);
        box.Controls.Add(new Label { Left = 8, Top = 43, Width = 44, Height = 20, Text = "Voice:", ForeColor = Theme.Text });
        var cb = new ComboBox { Left = 54, Top = 40, Width = 200, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Panel, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        box.Controls.Add(cb);
        var btnRefresh = Theme.Btn("🔄", null, 32, "Reload the voice list from VCClient", _tt); btnRefresh.SetBounds(258, 38, 32, 28);
        var btnStart = Theme.Btn("▶ Start VCClient", null, 112, "Start the VCClient app (set its location the first time)", _tt); btnStart.SetBounds(294, 38, 112, 28);
        var btnGet = Theme.Btn("⬇ Get VCClient", null, 106, "Open the VCClient download page (free, about 11 MB; on first start it downloads its AI files, about 360 MB)", _tt); btnGet.SetBounds(410, 38, 106, 28);
        var btnCfg = Theme.Btn("⚙", null, 32, "VCClient address / token / program location", _tt); btnCfg.SetBounds(520, 38, 32, 28);
        box.Controls.AddRange(new Control[] { btnRefresh, btnStart, btnGet, btnCfg });
        var apply1 = Theme.Btn("✨ Apply to this line", (s, e) => ApplyAiVoice(false), 0, "Convert this line's recording into the AI voice now. Your own voice is kept (↩ My own voice).", _tt);
        var applyAll = Theme.Btn("✨ Apply to all lines", (s, e) => ApplyAiVoice(true), 0, "Convert every recorded line of this unit into the AI voice now. Afterwards playing and saving need no VCClient.", _tt);
        var own = Theme.Btn("↩ My own voice", (s, e) => RestoreOwnVoice(true), 0, "Put your own recordings back on every AI-converted line of this unit.", _tt);
        applyAll.Font = Theme.UiBold;
        apply1.SetBounds(8, 72, 150, 28); applyAll.SetBounds(162, 72, 160, 28); own.SetBounds(326, 72, 120, 28);
        box.Controls.AddRange(new Control[] { apply1, applyAll, own });
        int conv = _set?.Slots.Count(s => s.AiVoice != null) ?? 0, rec = _set != null && _unit != null && _ws != null ? _set.Slots.Count(s => _ws.HasTake(_unit.Id, s.Name)) : 0;
        var hint = new Label
        {
            Left = 8, Top = 106, Width = 544, Height = 18, ForeColor = conv > 0 ? Theme.Accent : Theme.Dim,
            Text = conv > 0
                ? $"🎭 {conv} of {rec} recorded line(s) already have the AI voice '{_set!.AiModelName}' - they play and save without VCClient."
                : "Tip: try it live with Space, then ✨ Apply - after that the lines play and save without VCClient."
        };
        box.Controls.Add(hint);

        bool filling = false;
        async void Refresh()
        {
            status.ForeColor = Theme.Dim; status.Text = $"Connecting to VCClient at {AiVoiceEffect.ServerUrl}...";
            try
            {
                using var c = new VcClient(AiVoiceEffect.ServerUrl, AiVoiceEffect.Token);
                var (name, ver) = await c.InfoAsync();
                var (models, _) = await c.ModelsAsync();
                if (box.IsDisposed) return;
                filling = true;
                cb.Items.Clear();
                foreach (var m in models) cb.Items.Add(m);
                var cur = models.FirstOrDefault(m => m.Id == ai.ModelId);
                if (cur != null) cb.SelectedItem = cur;
                else if (!string.IsNullOrEmpty(ai.ModelId)) { cb.Items.Insert(0, $"(missing) {ai.ModelName}"); cb.SelectedIndex = 0; }
                filling = false;
                status.ForeColor = Theme.Accent;
                status.Text = models.Count == 0
                    ? $"● Connected to {name} {ver} - but it has no voices yet. Add one in VCClient, then press 🔄."
                    : $"● Connected to {name} {ver} - {models.Count} voice(s)." + (cur == null ? "  Pick a voice:" : "");
                if (cur == null && !string.IsNullOrEmpty(ai.ModelId)) { status.ForeColor = Theme.Gold; status.Text += $"  The voice '{ai.ModelName}' is not in VCClient anymore."; }
            }
            catch (Exception ex)
            {
                if (box.IsDisposed) return;
                filling = true;
                cb.Items.Clear();
                if (!string.IsNullOrEmpty(ai.ModelId)) { cb.Items.Add(ai.ModelName); cb.SelectedIndex = 0; }
                filling = false;
                status.ForeColor = Theme.Red;
                status.Text = "○ " + (ex is VcException ? ex.Message : "VCClient: " + ex.Message);
                if (ex is VcException { Code: "offline" or "401" or "unauthorized" } && VcProcesses().Length > 0)
                    status.Text = "○ VCClient is open, but in its private mode (other programs are locked out). Press ▶ Start VCClient here to reopen it in connectable mode.";
            }
        }

        cb.SelectedIndexChanged += (s, e) =>
        {
            if (filling || cb.SelectedItem is not VcModel m || m.Id == ai.ModelId) return;
            ai.ModelId = m.Id; ai.ModelName = m.Name;
            AiVoiceEffect.DefaultModelId = _s.VcModelId = m.Id; AiVoiceEffect.DefaultModelName = _s.VcModelName = m.Name; _s.Save();
            if (!m.HasIndex && ai["index"] > 0) ai["index"] = 0;
            ChainChanged($"AI voice: {m.Name}");
            ShowEffectParams();
        };
        btnRefresh.Click += (s, e) => Refresh();
        btnGet.Click += (s, e) => OpenUrl(VcDownloadUrl);
        btnStart.Click += async (s, e) =>
        {
            if (!StartVcClient()) return;
            status.ForeColor = Theme.Dim; status.Text = "Starting VCClient... (the very first start downloads its AI files, about 360 MB)";
            for (int t = 0; t < 30 && !box.IsDisposed; t++)
            {
                await Task.Delay(1000);
                try { using var c = new VcClient(AiVoiceEffect.ServerUrl, AiVoiceEffect.Token); await c.InfoAsync(); try { await c.QuietAsync(); } catch { } break; } catch { }
            }
            if (!box.IsDisposed) Refresh();
        };
        btnCfg.Click += (s, e) => { if (EditVcSettings()) Refresh(); };
        BeginInvoke(new Action(Refresh));
        return box;
    }

    static Process[] VcProcesses() =>
        Process.GetProcessesByName("vcclient-server").Concat(Process.GetProcessesByName("vcclient-app")).ToArray();

    /// <summary>
    /// Starts VCClient so TS Voice Forge can use it: its normal window, but on the fixed port with our own token
    /// (opened on its own, VCClient picks a random port and a secret token that no other program can use).
    /// </summary>
    bool StartVcClient()
    {
        var running = VcProcesses();
        if (running.Length > 0)
        {
            var r = MessageBox.Show(this,
                "VCClient is already open, but in its own private mode: it hides its connection from other programs, so TS Voice Forge cannot use it.\n\n" +
                "Close that VCClient and start it again in the connectable mode?\n(Your voices and settings in VCClient are kept.)",
                "AI voice - VCClient", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (r != DialogResult.OK) return false;
            foreach (var p in running) { try { p.CloseMainWindow(); } catch { } }
            Thread.Sleep(1500);
            foreach (var p in VcProcesses()) { try { p.Kill(true); p.WaitForExit(3000); } catch { } }
        }

        var exe = _s.VcExePath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Where is VCClient? Pick vcclient-app.exe or vcclient-server.exe (in the unzipped VCClient folder)",
                Filter = "VCClient|vcclient*.exe|All files|*.*"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            exe = _s.VcExePath = dlg.FileName; _s.Save();
        }
        var dir = Path.GetDirectoryName(exe)!;
        var server = Path.Combine(dir, "vcclient-server.exe");
        if (!File.Exists(server)) { MessageBox.Show(this, "vcclient-server.exe was not found next to\n" + exe + "\n\nPick the exe inside the unzipped VCClient folder (⚙ button)."); return false; }

        // fixed local address + our own token
        if (!Uri.TryCreate(AiVoiceEffect.ServerUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback) uri = new Uri("http://127.0.0.1:18888");
        int port = uri.IsDefaultPort ? 18888 : uri.Port;
        _s.VcUrl = AiVoiceEffect.ServerUrl = $"http://127.0.0.1:{port}";
        if (string.IsNullOrWhiteSpace(_s.VcToken)) _s.VcToken = "tsvf-" + Guid.NewGuid().ToString("N");
        AiVoiceEffect.Token = _s.VcToken;
        _s.Save();
        var gui = Path.Combine(dir, "vcclient-app.exe");
        string args = File.Exists(gui) ? $"--gui --gui-app \"{gui}\" --port {port} --token {_s.VcToken}" : $"--port {port} --token {_s.VcToken}";
        try
        {
            Process.Start(new ProcessStartInfo(server, args) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true });
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not start VCClient:\n" + ex.Message); return false; }
    }

    bool EditVcSettings()
    {
        using var f = new Form
        {
            Text = "AI voice - VCClient connection", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(520, 190), MaximizeBox = false, MinimizeBox = false, BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Ui
        };
        Label L(string t, int y) { var l = new Label { Text = t, Left = 12, Top = y + 3, Width = 110 }; f.Controls.Add(l); return l; }
        L("Address:", 14); var tbUrl = new TextBox { Left = 125, Top = 14, Width = 380, Text = AiVoiceEffect.ServerUrl };
        L("Token:", 46); var tbTok = new TextBox { Left = 125, Top = 46, Width = 380, Text = _s.VcToken, UseSystemPasswordChar = true };
        L("Program:", 78); var tbExe = new TextBox { Left = 125, Top = 78, Width = 300, Text = _s.VcExePath };
        var browse = Theme.Btn("Browse...", (s, e) =>
        {
            using var dlg = new OpenFileDialog { Filter = "VCClient|vcclient*.exe;*.exe|All files|*.*" };
            if (dlg.ShowDialog(f) == DialogResult.OK) tbExe.Text = dlg.FileName;
        }, 75); browse.SetBounds(430, 76, 75, 26);
        var note = new Label { Left = 12, Top = 112, Width = 495, Height = 34, ForeColor = Theme.Dim, Text = "Default address: http://127.0.0.1:18888. A token is only needed if VCClient was started with --token." };
        var ok = Theme.Btn("OK", null, 80); ok.DialogResult = DialogResult.OK; ok.SetBounds(336, 152, 80, 28);
        var cancel = Theme.Btn("Cancel", null, 80); cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(425, 152, 80, 28);
        f.Controls.AddRange(new Control[] { tbUrl, tbTok, tbExe, browse, note, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        Theme.Style(f);
        if (f.ShowDialog(this) != DialogResult.OK) return false;
        var url = tbUrl.Text.Trim();
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "http://" + url;
        _s.VcUrl = AiVoiceEffect.ServerUrl = url.TrimEnd('/');
        _s.VcToken = tbTok.Text.Trim(); AiVoiceEffect.Token = _s.VcToken;
        _s.VcExePath = tbExe.Text.Trim();
        _s.Save();
        AiVoiceEffect.ClearCache();
        SchedulePreview();
        return true;
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Message for a failed render (AI voice problems are explained, others shown as-is).</summary>
    static string RenderError(Exception ex)
    {
        while (ex is AggregateException { InnerException: not null } ag) ex = ag.InnerException!;
        return ex is VcException ? ex.Message : "Effects failed: " + ex.Message;
    }
}
