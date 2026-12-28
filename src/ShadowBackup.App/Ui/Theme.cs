using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ShadowBackup.App.Ui;

internal static class UiTheme
{
    public static readonly Color Sidebar = Color.FromArgb(15, 23, 42);
    public static readonly Color SidebarHover = Color.FromArgb(24, 35, 55);
    public static readonly Color SidebarSelected = Color.FromArgb(30, 41, 59);
    public static readonly Color SidebarText = Color.FromArgb(203, 213, 225);
    public static readonly Color SidebarMuted = Color.FromArgb(116, 132, 156);

    public static readonly Color Page = Color.FromArgb(243, 245, 249);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(226, 232, 240);
    public static readonly Color BorderStrong = Color.FromArgb(203, 213, 225);
    public static readonly Color RowHover = Color.FromArgb(248, 250, 252);

    public static readonly Color Text = Color.FromArgb(15, 23, 42);
    public static readonly Color TextSecondary = Color.FromArgb(71, 85, 105);
    public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);

    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
    public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
    public static readonly Color AccentBorder = Color.FromArgb(147, 197, 253);

    public static readonly Color Success = Color.FromArgb(21, 128, 61);
    public static readonly Color SuccessSoft = Color.FromArgb(240, 253, 244);
    public static readonly Color Warning = Color.FromArgb(180, 83, 9);
    public static readonly Color WarningSoft = Color.FromArgb(255, 251, 235);
    public static readonly Color WarningBorder = Color.FromArgb(253, 230, 138);
    public static readonly Color Danger = Color.FromArgb(185, 28, 28);
    public static readonly Color DangerSoft = Color.FromArgb(254, 242, 242);
    public static readonly Color DangerBorder = Color.FromArgb(254, 202, 202);

    public static Font Font(float size, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", size, style, GraphicsUnit.Point);

    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.01f || rect.Width <= 0 || rect.Height <= 0)
        {
            path.AddRectangle(rect);
            return path;
        }

        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void DrawRounded(Graphics g, RectangleF rect, float radius, Color fill, Color? border = null, float borderWidth = 1f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedRect(rect, radius);
        if (fill.A > 0)
        {
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
        }
        if (border.HasValue && border.Value.A > 0)
        {
            using var pen = new Pen(border.Value, borderWidth) { Alignment = PenAlignment.Center };
            g.DrawPath(pen, path);
        }
    }

    public static void Prepare(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    /// <summary>Единый вид выпадающих списков: белое поле, мягкое выделение элемента.</summary>
    public static void StyleComboBox(ComboBox combo)
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.FlatStyle = FlatStyle.Flat;
        combo.BackColor = Color.White;
        combo.ForeColor = Text;
        combo.DrawMode = DrawMode.OwnerDrawFixed;
        combo.ItemHeight = 24;
        combo.DrawItem += ComboBoxDrawItem;
    }

    private static void ComboBoxDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox combo) return;
        var selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var back = new SolidBrush(selected ? AccentSoft : Color.White))
            e.Graphics.FillRectangle(back, e.Bounds);
        if (e.Index < 0 || e.Index >= combo.Items.Count) return;
        var text = combo.GetItemText(combo.Items[e.Index]);
        var color = selected ? Accent : Text;
        var rect = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 8), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, combo.Font, rect, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
