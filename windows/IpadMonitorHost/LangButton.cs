using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace IpadMonitorHost;

/// <summary>Small rounded square showing the current language (CZ / EN); click to switch.</summary>
sealed class LangButton : Control
{
    public Color BorderColor { get; set; } = Color.Gray;
    public Color HoverColor { get; set; } = Color.DimGray;
    bool hover;

    public LangButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        Font = new Font("Segoe UI Semibold", 9f);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int s = (int)Math.Round(Font.Height * 1.9);
        return new Size(s, s);
    }

    protected override void OnCreateControl() { base.OnCreateControl(); Size = GetPreferredSize(Size.Empty); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Space or Keys.Enter) OnClick(EventArgs.Empty); base.OnKeyDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        int d = Math.Max(6, Height / 3);
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        if (hover) using (var b = new SolidBrush(HoverColor)) g.FillPath(b, path);
        using (var pen = new Pen(BorderColor, Focused ? 2f : 1.5f)) g.DrawPath(pen, path);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
