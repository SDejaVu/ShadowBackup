namespace ShadowBackup.Core.Models;

/// <summary>Снимок текущей операции задания для отображения прогресса в интерфейсе (в том числе из другого процесса).</summary>
public sealed class RunStatusSnapshot
{
    public string Operation { get; set; } = "backup";
    public Guid JobId { get; set; }
    public string JobName { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public string? CurrentItem { get; set; }
    public double? Percent { get; set; }
    public int ProcessedItems { get; set; }
    public int TotalItems { get; set; }
    public long ProcessedBytes { get; set; }
    public long TotalBytes { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int ProcessId { get; set; }
}
