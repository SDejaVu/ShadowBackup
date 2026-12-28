using System.Text;

namespace ShadowBackup.Core.Infrastructure;

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
}

public sealed class FileLogger : IAppLogger
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly object _sync = new();

    public string LogFilePath { get; }

    public FileLogger(string? logFilePath = null)
    {
        LogFilePath = logFilePath ?? AppPaths.LogFile;
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        try
        {
            lock (_sync)
            {
                EnsureDirectory();
                RotateIfNeeded();
                var clean = (message ?? string.Empty).Replace("\r\n", " | ").Replace('\n', ' ').Replace('\r', ' ');
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {clean}{Environment.NewLine}";

                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        using var stream = new FileStream(
                            PathUtil.Ext(LogFilePath),
                            FileMode.Append,
                            FileAccess.Write,
                            FileShare.ReadWrite,
                            bufferSize: 4096,
                            FileOptions.None);
                        using var writer = new StreamWriter(stream, Utf8NoBom);
                        writer.Write(line);
                        writer.Flush();
                        return;
                    }
                    catch (IOException) when (attempt < 4)
                    {
                        Thread.Sleep(20 * (attempt + 1));
                    }
                }
            }
        }
        catch
        {
            // Журналирование никогда не должно ронять резервное копирование.
        }
    }

    private void EnsureDirectory()
    {
        var dir = Path.GetDirectoryName(LogFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(PathUtil.Ext(dir));
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(PathUtil.Ext(LogFilePath));
        if (!info.Exists || info.Length < MaxBytes) return;

        var old = LogFilePath + ".old";
        try
        {
            File.Move(PathUtil.Ext(LogFilePath), PathUtil.Ext(old), overwrite: true);
        }
        catch
        {
            try { File.Delete(PathUtil.Ext(old)); File.Move(PathUtil.Ext(LogFilePath), PathUtil.Ext(old)); }
            catch { /* останемся в текущем файле */ }
        }
    }

    public string ReadTail(int maxLines = 800)
    {
        try
        {
            lock (_sync)
            {
                var ext = PathUtil.Ext(LogFilePath);
                if (!File.Exists(ext)) return string.Empty;

                using var stream = new FileStream(ext, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var content = reader.ReadToEnd();
                var lines = content.Replace("\r\n", "\n").Split('\n');
                if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
                if (lines.Length <= maxLines) return string.Join(Environment.NewLine, lines);
                return string.Join(Environment.NewLine, lines[^maxLines..]);
            }
        }
        catch (Exception ex)
        {
            return $"Не удалось прочитать журнал: {ex.Message}";
        }
    }
}
