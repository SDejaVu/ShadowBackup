using System.Globalization;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public static class ScheduleCalculator
{
    public static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var formats = new[] { @"hh\:mm", @"h\:mm" };
        if (!TimeSpan.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, out var parsed))
            return false;
        if (parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1)) return false;
        time = new TimeSpan(parsed.Hours, parsed.Minutes, 0);
        return true;
    }

    /// <summary>Ближайший запуск строго после nowLocal. null — расписание выключено или некорректно.</summary>
    public static DateTime? GetNextOccurrence(ScheduleConfig schedule, DateTime nowLocal)
    {
        if (schedule == null || !schedule.Enabled) return null;
        if (!TryParseTime(schedule.Time, out var time)) return null;

        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
            {
                var candidate = nowLocal.Date + time;
                if (candidate <= nowLocal) candidate = candidate.AddDays(1);
                return candidate;
            }
            case ScheduleFrequency.Weekly:
            {
                if (schedule.DaysOfWeek == null || schedule.DaysOfWeek.Count == 0) return null;
                var days = schedule.DaysOfWeek.Distinct().ToHashSet();
                for (var offset = 0; offset <= 7; offset++)
                {
                    var date = nowLocal.Date.AddDays(offset);
                    if (!days.Contains(date.DayOfWeek)) continue;
                    var candidate = date + time;
                    if (candidate > nowLocal) return candidate;
                }
                return null;
            }
            case ScheduleFrequency.Monthly:
            {
                if (schedule.DayOfMonth < 1 || schedule.DayOfMonth > 28) return null;
                var monthStart = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, nowLocal.Kind);
                for (var offset = 0; offset <= 24; offset++)
                {
                    var month = monthStart.AddMonths(offset);
                    var candidate = new DateTime(month.Year, month.Month, schedule.DayOfMonth, 0, 0, 0, nowLocal.Kind) + time;
                    if (candidate > nowLocal) return candidate;
                }
                return null;
            }
            default:
                return null;
        }
    }

    /// <summary>Последний запланированный запуск не позже nowLocal (для планировщика службы и догоняющего запуска).</summary>
    public static DateTime? GetPreviousOccurrence(ScheduleConfig schedule, DateTime nowLocal)
    {
        if (schedule == null || !schedule.Enabled) return null;
        if (!TryParseTime(schedule.Time, out var time)) return null;

        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
            {
                var candidate = nowLocal.Date + time;
                if (candidate > nowLocal) candidate = candidate.AddDays(-1);
                return candidate;
            }
            case ScheduleFrequency.Weekly:
            {
                if (schedule.DaysOfWeek == null || schedule.DaysOfWeek.Count == 0) return null;
                var days = schedule.DaysOfWeek.Distinct().ToHashSet();
                for (var offset = 0; offset <= 7; offset++)
                {
                    var date = nowLocal.Date.AddDays(-offset);
                    if (!days.Contains(date.DayOfWeek)) continue;
                    var candidate = date + time;
                    if (candidate <= nowLocal) return candidate;
                }
                return null;
            }
            case ScheduleFrequency.Monthly:
            {
                if (schedule.DayOfMonth < 1 || schedule.DayOfMonth > 28) return null;
                var monthStart = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, nowLocal.Kind);
                for (var offset = 0; offset <= 24; offset++)
                {
                    var month = monthStart.AddMonths(-offset);
                    var candidate = new DateTime(month.Year, month.Month, schedule.DayOfMonth, 0, 0, 0, nowLocal.Kind) + time;
                    if (candidate <= nowLocal) return candidate;
                }
                return null;
            }
            default:
                return null;
        }
    }

    public static List<DateTime> GetNextRuns(ScheduleConfig schedule, DateTime nowLocal, int count)
    {
        var result = new List<DateTime>();
        if (count <= 0) return result;
        var cursor = nowLocal;
        for (var i = 0; i < count; i++)
        {
            var next = GetNextOccurrence(schedule, cursor);
            if (next == null) break;
            result.Add(next.Value);
            cursor = next.Value.AddSeconds(1);
        }
        return result;
    }
}
