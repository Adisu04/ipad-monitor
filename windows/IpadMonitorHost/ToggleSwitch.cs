using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace IpadMonitorHost;

/// <summary>An on/off slider (looks like the iPad switch). Behaves like a CheckBox.</summary>
sealed class ToggleSwitch : CheckBox
{
    public Color OnColor { get; set; } = Color.FromArgb(52, 199, 89);
    public Color OffColor { get; set; } = Color.FromArgb(200, 200, 204);
    public Color NeutralColor { get; set; } = Color.FromArgb(0, 122, 255);

    /// <summary>When true, "on" and "off" look the same (for a two-way choice like left/right).</summary>
    public bool Neutral { get; set; }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        Cursor = Cursors.Hand;
        Padding = new Padding(0);
    }

    int TrackHeight => (int)Math.Round(Font.Height * 1.25);
    int TrackWidth => TrackHeight * 2 - 4;

    public override Size GetPreferredSize(Size proposedSize)
    {
        int textWidth = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width + 8;
        return new Size(TrackWidth + textWidth + 2, Math.Max(TrackHeight, Font.Height) + 4);
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Size = GetPreferredSize(Size.Empty); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Size = GetPreferredSize(Size.Empty); }
    protected override void OnCreateControl() { base.OnCreateControl(); Size = GetPreferredSize(Size.Empty); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int h = TrackHeight, w = TrackWidth;
        int y = (Height - h) / 2;
        var track = new Rectangle(1, y, w, h);
        Color fill = !Enabled ? Color.Gainsboro : Neutral ? NeutralColor : Checked ? OnColor : OffColor;
        using (var path = Rounded(track, h / 2))
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);

        int knob = h - 4;
        int kx = Checked ? track.Right - knob - 2 : track.Left + 2;
        using (var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
            g.FillEllipse(shadow, kx, y + 3, knob, knob);
        using (var white = new SolidBrush(Color.White))
            g.FillEllipse(white, kx, y + 2, knob, knob);

        if (!string.IsNullOrEmpty(Text))
        {
            var textRect = new Rectangle(track.Right + 8, 0, Width - track.Right - 8, Height);
            TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? ForeColor : SystemColors.GrayText,
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, new Rectangle(0, 0, Width, Height));
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }
}
