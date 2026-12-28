using System.Globalization;
using System.Security;
using System.Text;

namespace ShadowBackup.Core.Infrastructure;

public static class PathUtil
{
    public const string ExtendedPrefix = @"\\?\";
    public const string UncPrefix = @"\\?\UNC\";

    /// <summary>Добавляет префикс расширенного пути, чтобы операции работали с длинными путями и спецсимволами.</summary>
    public static string Ext(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        if (path.StartsWith(ExtendedPrefix, StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return UncPrefix + path[2..];
        return ExtendedPrefix + path;
    }

    public static string Combine(string dir, string name)
    {
        if (dir.EndsWith('\\') || dir.EndsWith('/')) return dir + name;
        return dir + "\\" + name;
    }

    /// <summary>Канонический абсолютный путь без завершающего разделителя (кроме корня диска).</summary>
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new BackupException("Путь не указан.");
        var full = Path.GetFullPath(path.Trim());
        if (full.Length > 3)
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    public static bool IsSameOrInside(string candidate, string parent)
    {
        var c = NormalizeForCompare(candidate);
        var p = NormalizeForCompare(parent);
        if (string.Equals(c, p, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = p.EndsWith('\\') ? p : p + "\\";
        return c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeForCompare(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    /// <summary>Проверяет, что относительный путь безопасен для склейки с каталогом восстановления.</summary>
    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        if (relativePath.StartsWith('\\') || relativePath.StartsWith('/')) return false;
        if (Path.IsPathRooted(relativePath)) return false;

        var invalid = Path.GetInvalidFileNameChars();
        var parts = relativePath.Split(new[] { '\\', '/' }, StringSplitOptions.None);
        foreach (var part in parts)
        {
            if (part.Length == 0 || part == "." || part == "..") return false;
            if (part.IndexOfAny(invalid) >= 0) return false;
        }
        return true;
    }

    /// <summary>Проверяет идентификатор набора/источника перед использованием в пути.</summary>
    public static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
        foreach (var ch in id)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-' || ch == '_')) return false;
        }
        return true;
    }

    public static string SanitizeComponent(string? value, string fallback = "item", int maxLength = 48)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            if (char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0 || ch == '\\' || ch == '/')
                sb.Append('_');
            else
                sb.Append(ch);
        }

        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length > maxLength) result = result[..maxLength].TrimEnd('.', ' ');
        return string.IsNullOrEmpty(result) ? fallback : result;
    }

    public static string MakeSourceLabel(string root)
    {
        var full = Path.GetFullPath(root);
        if (full.Length > 3) full = full.TrimEnd('\\', '/');

        var normalized = full.Replace(':', '_');
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal)) normalized = normalized[2..];

        var parts = normalized.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        var cleaned = parts.Select(p => SanitizeComponent(p, "disk", 32)).Where(p => p.Length > 0).ToList();
        if (cleaned.Count == 0) return "drive";

        // Для корня диска ("C:\\" -> "C_") добавляем понятное окончание, а в полном пути убираем лишнее подчёркивание.
        if (cleaned.Count == 1 && cleaned[0].EndsWith('_'))
        {
            cleaned[0] = cleaned[0].TrimEnd('_') + "_drive";
        }
        else if (cleaned.Count > 1 && cleaned[0].EndsWith('_'))
        {
            var trimmed = cleaned[0].TrimEnd('_');
            cleaned[0] = trimmed.Length > 0 ? trimmed : "disk";
        }
        var label = string.Join("_", cleaned);
        if (label.Length > 80) label = label[..80].TrimEnd('_');
        return string.IsNullOrEmpty(label) ? "source" : label;
    }

    public static bool IsDriveRootPath(string path)
    {
        return path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
               (path[2] == '\\' || path[2] == '/');
    }

    public static string FormatInvariantTime(TimeSpan time) =>
        string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", (int)time.TotalHours, time.Minutes);

    public static string ToLongPathIfNeeded(string path) => Ext(path);
}
