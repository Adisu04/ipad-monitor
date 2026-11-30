using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace IpadMonitorHost;

/// <summary>A slider that snaps to a fixed list of values and labels each stop underneath.</summary>
sealed class StepSlider : Control
{
    int[] values = { 0 };
    int index;

    public event EventHandler? ValueChanged;
    public Func<int, string> TickText { get; set; } = v => v.ToString();

    public Color TrackColor { get; set; } = Color.Gray;
    public Color FillColor { get; set; } = Color.Beige;
    public Color KnobColor { get; set; } = Color.White;
    public Color TickTextColor { get; set; } = Color.Gray;

    public StepSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public int[] Values
    {
        get => values;
        set { values = value.Length > 0 ? value : new[] { 0 }; index = Math.Clamp(index, 0, values.Length - 1); Invalidate(); }
    }

    public int Value
    {
        get => values[index];
        set => SetIndex(Nearest(value), raise: false);
    }

    int Nearest(int v)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
            if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
        return best;
    }

    void SetIndex(int i, bool raise)
    {
        i = Math.Clamp(i, 0, values.Length - 1);
        if (i == index) return;
        index = i;
        Invalidate();
        if (raise) ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    int Knob => (int)Math.Round(Font.Height * 1.05);
    int Left0 => Knob / 2 + 2;
    int Right0 => Width - Knob / 2 - 2;
    int TrackY => Knob / 2 + 2;
    int StopX(int i) => values.Length == 1 ? Left0 : Left0 + (Right0 - Left0) * i / (values.Length - 1);

    public override Size GetPreferredSize(Size proposedSize) =>
        new(Math.Max(Width, 220), Knob + 6 + Font.Height + 2);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int y = TrackY;
        using (var track = new Pen(TrackColor, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(track, Left0, y, Right0, y);
        int kx = StopX(index);
        if (kx > Left0)
            using (var fill = new Pen(FillColor, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(fill, Left0, y, kx, y);

        for (int i = 0; i < values.Length; i++)
        {
            int x = StopX(i);
            using (var dot = new SolidBrush(i <= index ? FillColor : TrackColor))
                g.FillEllipse(dot, x - 3, y - 3, 6, 6);
            string text = TickText(values[i]);
            var size = TextRenderer.MeasureText(text, Font);
            var color = i == index ? FillColor : TickTextColor;
            TextRenderer.DrawText(g, text, Font, new Point(Math.Clamp(x - size.Width / 2, 0, Width - size.Width), y + Knob / 2 + 4), color,
                                  TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        int k = Knob;
        using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            g.FillEllipse(shadow, kx - k / 2, y - k / 2 + 1, k, k);
        using (var knob = new SolidBrush(KnobColor))
            g.FillEllipse(knob, kx - k / 2, y - k / 2, k, k);
        if (Focused && ShowFocusCues)
            using (var ring = new Pen(FillColor, 1.5f))
                g.DrawEllipse(ring, kx - k / 2 - 2, y - k / 2 - 2, k + 4, k + 4);
    }

    void PickAt(int x)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++)
            if (Math.Abs(StopX(i) - x) < Math.Abs(StopX(best) - x)) best = i;
        SetIndex(best, raise: true);
    }

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) PickAt(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) PickAt(e.X); base.OnMouseMove(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Left or Keys.Down) SetIndex(index - 1, raise: true);
        else if (e.KeyCode is Keys.Right or Keys.Up) SetIndex(index + 1, raise: true);
        base.OnKeyDown(e);
    }
}
