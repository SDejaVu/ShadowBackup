using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class RetentionPlan
{
    public List<string> KeepIds { get; init; } = new();
    public List<string> DeleteIds { get; init; } = new();
}

/// <summary>
/// Политика хранения: по возрасту, по количеству последних версий и обязательное сохранение
/// последних полных копий. Базовые наборы, нужные для оставшихся цепочек, никогда не удаляются.
/// </summary>
public static class RetentionPlanner
{
    public static RetentionPlan Plan(IEnumerable<BackupSetInfo> sets, RetentionPolicy policy, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(policy);

        var ordered = ChainHelper.OrderAscending(sets);
        var n = ordered.Count;
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var ageRule = policy.LimitByAge && policy.KeepDays > 0;
        var countRule = policy.LimitByCount && policy.KeepLastCount > 0;
        var fullRule = policy.AlwaysKeepFull && policy.KeepFullCount > 0;

        if (n > 0 && (!ageRule && !countRule && !fullRule))
        {
            foreach (var set in ordered) keep.Add(set.Id);
        }
        else if (n > 0)
        {
            var keepFromIndex = countRule ? Math.Max(0, n - policy.KeepLastCount) : 0;
            for (var i = 0; i < n; i++)
            {
                var set = ordered[i];
                var keepByAge = !ageRule || nowUtc - set.CreatedUtc <= TimeSpan.FromDays(policy.KeepDays);
                var keepByCount = !countRule || i >= keepFromIndex;
                if (keepByAge && keepByCount) keep.Add(set.Id);
            }

            if (fullRule)
            {
                var taken = 0;
                for (var i = n - 1; i >= 0 && taken < policy.KeepFullCount; i--)
                {
                    if (ordered[i].Type != BackupType.Full) continue;
                    keep.Add(ordered[i].Id);
                    taken++;
                }
            }

            // Замыкание по цепочке: если набор остаётся, все его базовые наборы тоже остаются.
            var byId = new Dictionary<string, BackupSetInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in ordered) byId[set.Id] = set;

            foreach (var id in keep.ToList())
            {
                if (!byId.TryGetValue(id, out var current)) continue;
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                while (current.Type != BackupType.Full && !string.IsNullOrWhiteSpace(current.BaseSetId))
                {
                    if (!visited.Add(current.Id)) break; // защита от цикла в повреждённом каталоге
                    if (!byId.TryGetValue(current.BaseSetId, out var parent)) break;
                    keep.Add(parent.Id);
                    current = parent;
                }
            }
        }

        return new RetentionPlan
        {
            KeepIds = ordered.Where(s => keep.Contains(s.Id)).Select(s => s.Id).ToList(),
            DeleteIds = ordered.Where(s => !keep.Contains(s.Id)).Select(s => s.Id).ToList()
        };
    }
}
