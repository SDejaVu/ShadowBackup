using System.Text;

namespace ShadowBackup.Core.Infrastructure;

public static class FileSystemUtil
{
    public static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(PathUtil.Ext(path));
    }

    public static void WriteAllTextAtomic(string path, string content, bool keepBackup)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) EnsureDirectory(directory);

        var extPath = PathUtil.Ext(path);
        var extTmp = PathUtil.Ext(path + ".tmp-" + Guid.NewGuid().ToString("N"));
        var extBak = PathUtil.Ext(path + ".bak");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        try
        {
            File.WriteAllText(extTmp, content, utf8);

            if (File.Exists(extPath))
            {
                if (keepBackup)
                {
                    try { File.Copy(extPath, extBak, overwrite: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }

                try
                {
                    File.Replace(extTmp, extPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
                {
                    File.Move(extTmp, extPath, overwrite: true);
                }
            }
            else
            {
                File.Move(extTmp, extPath);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(extTmp)) File.Delete(extTmp);
            }
            catch
            {
                // Временный файл не должен маскировать исходную ошибку.
            }
        }
    }

    public static void DeleteDirectoryRobust(string path)
    {
        var ext = PathUtil.Ext(path);
        if (!Directory.Exists(ext)) return;

        try
        {
            Directory.Delete(ext, recursive: true);
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Снимаем атрибуты "только чтение" и пробуем ещё раз.
            ClearAttributesRecursive(ext);
            Directory.Delete(ext, recursive: true);
        }
    }

    private static void ClearAttributesRecursive(string extDir)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false
        };

        foreach (var entry in Directory.EnumerateFileSystemEntries(extDir, "*", options))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                var isDir = (attrs & FileAttributes.Directory) != 0;
                var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
                File.SetAttributes(entry, FileAttributes.Normal);
                if (isDir && !isReparse) ClearAttributesRecursive(entry);
            }
            catch
            {
                // Продолжаем: итоговая ошибка удаления всплывёт в Directory.Delete.
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))} {units[unit]}"
            : $"{value.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))} {units[unit]}";
    }
}
