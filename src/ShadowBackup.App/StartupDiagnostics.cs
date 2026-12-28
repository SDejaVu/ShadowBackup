using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ShadowBackup.App;

/// <summary>
/// Ранняя диагностика запуска: пишет этапы старта и сведения о системе в %TEMP%\ShadowBackup-startup.log,
/// не требуя прав администратора и не завися от основного журнала в ProgramData.
/// </summary>
internal static class StartupDiagnostics
{
    private static readonly object Sync = new();
    private static string? _logPath;
    private static bool _initialized;

    public static string LogPath => _logPath ?? string.Empty;

    public static string AppVersion
    {
        get
        {
            var v = typeof(StartupDiagnostics).Assembly.GetName().Version;
            return v == null ? "1.0.1" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _logPath = ChooseWritablePath();
        Write($"=== Запуск ShadowBackup {AppVersion} ===");
        Write("Команда: " + Environment.CommandLine);
        foreach (var line in BuildSummaryLines()) Write(line);
    }

    public static void Write(string message)
    {
        var path = _logPath;
        if (string.IsNullOrEmpty(path)) return;
        lock (Sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 1_500_000)
                {
                    try { File.Move(path, path + ".old", overwrite: true); } catch { }
                }
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [pid {Environment.ProcessId}] {message.Replace("\r\n", " | ").Replace('\n', ' ').Replace('\r', ' ')}{Environment.NewLine}";
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var bytes = Encoding.UTF8.GetBytes(line);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
            catch
            {
                // Диагностика не должна мешать запуску.
            }
        }
    }

    private static string? ChooseWritablePath()
    {
        var candidates = new List<string>();
        try { candidates.Add(Path.Combine(Path.GetTempPath(), "ShadowBackup-startup.log")); } catch { }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ShadowBackup", "logs", "startup.log"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ShadowBackup-startup.log"));

        foreach (var candidate in candidates)
        {
            try
            {
                var dir = Path.GetDirectoryName(candidate);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var stream = new FileStream(candidate, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                return candidate;
            }
            catch
            {
                // пробуем следующий вариант
            }
        }
        return null;
    }

    public static string GetRegistryValue(string name)
    {
        try
        {
            var value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", name, null);
            return value?.ToString() ?? "не определено";
        }
        catch
        {
            return "не определено";
        }
    }

    public static List<string> BuildSummaryLines()
    {
        var lines = new List<string>
        {
            $"Приложение: {AppVersion}, каталог: {AppContext.BaseDirectory}",
            $"Процесс: {(Environment.Is64BitProcess ? "x64" : "x86")}, ОС: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            $"Среда .NET: {RuntimeInformation.FrameworkDescription}, CLR: {Environment.Version}",
            $"Windows: ProductName={GetRegistryValue("ProductName")}, EditionID={GetRegistryValue("EditionID")}, InstallationType={GetRegistryValue("InstallationType")}, Build={GetRegistryValue("CurrentBuildNumber")}.{GetRegistryValue("UBR")}",
            $"Пользователь: {Environment.UserDomainName}\\{Environment.UserName}, администратор: {(Core.Infrastructure.WindowsElevation.IsAdministrator() ? "да" : "нет")}, интерактивный сеанс: {(Environment.UserInteractive ? "да" : "нет")}, SessionId: {GetSessionId()}",
            $"Тип поставки: {(File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll")) ? "папочная self-contained (coreclr.dll рядом)" : "single-file или запуск через общую среду .NET (coreclr.dll рядом отсутствует)")}",
            TempSummary(),
            $"ProgramData\\ShadowBackup: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ShadowBackup")} (запись: {(IsDirectoryWritableOrCanCreate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ShadowBackup", "logs")) ? "да" : "нет")})",
            $"Журнал раннего запуска: {(string.IsNullOrEmpty(LogPath) ? "недоступен" : LogPath)}"
        };

        var envDataDir = Environment.GetEnvironmentVariable(Core.Infrastructure.AppPaths.DataDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDataDir)) lines.Add($"SHADOWBACKUP_DATA_DIR: {envDataDir}");

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            lines.Add($"ProcessPath: {exe}");
            lines.Add($"Zone.Identifier (метка скачанного файла): {HasZoneIdentifier(exe)}");
        }
        return lines;
    }

    private static string TempSummary()
    {
        try
        {
            var temp = Path.GetTempPath();
            return $"TEMP: {temp} (запись: {(IsDirectoryWritable(temp) ? "да" : "нет")}), TMP={Environment.GetEnvironmentVariable("TMP") ?? "<не задан>"}";
        }
        catch (Exception ex)
        {
            return "TEMP: недоступен (" + ex.Message + "), TMP=" + (Environment.GetEnvironmentVariable("TMP") ?? "<не задан>");
        }
    }

    private static int GetSessionId()
    {
        try { return Process.GetCurrentProcess().SessionId; }
        catch { return -1; }
    }

    public static bool IsDirectoryWritable(string dir)
    {
        var probe = Path.Combine(dir, ".shadowbackup-write-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(1);
            }
            File.Delete(probe);
            return true;
        }
        catch
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            return false;
        }
    }

    private static bool IsDirectoryWritableOrCanCreate(string dir) => IsDirectoryWritable(dir);

    private static string HasZoneIdentifier(string exePath)
    {
        try
        {
            var streamPath = exePath + ":Zone.Identifier";
            using var stream = new FileStream(streamPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return "есть (файл может блокироваться Windows — выполните Unblock-File)";
        }
        catch
        {
            return "нет";
        }
    }

    public static string GetInstallationType() => GetRegistryValue("InstallationType");

    public static string SafeException(Exception ex) => ex.GetType().FullName + ": " + ex.Message;
}
