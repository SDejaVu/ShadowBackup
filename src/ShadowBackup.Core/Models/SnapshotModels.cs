namespace ShadowBackup.Core.Models;

/// <summary>Описание одного файла или папки в итоговом состоянии выбранной резервной копии.</summary>
public sealed class BackupContentItem
{
    public string Key { get; init; } = string.Empty;
    public string SourceId { get; init; } = string.Empty;
    public string SourceRoot { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long Length { get; init; }
    public DateTime? LastWriteUtc { get; init; }
}

/// <summary>Содержимое готовой резервной копии (после применения всей цепочки) для просмотра и выборочного восстановления.</summary>
public sealed class BackupContentListing
{
    public string SetId { get; init; } = string.Empty;
    public BackupType Type { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime CompletedUtc { get; init; }
    public int ChainLength { get; init; }
    public int TotalFiles { get; init; }
    public int TotalDirectories { get; init; }
    public long TotalBytes { get; init; }
    public List<ManifestSource> Sources { get; init; } = new();
    public List<BackupContentItem> Items { get; init; } = new();
}
