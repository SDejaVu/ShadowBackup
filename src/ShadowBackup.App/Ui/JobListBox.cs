using System.Drawing.Drawing2D;
using ShadowBackup.Core.Models;

namespace ShadowBackup.App.Ui;

internal sealed class JobListEntry
{
    public BackupJob Job { get; init; } = null!;
    public DateTime? NextBackup { get; init; }
    public DateTime? NextCleanup { get; init; }
    public bool BackupTaskRegistered { get; init; }
    public bool CleanupTaskRegistered { get; init; }
    public bool ServiceInstalled { get; init; }
    public bool ServiceRunning { get; init; }
    public DateTime? LastBackupUtc { get; init; }
    public int BackupCount { get; init; }
    public string? CatalogError { get; init; }
}

internal sealed class JobListBox : ListBox
{
    private readonly Font _titleFont = UiTheme.Font(10.25f, FontStyle.Bold);
    private readonly Font _smallFont = UiTheme.Font(8.25f);
    private readonly Font _badgeFont = UiTheme.Font(7.75f, FontStyle.Bold);
    private int _hoverIndex = -1;

    public JobListBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        BorderStyle = BorderStyle.None;
        BackColor = UiTheme.Page;
        ForeColor = UiTheme.Text;
        IntegralHeight = false;
        SelectionMode = SelectionMode.One;
        Font = UiTheme.Font(9f);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        DoubleBuffered = true;
        UpdateMetrics();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateMetrics();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateMetrics();
        Invalidate();
    }

    private void UpdateMetrics()
    {
        var s = DeviceDpi / 96f;
        var h = Math.Max(24, (int)Math.Round(94 * s));
        if (ItemHeight != h) ItemHeight = h;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var index = IndexFromPoint(e.Location);
        if (index != _hoverIndex)
        {
            var old = _hoverIndex;
            _hoverIndex = index;
            if (old >= 0 && old < Items.Count) Invalidate(GetItemRectangle(old));
            if (_hoverIndex >= 0 && _hoverIndex < Items.Count) Invalidate(GetItemRectangle(_hoverIndex));
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverIndex >= 0 && _hoverIndex < Items.Count) Invalidate(GetItemRectangle(_hoverIndex));
        _hoverIndex = -1;
        base.OnMouseLeave(e);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var g = e.Graphics;
        var s = DeviceDpi / 96f;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var pageBrush = new SolidBrush(UiTheme.Page)) g.FillRectangle(pageBrush, e.Bounds);

        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not JobListEntry entry) return;

        var selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        var hover = e.Index == _hoverIndex;
        var rect = new RectangleF(e.Bounds.X + 2f * s, e.Bounds.Y + 4f * s, e.Bounds.Width - 5f * s, e.Bounds.Height - 9f * s);
        var fill = selected ? UiTheme.AccentSoft : hover ? UiTheme.RowHover : Color.White;
        var border = selected ? UiTheme.AccentBorder : UiTheme.Border;
        UiTheme.DrawRounded(g, rect, 11f * s, fill, border, (selected ? 1.5f : 1f) * s);

        var job = entry.Job;
        var badgeText = UiText.TypeShort(job.Type);
        var (badgeBack, badgeFore) = UiText.TypeColors(job.Type);
        var badgeTextSize = TextRenderer.MeasureText(g, badgeText, _badgeFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        var badgeRect = new RectangleF(rect.Right - 11f * s - (badgeTextSize.Width + 15f * s), rect.Y + 10f * s, badgeTextSize.Width + 15f * s, 21f * s);
        UiTheme.DrawRounded(g, badgeRect, 7f * s, badgeBack);
        TextRenderer.DrawText(g, badgeText, _badgeFont, Rectangle.Round(badgeRect), badgeFore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        var left = (int)(rect.X + 14f * s);
        var titleWidth = Math.Max(20, (int)(badgeRect.X - 7f * s - left));
        TextRenderer.DrawText(g, job.Name, _titleFont, new Rectangle(left, (int)(rect.Y + 8f * s), titleWidth, (int)(24f * s)),
            job.Enabled ? UiTheme.Text : UiTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        var textWidth = Math.Max(40, (int)(rect.Width - 28f * s));
        TextRenderer.DrawText(g, UiText.ScheduleAndVssSummary(job), _smallFont, new Rectangle(left, (int)(rect.Y + 33f * s), textWidth, (int)(20f * s)),
            UiTheme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        string statusText;
        Color statusColor;
        if (!job.Enabled)
        {
            statusText = "Задание отключено";
            statusColor = UiTheme.TextMuted;
        }
        else if (!job.Schedule.Enabled)
        {
            statusText = entry.LastBackupUtc.HasValue ? $"Только ручной запуск · последний: {UiText.FormatDateTime(entry.LastBackupUtc.Value)}" : "Только ручной запуск";
            statusColor = UiTheme.TextMuted;
        }
        else if (entry.ServiceInstalled && entry.ServiceRunning)
        {
            statusText = entry.NextBackup.HasValue
                ? $"Служба: следующий запуск {UiText.FormatRunRelative(entry.NextBackup.Value)}"
                : "Служба Windows работает";
            statusColor = UiTheme.Success;
        }
        else if (entry.ServiceInstalled)
        {
            statusText = "Служба остановлена — автозапуск не работает";
            statusColor = UiTheme.Warning;
        }
        else if (entry.BackupTaskRegistered && entry.NextBackup.HasValue)
        {
            statusText = $"Следующий запуск: {UiText.FormatRunRelative(entry.NextBackup.Value)}";
            statusColor = UiTheme.Success;
        }
        else
        {
            statusText = "Автозапуск не зарегистрирован";
            statusColor = UiTheme.Warning;
        }

        using (var dot = new SolidBrush(statusColor))
        {
            g.FillEllipse(dot, left, rect.Y + 59.5f * s, 6f * s, 6f * s);
        }
        TextRenderer.DrawText(g, statusText, _smallFont, new Rectangle(left + (int)(12f * s), (int)(rect.Y + 53f * s), textWidth - (int)(12f * s), (int)(20f * s)),
            statusColor, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _smallFont.Dispose();
            _badgeFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
