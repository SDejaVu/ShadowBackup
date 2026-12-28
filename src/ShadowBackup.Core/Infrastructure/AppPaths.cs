namespace ShadowBackup.Core.Infrastructure;

/// <summary>Пути данных приложения. Переменная SHADOWBACKUP_DATA_DIR позволяет использовать портативный каталог (например, для тестов UI).</summary>
public static class AppPaths
{
    public const string DataDirEnvVar = "SHADOWBACKUP_DATA_DIR";

    public static string DataDir
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable(DataDirEnvVar);
            if (!string.IsNullOrWhiteSpace(custom))
                return Path.GetFullPath(custom);

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ShadowBackup");
        }
    }

    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string LogFile => Path.Combine(LogDir, "shadowbackup.log");

    /// <summary>
    /// Возвращает существующий каталог, доступный для записи, даже если переменные TEMP/TMP не заданы
    /// или указывают на отсутствующий путь (частая проблема на серверах).
    /// </summary>
    public static string GetWritableTempDirectory()
    {
        var candidates = new List<string>();
        try
        {
            var systemTemp = Path.GetTempPath();
            if (!string.IsNullOrWhiteSpace(systemTemp)) candidates.Add(systemTemp);
        }
        catch
        {
            // TEMP/TMP могут быть не заданы или содержать недопустимый путь.
        }

        candidates.Add(Path.Combine(DataDir, "temp"));

        try
        {
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(exeDir)) candidates.Add(Path.Combine(exeDir, "temp"));
        }
        catch
        {
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "temp"));

        foreach (var candidate in candidates)
        {
            if (IsDirectoryWritable(candidate)) return candidate;
        }

        throw new IOException("Не удалось найти доступный для записи временный каталог (TEMP/TMP, ProgramData или папка программы).");
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(PathUtil.Ext(dir));
            var probe = Path.Combine(dir, ".shadowbackup-probe-" + Guid.NewGuid().ToString("N")[..8]);
            using (var stream = new FileStream(PathUtil.Ext(probe), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(1);
            }
            try { File.Delete(PathUtil.Ext(probe)); } catch { }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
