using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Infrastructure;

public static class JobStorage
{
    public const string CatalogFileName = "catalog.json";
    public const string ManifestFileName = "manifest.json";
    public const string LockFileName = "job.lock";
    public const string BackupsDirName = "backups";
    public const string PayloadDirName = "payload";

    public static string MakeStorageFolder(string name, Guid id)
    {
        var slug = PathUtil.SanitizeComponent(name, "job", 32).Replace(' ', '_');
        if (slug.Length == 0) slug = "job";
        return $"{slug}-{id.ToString("N")[..8]}";
    }

    public static void EnsureStorageFolder(BackupJob job)
    {
        if (string.IsNullOrWhiteSpace(job.StorageFolder))
            job.StorageFolder = MakeStorageFolder(job.Name, job.Id);
    }

    public static string PreviewRoot(BackupJob job, string? destination = null, string? name = null)
    {
        var dest = destination ?? job.Destination;
        if (string.IsNullOrWhiteSpace(dest)) return string.Empty;
        var folder = string.IsNullOrWhiteSpace(job.StorageFolder)
            ? MakeStorageFolder(name ?? job.Name, job.Id)
            : job.StorageFolder;
        try
        {
            return Path.Combine(Path.GetFullPath(dest.Trim()), folder);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string GetRoot(BackupJob job)
    {
        if (string.IsNullOrWhiteSpace(job.Destination))
            throw new BackupException("Не указана папка назначения.");
        EnsureStorageFolder(job);
        if (job.StorageFolder.Contains('\\') || job.StorageFolder.Contains('/') || job.StorageFolder is "." or "..")
            throw new BackupDataException("Некорректное имя папки хранения задания.");
        return Path.Combine(Path.GetFullPath(job.Destination.Trim()), job.StorageFolder);
    }

    public static string GetCatalogPath(string root) => Path.Combine(root, CatalogFileName);
    public static string GetBackupsDir(string root) => Path.Combine(root, BackupsDirName);
    public static string GetLockPath(string root) => Path.Combine(root, LockFileName);

    public static string GetSetDir(string root, string setId)
    {
        if (!PathUtil.IsSafeId(setId))
            throw new BackupDataException($"Некорректный идентификатор резервной копии: «{setId}».");
        return Path.Combine(GetBackupsDir(root), setId);
    }

    public static string GetManifestPath(string root, string setId) =>
        Path.Combine(GetSetDir(root, setId), ManifestFileName);

    public static string GetPayloadDir(string setDir) => Path.Combine(setDir, PayloadDirName);

    public static string GetPayloadFile(string setDir, string sourceId, string relativePath)
    {
        if (!PathUtil.IsSafeId(sourceId))
            throw new BackupDataException($"Некорректный идентификатор источника: «{sourceId}».");
        if (!PathUtil.IsSafeRelativePath(relativePath))
            throw new BackupDataException($"Некорректный относительный путь в копии: «{relativePath}».");
        return Path.Combine(GetPayloadDir(setDir), sourceId, relativePath.Replace('\\', Path.DirectorySeparatorChar));
    }
}
