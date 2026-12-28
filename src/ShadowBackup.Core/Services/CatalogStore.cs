using System.Text.Json;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class CatalogStore
{
    private readonly IAppLogger? _logger;

    public CatalogStore(IAppLogger? logger = null) => _logger = logger;

    public BackupCatalog Load(string root)
    {
        var path = JobStorage.GetCatalogPath(root);
        var ext = PathUtil.Ext(path);
        if (!File.Exists(ext)) return new BackupCatalog();

        if (TryRead(ext, out var catalog, out var error))
            return Normalize(catalog!);

        var bak = PathUtil.Ext(path + ".bak");
        if (File.Exists(bak) && TryRead(bak, out var backupCatalog, out _))
        {
            _logger?.Warn($"Каталог резервных копий «{path}» повреждён ({error}); использована резервная копия catalog.json.bak.");
            return Normalize(backupCatalog!);
        }

        throw new BackupDataException($"Файл каталога резервных копий «{path}» повреждён: {error}");
    }

    public void Save(string root, BackupCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var json = JsonSerializer.Serialize(catalog, JsonDefaults.Catalog);
        FileSystemUtil.WriteAllTextAtomic(JobStorage.GetCatalogPath(root), json, keepBackup: true);
    }

    public BackupManifest LoadManifest(string root, string setId)
    {
        var path = JobStorage.GetManifestPath(root, setId);
        var ext = PathUtil.Ext(path);
        if (!File.Exists(ext))
            throw new BackupDataException($"Не найден манифест набора {setId}: «{path}».");

        try
        {
            var json = File.ReadAllText(ext);
            var manifest = JsonSerializer.Deserialize<BackupManifest>(json, JsonDefaults.Manifest);
            if (manifest == null)
                throw new BackupDataException($"Манифест набора {setId} пуст.");
            if (!string.Equals(manifest.SetId, setId, StringComparison.OrdinalIgnoreCase))
                throw new BackupDataException($"Манифест набора {setId} принадлежит другому набору ({manifest.SetId}).");
            manifest.Sources ??= new List<ManifestSource>();
            manifest.Entries ??= new List<ManifestEntry>();
            return manifest;
        }
        catch (BackupDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BackupDataException($"Не удалось прочитать манифест набора {setId}: {ex.Message}", ex);
        }
    }

    public void SaveManifest(string setDir, BackupManifest manifest)
    {
        var path = Path.Combine(setDir, JobStorage.ManifestFileName);
        FileSystemUtil.EnsureDirectory(setDir);
        var json = JsonSerializer.Serialize(manifest, JsonDefaults.Manifest);
        File.WriteAllText(PathUtil.Ext(path), json, new System.Text.UTF8Encoding(false));
    }

    private static bool TryRead(string path, out BackupCatalog? catalog, out string? error)
    {
        catalog = null;
        error = null;
        try
        {
            var json = File.ReadAllText(path);
            catalog = JsonSerializer.Deserialize<BackupCatalog>(json, JsonDefaults.Catalog);
            if (catalog == null)
            {
                error = "файл пуст";
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static BackupCatalog Normalize(BackupCatalog catalog)
    {
        catalog.Sets ??= new List<BackupSetInfo>();
        catalog.Sets.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Id));
        return catalog;
    }
}
