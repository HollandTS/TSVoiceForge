using System.Drawing.Drawing2D;

namespace TSVoiceForge.UI;

/// <summary>
/// Waveform editor: drag to select, drag the green In / red Out flags, wheel to zoom,
/// Shift+wheel or the scrollbar to pan, double-click to select all.
/// </summary>
public class WaveformView : Control
{
    float[] _data = Array.Empty<float>();
    float[]? _ghost;
    int _rate = 44100;
    double _spp = 100;   // samples per pixel
    double _offset;      // first visible sample
    readonly HScrollBar _scroll = new() { Dock = DockStyle.Bottom, Height = 14 };

    public int SelStart { get; private set; } = -1;
    public int SelEnd { get; private set; } = -1;
    public int InPoint { get; set; } = -1;
    public int OutPoint { get; set; } = -1;
    public int Playhead { get; set; } = -1;
    public int CursorSample { get; private set; }
    public bool LiveMode { get; set; }
    public string Overlay { get; set; } = "";
    public bool HasSelection => SelStart >= 0 && SelEnd > SelStart;

    public event Action? SelectionChanged;
    public event Action? MarkersChanged;
    /// <summary>Raised just before the user starts dragging a flag (for undo).</summary>
    public event Action? MarkersChanging;
    /// <summary>Linear gain the waveform is drawn with (the line's volume setting).</summary>
    public float DisplayGain { get; set; } = 1f;
    /// <summary>Sample position of the original sound's length (dashed reference line), -1 = none.</summary>
    public int RefSample { get; set; } = -1;
    /// <summary>Seconds visible while recording (the max take length).</summary>
    public double LiveWindowSeconds { get; set; } = 3;

    static readonly Color Bg = Color.FromArgb(14, 18, 14);
    static readonly Color Wave = Color.FromArgb(70, 220, 90);
    static readonly Color WaveDim = Color.FromArgb(40, 110, 50);
    static readonly Color GhostCol = Color.FromArgb(110, 230, 170, 60);
    static readonly Color SelCol = Color.FromArgb(70, 80, 160, 255);
    static readonly Color Grid = Color.FromArgb(32, 44, 32);

    public WaveformView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Bg;
        Controls.Add(_scroll);
        _scroll.Scroll += (s, e) => { _offset = _scroll.Value; Invalidate(); };
    }

    public float[] Data => _data;
    public int Rate => _rate;

    public void SetData(float[] data, int rate, bool keepView = false)
    {
        _data = data ?? Array.Empty<float>();
        _rate = rate;
        if (!keepView) { ClearSelection(); InPoint = OutPoint = -1; Fit(); }
        else
        {
            if (InPoint > _data.Length) InPoint = -1;
            if (OutPoint > _data.Length) OutPoint = -1;
            if (SelEnd > _data.Length) { SelStart = SelEnd = -1; }
            ClampView();
        }
        Invalidate();
    }

    /// <summary>A second waveform drawn behind (the processed result).</summary>
    public void SetGhost(float[]? ghost) { _ghost = ghost; Invalidate(); }

    public void Fit()
    {
        int w = Math.Max(1, Width);
        _spp = Math.Max(1, (double)Math.Max(_data.Length, (int)(_rate * 1.5)) / w);
        _offset = 0;
        ClampView();
    }

    public void ShowEnd()
    {
        int w = Math.Max(1, Width);
        double needed = Math.Max(_rate * LiveWindowSeconds, _data.Length) / w;
        _spp = needed;
        _offset = Math.Max(0, _data.Length - _spp * w);
        ClampView();
        Invalidate();
    }

    public void Zoom(double factor, int anchorX)
    {
        double anchorSample = _offset + anchorX * _spp;
        _spp = Math.Clamp(_spp * factor, 0.05, Math.Max(1, _data.Length / (double)Math.Max(1, Width)) * 1.2 + 1);
        _offset = anchorSample - anchorX * _spp;
        ClampView();
        Invalidate();
    }

    void ClampView()
    {
        double visible = _spp * Math.Max(1, Width);
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _data.Length - visible));
        _scroll.Minimum = 0;
        _scroll.Maximum = Math.Max(0, _data.Length);
        _scroll.LargeChange = Math.Max(1, (int)visible);
        _scroll.SmallChange = Math.Max(1, (int)(visible / 20));
        _scroll.Value = (int)Math.Clamp(_offset, 0, Math.Max(0, _scroll.Maximum - _scroll.LargeChange + 1));
        _scroll.Visible = visible < _data.Length;
    }

    int XToSample(int x) => (int)Math.Clamp(_offset + x * _spp, 0, _data.Length);
    float SampleToX(double s) => (float)((s - _offset) / _spp);

    public void ClearSelection() { SelStart = SelEnd = -1; SelectionChanged?.Invoke(); Invalidate(); }
    public void SelectAll() { SelStart = 0; SelEnd = _data.Length; SelectionChanged?.Invoke(); Invalidate(); }
    public void SetSelection(int s, int e) { SelStart = Math.Max(0, s); SelEnd = Math.Min(_data.Length, e); SelectionChanged?.Invoke(); Invalidate(); }

    // ---------------------------------------------------------------- mouse

    enum Drag { None, Select, In, Out }
    Drag _drag;
    int _dragAnchor;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (_data.Length == 0 || LiveMode) return;
        int s = XToSample(e.X);
        if (InPoint >= 0 && Math.Abs(SampleToX(InPoint) - e.X) < 6 && e.Y < 22) { MarkersChanging?.Invoke(); _drag = Drag.In; return; }
        if (OutPoint >= 0 && Math.Abs(SampleToX(OutPoint) - e.X) < 6 && e.Y < 22) { MarkersChanging?.Invoke(); _drag = Drag.Out; return; }
        if (e.Button == MouseButtons.Left)
        {
            if ((ModifierKeys & Keys.Shift) != 0 && HasSelection)
            {
                _dragAnchor = Math.Abs(s - SelStart) < Math.Abs(s - SelEnd) ? SelEnd : SelStart;
            }
            else _dragAnchor = s;
            _drag = Drag.Select;
            CursorSample = s;
            SelStart = SelEnd = -1;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_data.Length == 0) return;
        int s = XToSample(e.X);
        bool nearFlag = (InPoint >= 0 && Math.Abs(SampleToX(InPoint) - e.X) < 6 && e.Y < 22) || (OutPoint >= 0 && Math.Abs(SampleToX(OutPoint) - e.X) < 6 && e.Y < 22);
        base.Cursor = nearFlag || _drag is Drag.In or Drag.Out ? Cursors.SizeWE : Cursors.IBeam;
        switch (_drag)
        {
            case Drag.Select:
                if (Math.Abs(s - _dragAnchor) > _spp * 2) { SelStart = Math.Min(s, _dragAnchor); SelEnd = Math.Max(s, _dragAnchor); }
                Invalidate(); break;
            case Drag.In: InPoint = Math.Min(s, OutPoint >= 0 ? OutPoint - 1 : s); Invalidate(); break;
            case Drag.Out: OutPoint = Math.Max(s, InPoint + 1); Invalidate(); break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_drag == Drag.Select) SelectionChanged?.Invoke();
        if (_drag is Drag.In or Drag.Out) MarkersChanged?.Invoke();
        _drag = Drag.None;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (!LiveMode) SelectAll(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Shift) != 0)
        {
            _offset -= Math.Sign(e.Delta) * _spp * Width / 8;
            ClampView(); Invalidate();
        }
        else Zoom(e.Delta > 0 ? 0.8 : 1.25, e.X);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampView(); }

    // ---------------------------------------------------------------- paint

    protected override void OnPaint(PaintEventArgs pe)
    {
        var g = pe.Graphics;
        g.Clear(Bg);
        int w = Width, h = Height - (_scroll.Visible ? _scroll.Height : 0);
        int top = 18, waveH = h - top;
        float mid = top + waveH / 2f;
        using var font = new Font("Segoe UI", 8f);

        // dB grid at -6 / -12 / -24
        using (var gp = new Pen(Grid))
        {
            foreach (var db in new[] { 0.5f, 0.25f, 0.0625f })
            {
                g.DrawLine(gp, 0, mid - db * waveH / 2, w, mid - db * waveH / 2);
                g.DrawLine(gp, 0, mid + db * waveH / 2, w, mid + db * waveH / 2);
            }
            g.DrawLine(gp, 0, mid, w, mid);
        }

        // Time ruler
        using (var rb = new SolidBrush(Color.FromArgb(24, 30, 24))) g.FillRectangle(rb, 0, 0, w, top);
        double secPerPx = _spp / _rate;
        double step = new[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10 }.FirstOrDefault(s => s / secPerPx > 70, 10);
        double t0 = Math.Floor(_offset / _rate / step) * step;
        using (var tp = new Pen(Color.FromArgb(70, 90, 70)))
        using (var tb = new SolidBrush(Color.FromArgb(140, 170, 140)))
            for (double t = t0; ; t += step)
            {
                float x = SampleToX(t * _rate);
                if (x > w) break;
                if (x < 0) continue;
                g.DrawLine(tp, x, top - 5, x, top);
                g.DrawString(t.ToString(step < 0.1 ? "0.00" : "0.0") + "s", font, tb, x + 2, 1);
            }

        // Selection
        if (HasSelection)
        {
            float x0 = SampleToX(SelStart), x1 = SampleToX(SelEnd);
            using var sb = new SolidBrush(SelCol);
            g.FillRectangle(sb, x0, top, Math.Max(1, x1 - x0), waveH);
        }

        // Dim outside In/Out
        if (InPoint >= 0 || OutPoint >= 0)
        {
            using var dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            if (InPoint >= 0) g.FillRectangle(dim, 0, top, Math.Max(0, SampleToX(InPoint)), waveH);
            if (OutPoint >= 0) { float x = SampleToX(OutPoint); g.FillRectangle(dim, x, top, Math.Max(0, w - x), waveH); }
        }

        if (_ghost != null) DrawWave(g, _ghost, GhostCol, mid, waveH, w);
        DrawWave(g, _data, _ghost != null ? WaveDim : Wave, mid, waveH, w);

        // Clip indicators
        // Flags
        void Flag(int s, Color c, string label)
        {
            if (s < 0) return;
            float x = SampleToX(s);
            using var p = new Pen(c, 2);
            g.DrawLine(p, x, top, x, h);
            using var b = new SolidBrush(c);
            g.FillPolygon(b, new[] { new PointF(x - 6, 2), new PointF(x + 6, 2), new PointF(x + 6, 14), new PointF(x, 20), new PointF(x - 6, 14) });
            using var tb = new SolidBrush(Color.Black);
            g.DrawString(label, font, tb, x - 4, 2);
        }
        if (RefSample > 0)
        {
            float x = SampleToX(RefSample);
            using var p = new Pen(Color.FromArgb(150, 230, 170, 60)) { DashStyle = DashStyle.Dash };
            g.DrawLine(p, x, top, x, h);
            using var rb2 = new SolidBrush(Color.FromArgb(200, 230, 170, 60));
            g.DrawString("original length", font, rb2, x + 3, h - 16);
        }
        Flag(InPoint, Color.FromArgb(80, 230, 90), "I");
        Flag(OutPoint, Color.FromArgb(240, 80, 70), "O");

        if (Playhead >= 0)
        {
            float x = SampleToX(Playhead);
            using var p = new Pen(Color.Gold, 1.5f);
            g.DrawLine(p, x, top, x, h);
        }
        else if (!LiveMode && _data.Length > 0)
        {
            float x = SampleToX(CursorSample);
            using var p = new Pen(Color.FromArgb(150, 255, 255, 255)) { DashStyle = DashStyle.Dot };
            g.DrawLine(p, x, top, x, h);
        }

        using (var ib = new SolidBrush(Color.FromArgb(170, 200, 170)))
        {
            string info = _data.Length == 0 ? "No audio yet - press Record (R) or drop a WAV file here"
                : $"{_data.Length / (double)_rate:0.00}s" + (HasSelection ? $"   selection {(SelEnd - SelStart) / (double)_rate:0.000}s" : "");
            var sz = g.MeasureString(info, font);
            g.DrawString(info, font, ib, w - sz.Width - 4, top + 2);
            if (Overlay.Length > 0)
            {
                using var big = new Font("Segoe UI Semibold", 13f);
                var s2 = g.MeasureString(Overlay, big);
                g.DrawString(Overlay, big, Brushes.White, (w - s2.Width) / 2, top + 8);
            }
        }
        if (Focused) { using var fp = new Pen(Color.FromArgb(60, 90, 160, 90)); g.DrawRectangle(fp, 0, 0, w - 1, h - 1); }
    }

    void DrawWave(Graphics g, float[] data, Color col, float mid, int waveH, int w)
    {
        if (data.Length == 0) return;
        using var pen = new Pen(col);
        float gm = ReferenceEquals(data, _data) ? DisplayGain : 1f;
        float half = waveH / 2f - 2;
        if (_spp <= 1.5)
        {
            var pts = new List<PointF>();
            for (int x = 0; x < w; x++)
            {
                int s = (int)(_offset + x * _spp);
                if (s >= data.Length) break;
                pts.Add(new PointF(x, mid - Math.Clamp(data[s] * gm, -1, 1) * half));
            }
            if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
            return;
        }
        using var clip = new Pen(Color.OrangeRed);
        for (int x = 0; x < w; x++)
        {
            int s0 = (int)(_offset + x * _spp), s1 = (int)(_offset + (x + 1) * _spp);
            if (s0 >= data.Length) break;
            s1 = Math.Min(s1, data.Length);
            float mn = 0, mx = 0;
            for (int i = s0; i < s1; i++) { float v = data[i] * gm; if (v < mn) mn = v; if (v > mx) mx = v; }
            bool clipped = mx >= 0.999f || mn <= -0.999f;
            g.DrawLine(clipped ? clip : pen, x, mid - Math.Clamp(mx, -1, 1) * half, x, mid - Math.Clamp(mn, -1, 1) * half + 1);
        }
    }
}
