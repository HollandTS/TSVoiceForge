namespace TSVoiceForge.UI;

public static class Theme
{
    public static readonly Color Back = Color.FromArgb(24, 28, 24);
    public static readonly Color Panel = Color.FromArgb(32, 38, 32);
    public static readonly Color Panel2 = Color.FromArgb(42, 50, 42);
    public static readonly Color Text = Color.FromArgb(222, 232, 220);
    public static readonly Color Dim = Color.FromArgb(150, 165, 150);
    public static readonly Color Accent = Color.FromArgb(84, 214, 96);
    public static readonly Color Gold = Color.FromArgb(240, 196, 80);
    public static readonly Color Red = Color.FromArgb(226, 64, 58);
    public static readonly Font Ui = new("Segoe UI", 9f);
    public static readonly Font UiBold = new("Segoe UI Semibold", 9.5f);
    public static readonly Font Title = new("Segoe UI Semibold", 13f);

    public static Button Btn(string text, EventHandler? click = null, int width = 0, string? tip = null, ToolTip? tt = null)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = Panel2, ForeColor = Text, Font = Ui,
            AutoSize = width == 0, Height = 28, Margin = new Padding(2), Cursor = Cursors.Hand, UseVisualStyleBackColor = false
        };
        if (width > 0) b.Width = width;
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 85, 70);
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 74, 58);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(40, 120, 50);
        if (click != null) b.Click += click;
        if (tip != null && tt != null) tt.SetToolTip(b, tip);
        return b;
    }

    public static Label Lbl(string text, bool bold = false, Color? color = null) => new()
    {
        Text = text, AutoSize = true, ForeColor = color ?? Text, Font = bold ? UiBold : Ui, Margin = new Padding(3, 7, 3, 3)
    };

    public static void Style(Control root)
    {
        foreach (Control c in root.Controls)
        {
            switch (c)
            {
                case TextBox t: t.BackColor = Panel2; t.ForeColor = Text; t.BorderStyle = BorderStyle.FixedSingle; break;
                case ComboBox cb: cb.BackColor = Panel2; cb.ForeColor = Text; cb.FlatStyle = FlatStyle.Flat; break;
                case ListView lv: lv.BackColor = Panel; lv.ForeColor = Text; lv.BorderStyle = BorderStyle.None; break;
                case CheckedListBox cl: cl.BackColor = Panel; cl.ForeColor = Text; cl.BorderStyle = BorderStyle.None; break;
                case ListBox lb: lb.BackColor = Panel; lb.ForeColor = Text; lb.BorderStyle = BorderStyle.None; break;
                case CheckBox ck: ck.ForeColor = Text; break;
                case RadioButton rb: rb.ForeColor = Text; break;
                case RichTextBox r: r.BackColor = Panel; r.ForeColor = Text; r.BorderStyle = BorderStyle.None; break;
                case NumericUpDown n: n.BackColor = Panel2; n.ForeColor = Text; break;
            }
            if (c.HasChildren) Style(c);
        }
    }
}

/// <summary>Horizontal input meter with peak hold and clip light.</summary>
public class LevelMeter : Control
{
    float _level, _hold;
    int _holdTicks;
    public bool Clip { get; set; }

    public LevelMeter()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 16;
    }

    public void SetLevel(float peak)
    {
        _level = peak;
        if (peak >= _hold) { _hold = peak; _holdTicks = 30; }
        else if (--_holdTicks < 0) _hold *= 0.95f;
        Invalidate();
    }

    static float Pos(float v)
    {
        double db = 20 * Math.Log10(Math.Max(v, 1e-5));
        return (float)Math.Clamp((db + 60) / 60, 0, 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.FromArgb(12, 14, 12));
        int w = Width - 22, h = Height;
        float p = Pos(_level) * w;
        using (var gb = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, w), h), Color.FromArgb(40, 180, 60), Color.FromArgb(230, 60, 40), 0f))
        {
            var blend = new System.Drawing.Drawing2D.ColorBlend
            {
                Colors = new[] { Color.FromArgb(40, 180, 60), Color.FromArgb(120, 220, 60), Color.FromArgb(240, 210, 60), Color.FromArgb(230, 60, 40) },
                Positions = new[] { 0f, 0.7f, 0.9f, 1f }
            };
            gb.InterpolationColors = blend;
            g.FillRectangle(gb, 0, 2, p, h - 4);
        }
        float hp = Pos(_hold) * w;
        g.FillRectangle(Brushes.White, hp - 1, 1, 2, h - 2);
        using var tick = new Pen(Color.FromArgb(70, 255, 255, 255));
        foreach (var db in new[] { -48, -36, -24, -12, -6, -3 })
        {
            float x = (db + 60) / 60f * w;
            g.DrawLine(tick, x, h - 4, x, h);
        }
        using var cb = new SolidBrush(Clip ? Theme.Red : Color.FromArgb(50, 30, 30));
        g.FillRectangle(cb, Width - 20, 1, 19, h - 2);
        using var f = new Font("Segoe UI", 6.5f, FontStyle.Bold);
        g.DrawString("CLIP", f, Brushes.White, Width - 21, 2);
    }
}
