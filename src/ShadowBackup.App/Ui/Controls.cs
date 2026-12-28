using System.Drawing.Drawing2D;

namespace ShadowBackup.App.Ui;

internal enum ButtonKind
{
    Primary,
    Secondary,
    Ghost,
    Danger,
    Dark
}

internal sealed class RoundedButton : Button
{
    private bool _hover;
    private bool _down;
    private ButtonKind _kind = ButtonKind.Secondary;

    public ButtonKind Kind
    {
        get => _kind;
        set { _kind = value; Invalidate(); }
    }

    public int CornerRadius { get; set; } = 8;

    public RoundedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        Font = UiTheme.Font(9.5f, FontStyle.Bold);
        Height = 36;
        Cursor = Cursors.Hand;
    }

    public RoundedButton(ButtonKind kind, string text, int width = 0, int height = 36) : this()
    {
        Kind = kind;
        Text = text;
        if (width > 0) Width = width;
        Height = height;
    }

    private (Color Fill, Color Hover, Color Pressed, Color Border, Color Text, Color DisabledFill, Color DisabledText) Palette()
    {
        return Kind switch
        {
            ButtonKind.Primary => (UiTheme.Accent, UiTheme.AccentHover, UiTheme.AccentPressed, Color.Transparent, Color.White,
                Color.FromArgb(191, 219, 254), Color.White),
            ButtonKind.Secondary => (Color.White, UiTheme.RowHover, Color.FromArgb(241, 245, 249), UiTheme.BorderStrong, UiTheme.Text,
                Color.FromArgb(248, 250, 252), Color.FromArgb(148, 163, 184)),
            ButtonKind.Ghost => (Color.Transparent, Color.FromArgb(238, 242, 247), Color.FromArgb(226, 232, 240), Color.Transparent,
                Color.FromArgb(51, 65, 85), Color.Transparent, Color.FromArgb(148, 163, 184)),
            ButtonKind.Danger => (Color.Transparent, UiTheme.DangerSoft, Color.FromArgb(254, 226, 226), Color.Transparent, UiTheme.Danger,
                Color.Transparent, Color.FromArgb(203, 213, 225)),
            ButtonKind.Dark => (Color.FromArgb(30, 41, 59), Color.FromArgb(41, 55, 78), Color.FromArgb(51, 65, 85), Color.FromArgb(51, 65, 85),
                Color.White, Color.FromArgb(30, 41, 59), Color.FromArgb(100, 116, 139)),
            _ => (Color.White, UiTheme.RowHover, Color.FromArgb(241, 245, 249), UiTheme.BorderStrong, UiTheme.Text,
                Color.FromArgb(248, 250, 252), Color.FromArgb(148, 163, 184))
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        var parentBg = Parent?.BackColor ?? UiTheme.Page;
        if (parentBg.A == 0) parentBg = Color.White;
        g.Clear(parentBg);
        UiTheme.Prepare(g);

        var p = Palette();
        var fill = !Enabled ? p.DisabledFill : _down ? p.Pressed : _hover ? p.Hover : p.Fill;
        var text = !Enabled ? p.DisabledText : p.Text;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);

        UiTheme.DrawRounded(g, rect, CornerRadius * s, fill, p.Border, 1f * s);

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        var textRect = new Rectangle(0, 0, Width, Height);
        if (_down && Enabled) textRect.Offset(0, 1);
        TextRenderer.DrawText(g, Text, Font, textRect, text, flags);

        if (Focused && ShowFocusCues && Enabled)
        {
            using var pen = new Pen(Color.FromArgb(130, text), 1f * s) { DashStyle = DashStyle.Dot };
            var r = RectangleF.Inflate(rect, -4f * s, -4f * s);
            using var path = UiTheme.RoundedRect(r, Math.Max(2f * s, CornerRadius * s - 4f * s));
            g.DrawPath(pen, path);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _down = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left) _down = true;
        Invalidate();
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _down = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _down = false;
        Invalidate();
        base.OnLostFocus(e);
    }
}

internal sealed class CardPanel : Panel
{
    public int CornerRadius { get; set; } = 12;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = UiTheme.Card;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Фон рисуется в OnPaint, чтобы углы оставались прозрачными для родителя.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        var parentBg = Parent?.BackColor ?? UiTheme.Page;
        if (parentBg.A == 0) parentBg = UiTheme.Page;
        g.Clear(parentBg);
        UiTheme.Prepare(g);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        UiTheme.DrawRounded(g, rect, CornerRadius * s, UiTheme.Card, UiTheme.Border, 1f * s);
    }
}

internal sealed class BadgeLabel : Control
{
    public Color PillBackColor { get; set; } = UiTheme.AccentSoft;
    public Color PillForeColor { get; set; } = UiTheme.Accent;

    public BadgeLabel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Font = UiTheme.Font(8f, FontStyle.Bold);
        Height = 24;
        TabStop = false;
    }

    public void SetBadge(string text, Color back, Color fore)
    {
        Text = text;
        PillBackColor = back;
        PillForeColor = fore;
        var measured = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        Width = Math.Max(28, measured.Width + 18);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        g.Clear(Parent?.BackColor ?? Color.White);
        UiTheme.Prepare(g);
        var rect = new RectangleF(0, 0, Width - 1f, Height - 1f);
        UiTheme.DrawRounded(g, rect, 8f * s, PillBackColor);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), PillForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>Компактный индикатор прогресса для тёмной боковой панели.</summary>
internal sealed class MiniProgressBar : Control
{
    private double _value;

    public Color TrackColor { get; set; } = Color.FromArgb(30, 41, 59);
    public Color FillColor { get; set; } = Color.FromArgb(96, 165, 250);

    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(clamped - _value) < 0.0005) return;
            _value = clamped;
            Invalidate();
        }
    }

    public MiniProgressBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Height = 8;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        var parentBg = Parent?.BackColor ?? UiTheme.Sidebar;
        g.Clear(parentBg);
        UiTheme.Prepare(g);
        var rect = new RectangleF(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        UiTheme.DrawRounded(g, rect, rect.Height / 2f, TrackColor);
        var fillWidth = (float)(rect.Width * _value);
        if (fillWidth >= 1f)
        {
            var fillRect = new RectangleF(rect.X, rect.Y, Math.Max(fillWidth, Math.Min(rect.Height, rect.Width)), rect.Height);
            UiTheme.DrawRounded(g, fillRect, rect.Height / 2f, FillColor);
        }
    }
}

internal sealed class SidebarButton : Button
{
    private bool _hover;
    private bool _selected;

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    public SidebarButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = UiTheme.Sidebar;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
        Font = UiTheme.Font(10.5f, FontStyle.Regular);
        Height = 44;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        g.Clear(UiTheme.Sidebar);
        UiTheme.Prepare(g);
        var rect = new RectangleF(8f * s, 2f * s, Width - 16f * s, Height - 4f * s);
        if (_selected)
            UiTheme.DrawRounded(g, rect, 9f * s, UiTheme.SidebarSelected);
        else if (_hover)
            UiTheme.DrawRounded(g, rect, 9f * s, UiTheme.SidebarHover);

        if (_selected)
        {
            var bar = new RectangleF(rect.X + 1f * s, rect.Y + (rect.Height - 20f * s) / 2f, 3f * s, 20f * s);
            UiTheme.DrawRounded(g, bar, 1.5f * s, Color.FromArgb(96, 165, 250));
        }

        var textColor = _selected ? Color.White : _hover ? Color.FromArgb(226, 232, 240) : UiTheme.SidebarText;
        var textRect = new Rectangle((int)(rect.X + 20f * s), 0, (int)(rect.Width - 28f * s), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(Color.FromArgb(130, 255, 255, 255), 1f * s) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(pen, rect.X + 4f * s, rect.Y + 4f * s, rect.Width - 8f * s, rect.Height - 8f * s);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
}
