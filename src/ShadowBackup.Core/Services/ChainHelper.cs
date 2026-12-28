using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

/// <summary>Работа с цепочками наборов: полный → (дифференциальные/инкрементальные).</summary>
public static class ChainHelper
{
    public static Dictionary<string, ManifestEntry> BuildStateFromChain(
        string root,
        IEnumerable<BackupSetInfo> chain,
        CatalogStore catalogStore,
        Dictionary<string, ManifestSource>? sourceCollector = null)
    {
        var state = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var set in chain)
        {
            var manifest = catalogStore.LoadManifest(root, set.Id);
            foreach (var source in manifest.Sources)
            {
                if (!PathUtil.IsSafeId(source.Id))
                    throw new BackupDataException($"Некорректный идентификатор источника в наборе {set.Id}.");
                if (sourceCollector != null) sourceCollector[source.Id] = source;
            }

            foreach (var entry in manifest.Entries)
            {
                if (!PathUtil.IsSafeId(entry.SourceId) || !PathUtil.IsSafeRelativePath(entry.RelativePath))
                    throw new BackupDataException($"Повреждена запись манифеста набора {set.Id}: «{entry.SourceId}/{entry.RelativePath}».");
                var key = MakeKey(entry.SourceId, entry.RelativePath);
                if (entry.Change == ManifestChange.Delete)
                    state.Remove(key);
                else
                    state[key] = entry;
            }
        }

        return state;
    }

    public static string MakeKey(string sourceId, string relativePath) => sourceId + "|" + relativePath;

    /// <summary>Возвращает цепочку от полного набора к указанному. Проверяет наличие каталогов и манифестов.</summary>
    public static bool TryGetChain(BackupCatalog catalog, string root, string setId, out List<BackupSetInfo> chain, out string error)
    {
        chain = new List<BackupSetInfo>();
        error = string.Empty;

        var byId = new Dictionary<string, BackupSetInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in catalog.Sets)
        {
            if (!byId.TryAdd(set.Id, set))
            {
                error = $"В каталоге обнаружен дублирующийся набор {set.Id}.";
                return false;
            }
        }

        var reversed = new List<BackupSetInfo>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentId = setId;

        while (true)
        {
            if (string.IsNullOrWhiteSpace(currentId))
            {
                error = "В цепочке не указан базовый набор.";
                return false;
            }
            if (!visited.Add(currentId))
            {
                error = "В цепочке наборов обнаружен цикл.";
                return false;
            }
            if (!byId.TryGetValue(currentId, out var set))
            {
                error = $"Не найден базовый набор {currentId}.";
                return false;
            }

            reversed.Add(set);
            if (set.Type == BackupType.Full)
                break;
            if (string.IsNullOrWhiteSpace(set.BaseSetId))
            {
                error = $"Для набора {set.Id} не указан базовый набор.";
                return false;
            }
            currentId = set.BaseSetId;
        }

        reversed.Reverse();
        if (reversed[0].Type != BackupType.Full)
        {
            error = "Цепочка не начинается с полного набора.";
            return false;
        }

        foreach (var set in reversed)
        {
            if (!PathUtil.IsSafeId(set.Id))
            {
                error = $"Некорректный идентификатор набора {set.Id}.";
                return false;
            }
            var manifestPath = PathUtil.Ext(JobStorage.GetManifestPath(root, set.Id));
            if (!File.Exists(manifestPath))
            {
                error = $"Отсутствует манифест набора {set.Id}.";
                return false;
            }
        }

        chain = reversed;
        return true;
    }

    public static List<BackupSetInfo> GetChain(BackupCatalog catalog, string root, string setId)
    {
        if (!TryGetChain(catalog, root, setId, out var chain, out var error))
            throw new BackupDataException($"Цепочка резервных копий повреждена: {error}");
        return chain;
    }

    public static List<BackupSetInfo> OrderAscending(IEnumerable<BackupSetInfo> sets) =>
        sets.OrderBy(s => s.CreatedUtc).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
}
