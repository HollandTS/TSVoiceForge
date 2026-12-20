using System.Drawing.Drawing2D;
using TSVoiceForge.Audio;

namespace TSVoiceForge.UI;

/// <summary>
/// Visual denoiser: shows the noise profile and the voice spectrum, with a draggable threshold
/// line (everything under it is removed across the whole line), plus a level graph with a
/// draggable gate line that silences the quiet parts between words.
/// </summary>
public class DenoiseDialog : Form
{
    readonly float[] _x;
    readonly int _rate;
    readonly Player _player;
    readonly string _outDev;
    readonly (int s, int e) _sel;

    readonly double[] _avg, _loud;   // internal dB per bin
    double[]? _profile;              // internal dB per bin
    string _profileSource = "";
    readonly double[] _env;          // dBFS per 10 ms
    readonly int _envWin;

    double _flatDbfs = -70;          // flat threshold
    double _offset = 6;              // follow-the-noise offset
    double _gateDbfs = -50;
    float[]? _preview;
    int _previewFor = -1, _version;

    readonly Canvas _spec = new(), _lvl = new();
    readonly RadioButton _rbFlat, _rbFollow;
    readonly CheckBox _chkGate, _chkRemember;
    readonly TrackBar _tbRed;
    readonly Label _lblRed, _lblInfo, _lblStatus;

    public float[]? Result { get; private set; }
    public double[]? LearnedProfile { get; private set; }
    public double ReductionDb => _tbRed.Value;

    const double DbTop = 0, DbBot = -110, FMin = 40;
    double FMax => _rate / 2.0;

    sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.FromArgb(14, 18, 14); }
    }

    public DenoiseDialog(float[] clip, int rate, int selStart, int selEnd, NoiseReducer current, double reductionDb, Player player, string outDevice)
    {
        _x = clip; _rate = rate; _player = player; _outDev = outDevice; _sel = (selStart, selEnd);
        Text = "🧽 Denoiser - remove everything under the line";
        Width = 1100; Height = 720; MinimumSize = new Size(800, 560);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = Theme.Ui;
        KeyPreview = true;

        (_avg, _loud) = NoiseReducer.Spectrum(_x);
        _envWin = Math.Max(1, rate / 100);
        _env = DspUtil.EnvelopeDb(_x, _envWin);

        // noise profile: selection > learned profile > quietest parts
        if (selEnd - selStart >= rate / 10)
        {
            var nr = new NoiseReducer(); nr.LearnProfile(_x[selStart..selEnd], rate);
            _profile = nr.Profile; _profileSource = $"your selection ({(selEnd - selStart) / (double)rate:0.00} s)";
        }
        else if (current.Profile != null && current.ProfileRate == rate)
        { _profile = current.Profile; _profileSource = "the learned noise profile"; }
        else UseAutoProfile();

        // ---- layout
        _lblInfo = new Label { Dock = DockStyle.Top, Height = 44, ForeColor = Theme.Dim, Padding = new Padding(8, 6, 8, 0) };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 84, BackColor = Theme.Panel, Padding = new Padding(6, 6, 6, 0), WrapContents = true };
        _lblStatus = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Dim, BackColor = Theme.Panel, Padding = new Padding(8, 3, 0, 0) };

        _rbFlat = new RadioButton { Text = "Flat line", AutoSize = true, Checked = true, Margin = new Padding(3, 6, 3, 0) };
        _rbFollow = new RadioButton { Text = "Follow the noise shape", AutoSize = true, Margin = new Padding(3, 6, 12, 0) };
        _rbFlat.CheckedChanged += (s, e) => Changed();
        _lblRed = Theme.Lbl("Reduction 18 dB"); _lblRed.MinimumSize = new Size(110, 0);
        _tbRed = new TrackBar { Minimum = 3, Maximum = 60, Value = (int)Math.Clamp(reductionDb, 3, 60), Width = 160, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Margin = new Padding(0, 4, 10, 0) };
        _tbRed.ValueChanged += (s, e) => Changed();
        _chkGate = new CheckBox { Text = "Level gate (lower graph)", AutoSize = true, Margin = new Padding(3, 6, 10, 0) };
        _chkGate.CheckedChanged += (s, e) => Changed();
        _chkRemember = new CheckBox { Text = "Remember this noise for ✨ Reduce noise / auto noise-reduce", AutoSize = true, Checked = true, Margin = new Padding(3, 6, 10, 0) };
        var tip = new ToolTip();
        tip.SetToolTip(_rbFlat, "One horizontal threshold: every frequency quieter than the line is removed.");
        tip.SetToolTip(_rbFollow, "The threshold follows the noise profile's shape (hum and hiss peaks get a higher line). Drag to move it up/down.");
        tip.SetToolTip(_tbRed, "How much quieter the removed parts get. 18-30 dB is natural; 60 = gone.");

        bottom.Controls.Add(Theme.Lbl("Threshold:", true, Theme.Accent));
        bottom.Controls.Add(_rbFlat); bottom.Controls.Add(_rbFollow);
        bottom.Controls.Add(_lblRed); bottom.Controls.Add(_tbRed);
        bottom.Controls.Add(_chkGate);
        var auto = Theme.Btn("Noise = quietest parts", (s, e) => { UseAutoProfile(); PlaceDefaultLine(); Changed(); }, 0, "Guess the noise from the quietest 15% of the line instead of your selection.", tip);
        bottom.Controls.Add(auto);
        bottom.SetFlowBreak(auto, true);
        bottom.Controls.Add(Theme.Btn("▶ Before", (s, e) => Play(false), 90));
        bottom.Controls.Add(Theme.Btn("▶ After", (s, e) => Play(true), 90));
        bottom.Controls.Add(Theme.Btn("■", (s, e) => _player.Stop(), 34));
        bottom.Controls.Add(_chkRemember);
        var ok = Theme.Btn("✔ Apply to the whole line", (s, e) => Apply(), 0);
        ok.BackColor = Color.FromArgb(30, 90, 40); ok.Font = Theme.UiBold;
        bottom.Controls.Add(ok);
        bottom.Controls.Add(Theme.Btn("Cancel", (s, e) => { _player.Stop(); DialogResult = DialogResult.Cancel; }, 80));

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 5, BackColor = Theme.Back };
        _spec.Dock = DockStyle.Fill; _lvl.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(_spec); split.Panel2.Controls.Add(_lvl);
        Controls.Add(split);
        Controls.Add(_lblInfo);
        Controls.Add(bottom);
        Controls.Add(_lblStatus);
        Theme.Style(this);
        Load += (s, e) => { split.SplitterDistance = (int)(split.Height * 0.62); };

        _spec.Paint += PaintSpectrum;
        _spec.MouseDown += SpecMouse; _spec.MouseMove += (s, e) => { if (e.Button == MouseButtons.Left) SpecMouse(s, e); else HoverSpec(e); };
        _lvl.Paint += PaintLevel;
        _lvl.MouseDown += LvlMouse; _lvl.MouseMove += (s, e) => { if (e.Button == MouseButtons.Left) LvlMouse(s, e); };
        _spec.Cursor = _lvl.Cursor = Cursors.SizeNS;

        PlaceDefaultLine();
        var sortedEnv = _env.OrderBy(v => v).ToArray();
        _gateDbfs = Math.Clamp(sortedEnv.Length > 0 ? sortedEnv[(int)(sortedEnv.Length * 0.1)] + 8 : -50, -80, -10);
        Changed();
        FormClosing += (s, e) => _player.Stop();
    }

    void UseAutoProfile()
    {
        var nr = new NoiseReducer(); nr.LearnProfileAuto(_x, _rate);
        _profile = nr.Profile; _profileSource = "the quietest parts of the line";
    }

    void PlaceDefaultLine()
    {
        if (_profile == null) return;
        int k0 = BinOf(100), k1 = BinOf(Math.Min(8000, FMax * 0.9));
        double mx = -200;
        for (int k = k0; k <= k1; k++) mx = Math.Max(mx, Smooth(_profile, k) + NoiseReducer.DbfsOffset);
        _flatDbfs = Math.Clamp(mx + 3, DbBot + 5, DbTop - 5);
        _offset = 6;
    }

    static double Smooth(double[] a, int k)
    {
        double acc = 0; int n = 0;
        for (int j = Math.Max(0, k - 2); j <= Math.Min(a.Length - 1, k + 2); j++) { acc += a[j]; n++; }
        return acc / n;
    }

    int Bins => NoiseReducer.Size / 2 + 1;
    int BinOf(double f) => Math.Clamp((int)Math.Round(f * NoiseReducer.Size / _rate), 0, Bins - 1);

    double ThresholdDbfs(int k) => _rbFollow.Checked && _profile != null ? _profile[k] + NoiseReducer.DbfsOffset + _offset : _flatDbfs;

    void Changed()
    {
        _version++;
        _lblRed.Text = $"Reduction {_tbRed.Value} dB";
        string line = _rbFollow.Checked ? $"noise shape {_offset:+0;-0} dB" : $"{_flatDbfs:0} dBFS";
        _lblInfo.Text = $"Noise profile from {_profileSource}  (orange).  Green = your voice (loud parts), dim = average.\n" +
                        $"DRAG the red line: every frequency under it is reduced by {_tbRed.Value} dB in the whole line ({line}).  " +
                        (_chkGate.Checked ? $"Gate: parts quieter than {_gateDbfs:0} dBFS are silenced." : "Tick 'Level gate' to also silence the gaps (drag the blue line below).");
        _spec.Invalidate(); _lvl.Invalidate();
    }

    // ---------------------------------------------------------------- processing

    float[] Process()
    {
        var nr = new NoiseReducer { ReductionDb = _tbRed.Value };
        var thr = new double[Bins];
        for (int k = 0; k < Bins; k++) thr[k] = ThresholdDbfs(k) - NoiseReducer.DbfsOffset;
        nr.ThresholdDb = thr;
        var y = nr.Process(_x, _rate);
        if (_chkGate.Checked)
        {
            var g = new GateEffect();
            g["thr"] = _gateDbfs; g["range"] = _tbRed.Value; g["hold"] = 60;
            y = g.Process(y, _rate);
        }
        return y;
    }

    async void Play(bool after)
    {
        _player.Stop();
        float[] y = _x;
        if (after)
        {
            if (_preview == null || _previewFor != _version)
            {
                _lblStatus.Text = "Processing...";
                int v = _version;
                _preview = await Task.Run(Process);
                _previewFor = v;
            }
            y = _preview;
        }
        try { _player.Play(y, _rate, _outDev, 0, -1, "denoise"); _lblStatus.Text = after ? "Playing the cleaned line" : "Playing the line as it is now"; }
        catch (Exception ex) { _lblStatus.Text = "Playback failed: " + ex.Message; }
    }

    async void Apply()
    {
        _player.Stop();
        Cursor = Cursors.WaitCursor;
        Result = _preview != null && _previewFor == _version ? _preview : await Task.Run(Process);
        if (_chkRemember.Checked) LearnedProfile = _profile;
        Cursor = Cursors.Default;
        DialogResult = DialogResult.OK;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Space) { if (_player.IsPlaying) _player.Stop(); else Play(true); return true; }
        if (keyData == Keys.Escape) { _player.Stop(); DialogResult = DialogResult.Cancel; return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ---------------------------------------------------------------- spectrum graph

    Rectangle Plot(Control c) => new(46, 8, Math.Max(10, c.Width - 56), Math.Max(10, c.Height - 30));
    float XOfF(Rectangle r, double f) => (float)(r.Left + Math.Log(Math.Max(f, FMin) / FMin) / Math.Log(FMax / FMin) * r.Width);
    double FOfX(Rectangle r, float x) => FMin * Math.Pow(FMax / FMin, Math.Clamp((x - r.Left) / (double)r.Width, 0, 1));
    float YOfDb(Rectangle r, double db) => (float)(r.Top + (DbTop - Math.Clamp(db, DbBot, DbTop)) / (DbTop - DbBot) * r.Height);
    double DbOfY(Rectangle r, float y) => DbTop - (y - r.Top) / (double)r.Height * (DbTop - DbBot);

    void PaintSpectrum(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = Plot(_spec);
        using var font = new Font("Segoe UI", 8f);
        using var grid = new Pen(Color.FromArgb(34, 46, 34));
        using var txt = new SolidBrush(Color.FromArgb(140, 170, 140));
        for (double db = DbTop; db >= DbBot; db -= 10)
        {
            float y = YOfDb(r, db);
            g.DrawLine(grid, r.Left, y, r.Right, y);
            g.DrawString($"{db:0}", font, txt, 4, y - 7);
        }
        foreach (var f in new[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 })
        {
            if (f > FMax) break;
            float x = XOfF(r, f);
            g.DrawLine(grid, x, r.Top, x, r.Bottom);
            g.DrawString(f >= 1000 ? $"{f / 1000}k" : $"{f}", font, txt, x - 8, r.Bottom + 3);
        }
        g.DrawString("Hz", font, txt, r.Right - 14, r.Bottom + 3);

        // red area under the threshold
        var th = Curve(r, k => ThresholdDbfs(k), false);
        if (th.Length > 1)
        {
            var poly = th.Concat(new[] { new PointF(th[^1].X, r.Bottom), new PointF(th[0].X, r.Bottom) }).ToArray();
            using var fill = new SolidBrush(Color.FromArgb(45, 230, 60, 50));
            g.FillPolygon(fill, poly);
        }
        DrawCurve(g, r, _avg, Color.FromArgb(120, 60, 140, 70), 1f);
        DrawCurve(g, r, _loud, Color.FromArgb(80, 220, 90), 1.4f);
        if (_profile != null) DrawCurve(g, r, _profile, Color.FromArgb(240, 160, 40), 1.8f);
        if (th.Length > 1) { using var tp = new Pen(Color.FromArgb(255, 80, 70), 2.2f); g.DrawLines(tp, th); }

        using var lb = new SolidBrush(Color.FromArgb(200, 255, 120, 110));
        float ly = YOfDb(r, _rbFollow.Checked && _profile != null ? ThresholdDbfs(BinOf(1000)) : _flatDbfs);
        g.DrawString("removed below this line  ↕ drag", font, lb, r.Left + 6, Math.Max(r.Top, ly - 16));
        if (_hover.Length > 0) { using var hb = new SolidBrush(Color.FromArgb(200, 200, 220, 200)); g.DrawString(_hover, font, hb, r.Right - 130, r.Top + 2); }
    }

    PointF[] Curve(Rectangle r, Func<int, double> dbfsAt, bool smooth)
    {
        var pts = new List<PointF>();
        for (int x = r.Left; x <= r.Right; x += 2)
        {
            double f0 = FOfX(r, x), f1 = FOfX(r, x + 2);
            int k0 = BinOf(f0), k1 = Math.Max(k0, BinOf(f1));
            double v = double.MinValue;
            for (int k = k0; k <= k1; k++) v = Math.Max(v, dbfsAt(k));
            pts.Add(new PointF(x, YOfDb(r, v)));
        }
        return pts.ToArray();
    }

    void DrawCurve(Graphics g, Rectangle r, double[] internalDb, Color c, float w)
    {
        var pts = Curve(r, k => Smooth(internalDb, k) + NoiseReducer.DbfsOffset, true);
        if (pts.Length > 1) { using var p = new Pen(c, w); g.DrawLines(p, pts); }
    }

    string _hover = "";
    void HoverSpec(MouseEventArgs e)
    {
        var r = Plot(_spec);
        _hover = $"{FOfX(r, e.X):0} Hz   {DbOfY(r, e.Y):0} dBFS";
        _spec.Invalidate();
    }

    void SpecMouse(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var r = Plot(_spec);
        double db = Math.Clamp(DbOfY(r, e.Y), DbBot + 2, DbTop - 2);
        if (_rbFollow.Checked && _profile != null)
        {
            int k = BinOf(FOfX(r, e.X));
            _offset = Math.Clamp(db - (_profile[k] + NoiseReducer.DbfsOffset), -20, 60);
        }
        else _flatDbfs = db;
        HoverSpec(e);
        Changed();
    }

    // ---------------------------------------------------------------- level graph

    const double LTop = 0, LBot = -90;
    float YOfL(Rectangle r, double db) => (float)(r.Top + (LTop - Math.Clamp(db, LBot, LTop)) / (LTop - LBot) * r.Height);

    void PaintLevel(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = Plot(_lvl);
        using var font = new Font("Segoe UI", 8f);
        using var grid = new Pen(Color.FromArgb(34, 46, 34));
        using var txt = new SolidBrush(Color.FromArgb(140, 170, 140));
        for (double db = LTop; db >= LBot; db -= 15)
        {
            float y = YOfL(r, db);
            g.DrawLine(grid, r.Left, y, r.Right, y);
            g.DrawString($"{db:0}", font, txt, 4, y - 7);
        }
        double secs = _x.Length / (double)_rate;
        double step = secs > 6 ? 1 : secs > 2 ? 0.5 : 0.1;
        for (double t = 0; t <= secs; t += step)
        {
            float x = (float)(r.Left + t / secs * r.Width);
            g.DrawLine(grid, x, r.Top, x, r.Bottom);
            g.DrawString($"{t:0.0}s", font, txt, x - 8, r.Bottom + 3);
        }
        if (_sel.e - _sel.s > 0)
        {
            using var sb = new SolidBrush(Color.FromArgb(50, 230, 160, 40));
            float x0 = (float)(r.Left + _sel.s / (double)_x.Length * r.Width), x1 = (float)(r.Left + _sel.e / (double)_x.Length * r.Width);
            g.FillRectangle(sb, x0, r.Top, Math.Max(1, x1 - x0), r.Height);
        }
        using (var wp = new Pen(Color.FromArgb(70, 200, 90)))
        using (var dp = new Pen(Color.FromArgb(90, 90, 90)))
            for (int x = 0; x < r.Width; x++)
            {
                int i0 = (int)((long)x * _env.Length / r.Width), i1 = Math.Max(i0 + 1, (int)((long)(x + 1) * _env.Length / r.Width));
                double v = LBot;
                for (int i = i0; i < Math.Min(i1, _env.Length); i++) v = Math.Max(v, _env[i]);
                bool cut = _chkGate.Checked && v < _gateDbfs;
                g.DrawLine(cut ? dp : wp, r.Left + x, r.Bottom, r.Left + x, YOfL(r, v));
            }
        float gy = YOfL(r, _gateDbfs);
        if (_chkGate.Checked)
        {
            using var fill = new SolidBrush(Color.FromArgb(40, 80, 140, 255));
            g.FillRectangle(fill, r.Left, gy, r.Width, r.Bottom - gy);
        }
        using var gp = new Pen(_chkGate.Checked ? Color.FromArgb(90, 160, 255) : Color.FromArgb(90, 90, 120, 160), 2f) { DashStyle = _chkGate.Checked ? DashStyle.Solid : DashStyle.Dash };
        g.DrawLine(gp, r.Left, gy, r.Right, gy);
        using var lb = new SolidBrush(Color.FromArgb(200, 140, 190, 255));
        g.DrawString(_chkGate.Checked ? $"gate {_gateDbfs:0} dBFS: quieter parts are silenced  ↕ drag" : "level gate (off) - tick 'Level gate' to use it", font, lb, r.Left + 6, Math.Max(r.Top, gy - 16));
        if (_sel.e - _sel.s > 0) { using var ob = new SolidBrush(Color.FromArgb(200, 230, 170, 60)); g.DrawString("noise sample", font, ob, (float)(r.Left + _sel.s / (double)_x.Length * r.Width) + 2, r.Top + 2); }
    }

    void LvlMouse(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var r = Plot(_lvl);
        _gateDbfs = Math.Clamp(LTop - (e.Y - r.Top) / (double)r.Height * (LTop - LBot), -80, -10);
        if (!_chkGate.Checked) _chkGate.Checked = true; else Changed();
    }
}
