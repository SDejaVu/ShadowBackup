namespace ShadowBackup.Core.Models;

public enum ManifestEntryKind
{
    File = 0,
    Directory = 1
}

public enum ManifestChange
{
    Upsert = 0,
    Delete = 1
}

public sealed class BackupCatalog
{
    public int SchemaVersion { get; set; } = 1;
    public Guid JobId { get; set; }
    public List<BackupSetInfo> Sets { get; set; } = new();
}

public sealed class BackupSetInfo
{
    public string Id { get; set; } = string.Empty;
    public BackupType Type { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime CompletedUtc { get; set; }
    public string? BaseSetId { get; set; }
    public long StoredBytes { get; set; }
    public long SnapshotBytes { get; set; }
    public int FilesAdded { get; set; }
    public int FilesModified { get; set; }
    public int FilesDeleted { get; set; }
    public int TotalFiles { get; set; }
}

public sealed class BackupManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string SetId { get; set; } = string.Empty;
    public Guid JobId { get; set; }
    public BackupType Type { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime CompletedUtc { get; set; }
    public string? BaseSetId { get; set; }
    public List<ManifestSource> Sources { get; set; } = new();
    public List<ManifestEntry> Entries { get; set; } = new();
}

public sealed class ManifestSource
{
    public string Id { get; set; } = string.Empty;

    /// <summary>Каталог, относительно которого хранятся пути источника (для одиночного файла — его родительская папка).</summary>
    public string Root { get; set; } = string.Empty;
}

public sealed class ManifestEntry
{
    public string SourceId { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public ManifestEntryKind Kind { get; set; }
    public ManifestChange Change { get; set; }
    public long Length { get; set; }
    public long LastWriteUtcTicks { get; set; }
    public string? Sha256 { get; set; }
}

public sealed class BackupProgress
{
    public string Phase { get; init; } = string.Empty;
    public string? CurrentItem { get; init; }
    public double? Percent { get; init; }
    public int ProcessedItems { get; init; }
    public int TotalItems { get; init; }
    public long ProcessedBytes { get; init; }
    public long TotalBytes { get; init; }
}

public sealed class BackupRunResult
{
    public BackupSetInfo Set { get; init; } = new();
    public BackupCatalog Catalog { get; init; } = new();
    public string ChainLabel { get; init; } = string.Empty;
    public bool UsedShadowCopy { get; init; }
    public TimeSpan Duration { get; init; }
    public string StorageRoot { get; init; } = string.Empty;
    public BackupType PlannedType { get; init; }
}
