using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class TaskSyncResult
{
    public bool BackupRegistered { get; set; }
    public bool CleanupRegistered { get; set; }
    public List<string> Errors { get; } = new();
    public bool Success => Errors.Count == 0;
}

/// <summary>Регистрация заданий в Планировщике Windows через schtasks и XML.</summary>
public sealed class TaskSchedulerService
{
    private readonly IAppLogger? _logger;
    public string ExecutablePath { get; }

    public TaskSchedulerService(string? executablePath = null, IAppLogger? logger = null)
    {
        ExecutablePath = string.IsNullOrWhiteSpace(executablePath) ? ResolveExecutablePath() : executablePath;
        _logger = logger;
    }

    public static string BackupTaskName(Guid jobId) => $"ShadowBackup_{jobId:N}";
    public static string CleanupTaskName(Guid jobId) => $"ShadowBackup_{jobId:N}_Cleanup";

    private static string ResolveExecutablePath()
    {
        var process = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(process) &&
            !Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return process;

        return Path.Combine(AppContext.BaseDirectory, "ShadowBackup.exe");
    }

    public bool IsRegistered(string taskName)
    {
        var result = RunSchtasks("/Query", "/TN", taskName);
        return result.ExitCode == 0;
    }

    public TaskSyncResult Apply(BackupJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var result = new TaskSyncResult();
        var backupName = BackupTaskName(job.Id);
        var cleanupName = CleanupTaskName(job.Id);

        if (job.Enabled && job.Schedule.Enabled)
        {
            if (RegisterTask(backupName, BuildTaskXml(job, cleanup: false, ExecutablePath, DateTime.Now), out var error))
                result.BackupRegistered = true;
            else
                result.Errors.Add("Расписание копирования: " + error);
        }
        else
        {
            if (!DeleteTask(backupName, out var error))
                result.Errors.Add("Расписание копирования: " + error);
        }

        if (job.Enabled && job.CleanupSchedule.Enabled)
        {
            if (RegisterTask(cleanupName, BuildTaskXml(job, cleanup: true, ExecutablePath, DateTime.Now), out var error))
                result.CleanupRegistered = true;
            else
                result.Errors.Add("Расписание очистки: " + error);
        }
        else
        {
            if (!DeleteTask(cleanupName, out var error))
                result.Errors.Add("Расписание очистки: " + error);
        }

        return result;
    }

    public TaskSyncResult RemoveAllTasks(Guid jobId)
    {
        var result = new TaskSyncResult();
        if (!DeleteTask(BackupTaskName(jobId), out var backupError))
            result.Errors.Add("Расписание копирования: " + backupError);
        if (!DeleteTask(CleanupTaskName(jobId), out var cleanupError))
            result.Errors.Add("Расписание очистки: " + cleanupError);
        return result;
    }

    private bool RegisterTask(string taskName, string xml, out string? error)
    {
        error = null;
        string? tempPath = null;
        try
        {
            // Не полагаемся на TEMP/TMP: на серверах они могут отсутствовать или указывать на несуществующий путь.
            tempPath = Path.Combine(AppPaths.GetWritableTempDirectory(), $"shadowbackup-task-{Guid.NewGuid():N}.xml");
            File.WriteAllText(tempPath, xml, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

            var result = RunSchtasks("/Create", "/TN", taskName, "/XML", tempPath, "/F");
            if (result.ExitCode == 0)
            {
                _logger?.Info($"Задача Планировщика Windows «{taskName}» зарегистрирована.");
                return true;
            }

            error = $"не удалось зарегистрировать задачу в Планировщике Windows (код {result.ExitCode}). Запустите программу от имени администратора.";
            _logger?.Error($"Задача «{taskName}» не зарегистрирована: код {result.ExitCode}. {FirstLine(result.StdErr)}");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            error = $"не удалось обратиться к Планировщику Windows: {ex.Message}";
            _logger?.Error($"Задача «{taskName}» не зарегистрирована: {ex.Message}");
            return false;
        }
        finally
        {
            if (tempPath != null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }

    private bool DeleteTask(string taskName, out string? error)
    {
        error = null;
        if (!IsRegistered(taskName)) return true;

        var result = RunSchtasks("/Delete", "/TN", taskName, "/F");
        if (result.ExitCode == 0)
        {
            _logger?.Info($"Задача Планировщика Windows «{taskName}» удалена.");
            return true;
        }

        error = $"не удалось удалить задачу из Планировщика Windows (код {result.ExitCode}). Запустите программу от имени администратора.";
        _logger?.Error($"Задача «{taskName}» не удалена: код {result.ExitCode}. {FirstLine(result.StdErr)}");
        return false;
    }

    private static string FirstLine(string text)
    {
        var line = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return line == null ? string.Empty : (line.Length > 240 ? line[..240] + "…" : line);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunSchtasks(params string[] arguments)
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            var psi = new ProcessStartInfo
            {
                FileName = File.Exists(exe) ? exe : "schtasks.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process == null) return (-1, string.Empty, "Не удалось запустить schtasks.exe.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (-1, string.Empty, "Превышено время ожидания schtasks.exe.");
            }
            Task.WaitAll(stdoutTask, stderrTask);
            return (process.ExitCode, stdoutTask.Result, stderrTask.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    /// <summary>Формирует XML задачи Планировщика Windows (SYSTEM, максимальные права, запуск без входа пользователя).</summary>
    public static string BuildTaskXml(BackupJob job, bool cleanup, string executablePath, DateTime nowLocal)
    {
        ArgumentNullException.ThrowIfNull(job);
        var schedule = cleanup ? job.CleanupSchedule : job.Schedule;
        var next = ScheduleCalculator.GetNextOccurrence(schedule, nowLocal)
                   ?? throw new BackupException("Невозможно зарегистрировать расписание: оно выключено или содержит ошибку.");

        if (!ScheduleCalculator.TryParseTime(schedule.Time, out var time))
            throw new BackupException("Невозможно зарегистрировать расписание: неверное время.");

        var boundary = next.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var description = cleanup
            ? $"ShadowBackup: очистка старых копий задания «{job.Name}»."
            : $"ShadowBackup: резервное копирование задания «{job.Name}» ({job.Type}).";

        var arguments = cleanup
            ? $"--cleanup-job \"{job.Id:D}\" --scheduled"
            : $"--run-job \"{job.Id:D}\" --scheduled";

        string triggerSchedule;
        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
                triggerSchedule = "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>";
                break;
            case ScheduleFrequency.Weekly:
                if (schedule.DaysOfWeek == null || schedule.DaysOfWeek.Count == 0)
                    throw new BackupException("Невозможно зарегистрировать расписание: не выбраны дни недели.");
                var orderedDays = new[]
                    {
                        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
                        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
                    }
                    .Where(d => schedule.DaysOfWeek.Contains(d))
                    .Select(d => d switch
                    {
                        DayOfWeek.Monday => "Monday",
                        DayOfWeek.Tuesday => "Tuesday",
                        DayOfWeek.Wednesday => "Wednesday",
                        DayOfWeek.Thursday => "Thursday",
                        DayOfWeek.Friday => "Friday",
                        DayOfWeek.Saturday => "Saturday",
                        _ => "Sunday"
                    });
                triggerSchedule = "<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek>" +
                                  string.Concat(orderedDays.Select(d => $"<{d} />")) +
                                  "</DaysOfWeek></ScheduleByWeek>";
                break;
            case ScheduleFrequency.Monthly:
                if (schedule.DayOfMonth < 1 || schedule.DayOfMonth > 28)
                    throw new BackupException("Невозможно зарегистрировать расписание: день месяца должен быть от 1 до 28.");
                triggerSchedule = "<ScheduleByMonth><DaysOfMonth><Day>" + schedule.DayOfMonth +
                                  "</Day></DaysOfMonth><Months>" +
                                  "<January /><February /><March /><April /><May /><June />" +
                                  "<July /><August /><September /><October /><November /><December />" +
                                  "</Months></ScheduleByMonth>";
                break;
            default:
                throw new BackupException("Неизвестная периодичность расписания.");
        }

        var workingDir = Path.GetDirectoryName(executablePath) ?? string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
        sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
        sb.AppendLine("  <RegistrationInfo>");
        sb.AppendLine("    <Author>ShadowBackup</Author>");
        sb.AppendLine("    <Description>" + SecurityElement.Escape(description) + "</Description>");
        sb.AppendLine("  </RegistrationInfo>");
        sb.AppendLine("  <Triggers>");
        sb.AppendLine("    <CalendarTrigger>");
        sb.AppendLine("      <StartBoundary>" + boundary + "</StartBoundary>");
        sb.AppendLine("      <Enabled>true</Enabled>");
        sb.AppendLine("      " + triggerSchedule);
        sb.AppendLine("    </CalendarTrigger>");
        sb.AppendLine("  </Triggers>");
        sb.AppendLine("  <Principals>");
        sb.AppendLine("    <Principal id=\"Author\">");
        sb.AppendLine("      <UserId>S-1-5-18</UserId>");
        sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
        sb.AppendLine("    </Principal>");
        sb.AppendLine("  </Principals>");
        sb.AppendLine("  <Settings>");
        sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
        sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
        sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
        sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
        sb.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
        sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
        sb.AppendLine("    <IdleSettings>");
        sb.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
        sb.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
        sb.AppendLine("    </IdleSettings>");
        sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
        sb.AppendLine("    <Enabled>true</Enabled>");
        sb.AppendLine("    <Hidden>false</Hidden>");
        sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
        sb.AppendLine("    <WakeToRun>false</WakeToRun>");
        sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
        sb.AppendLine("    <Priority>7</Priority>");
        sb.AppendLine("  </Settings>");
        sb.AppendLine("  <Actions Context=\"Author\">");
        sb.AppendLine("    <Exec>");
        sb.AppendLine("      <Command>" + SecurityElement.Escape(executablePath) + "</Command>");
        sb.AppendLine("      <Arguments>" + SecurityElement.Escape(arguments) + "</Arguments>");
        sb.AppendLine("      <WorkingDirectory>" + SecurityElement.Escape(workingDir) + "</WorkingDirectory>");
        sb.AppendLine("    </Exec>");
        sb.AppendLine("  </Actions>");
        sb.AppendLine("</Task>");
        return sb.ToString();
    }
}
