using System.Security;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

/// <summary>Как читать источник: обычный путь или путь внутри теневой копии тома.</summary>
public sealed class SourceReadContext
{
    public string SourceId { get; init; } = string.Empty;
    public string OriginalPath { get; init; } = string.Empty;
    public string Root { get; init; } = string.Empty;
    public string ReadRoot { get; init; } = string.Empty;
    public bool IsSingleFile { get; init; }

    public string GetReadFilePath(string relativePath) => PathUtil.Combine(ReadRoot, relativePath.Replace('\\', '/'));
}

public sealed class ScannedItem
{
    public string Key { get; init; } = string.Empty;
    public string SourceId { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long Length { get; init; }
    public long LastWriteUtcTicks { get; init; }
}

public sealed class ScanResult
{
    public Dictionary<string, ScannedItem> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ManifestSource> Sources { get; } = new();
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }
    public long TotalFileBytes { get; set; }
    public int SkippedReparsePoints { get; set; }
}

public static class SourceScanner
{
    public static ScanResult Scan(
        BackupJob job,
        IReadOnlyDictionary<string, SourceReadContext> contexts,
        ExclusionMatcher matcher,
        Action<string>? onScanning = null,
        CancellationToken cancellationToken = default)
    {
        var result = new ScanResult();
        foreach (var source in job.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!contexts.TryGetValue(source.Id, out var ctx))
                throw new BackupException($"Внутренняя ошибка: нет контекста чтения для источника «{source.Path}».");

            onScanning?.Invoke(source.Path);
            result.Sources.Add(new ManifestSource { Id = ctx.SourceId, Root = ctx.Root });

            if (ctx.IsSingleFile)
                ScanSingleFile(ctx, result, cancellationToken);
            else
                ScanDirectory(ctx, matcher, result, cancellationToken);
        }
        return result;
    }

    private static void ScanSingleFile(SourceReadContext ctx, ScanResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fileName = Path.GetFileName(ctx.OriginalPath);
        var readFile = PathUtil.Combine(ctx.ReadRoot, fileName);

        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(PathUtil.Ext(readFile));
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            throw new BackupException($"Источник недоступен: «{ctx.OriginalPath}». {ex.Message}", ex);
        }

        if ((attrs & FileAttributes.Directory) != 0)
            throw new BackupException($"Источник «{ctx.OriginalPath}» изменил тип: ожидался файл, найдена папка.");
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            result.SkippedReparsePoints++;
            return;
        }

        try
        {
            var info = new FileInfo(PathUtil.Ext(readFile));
            var item = new ScannedItem
            {
                Key = ChainHelper.MakeKey(ctx.SourceId, fileName),
                SourceId = ctx.SourceId,
                RelativePath = fileName,
                IsDirectory = false,
                Length = info.Length,
                LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks
            };
            result.Items[item.Key] = item;
            result.FileCount = 1;
            result.TotalFileBytes = item.Length;
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            throw new BackupException($"Не удалось прочитать файл «{ctx.OriginalPath}»: {ex.Message}", ex);
        }
    }

    private static void ScanDirectory(SourceReadContext ctx, ExclusionMatcher matcher, ScanResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rootAttrs = GetAttributesOrThrow(ctx.ReadRoot, ctx.OriginalPath);
        if ((rootAttrs & FileAttributes.Directory) == 0)
            throw new BackupException($"Источник «{ctx.OriginalPath}» изменил тип: ожидалась папка.");
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
        {
            result.SkippedReparsePoints++;
            return;
        }

        var stack = new Stack<(string ReadDir, string RelativeDir)>();
        stack.Push((ctx.ReadRoot, string.Empty));
        var currentDisplayPath = ctx.OriginalPath;

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (readDir, relativeDir) = stack.Pop();
            currentDisplayPath = relativeDir.Length == 0
                ? ctx.OriginalPath
                : PathUtil.Combine(ctx.Root, relativeDir);

            IEnumerator<string>? enumerator = null;
            try
            {
                enumerator = Directory.EnumerateFileSystemEntries(PathUtil.Ext(readDir)).GetEnumerator();
                while (enumerator.MoveNext())
                {
                    ct.ThrowIfCancellationRequested();
                    var raw = enumerator.Current;
                    var name = Path.GetFileName(raw);
                    if (string.IsNullOrEmpty(name)) continue;

                    var relativePath = relativeDir.Length == 0 ? name : relativeDir + "\\" + name;
                    var readFull = PathUtil.Combine(readDir, name);
                    currentDisplayPath = PathUtil.Combine(ctx.Root, relativePath);

                    var attrs = File.GetAttributes(PathUtil.Ext(readFull));
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        // Символические ссылки и точки монтирования не обходим: это защищает от циклов
                        // и выхода за пределы выбранного источника.
                        result.SkippedReparsePoints++;
                        continue;
                    }

                    var isDirectory = (attrs & FileAttributes.Directory) != 0;
                    if (matcher.IsExcluded(relativePath, name, isDirectory))
                        continue;

                    if (isDirectory)
                    {
                        var item = new ScannedItem
                        {
                            Key = ChainHelper.MakeKey(ctx.SourceId, relativePath),
                            SourceId = ctx.SourceId,
                            RelativePath = relativePath,
                            IsDirectory = true
                        };
                        result.Items[item.Key] = item;
                        result.DirectoryCount++;
                        stack.Push((readFull, relativePath));
                    }
                    else
                    {
                        var info = new FileInfo(PathUtil.Ext(readFull));
                        var item = new ScannedItem
                        {
                            Key = ChainHelper.MakeKey(ctx.SourceId, relativePath),
                            SourceId = ctx.SourceId,
                            RelativePath = relativePath,
                            IsDirectory = false,
                            Length = info.Length,
                            LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks
                        };
                        result.Items[item.Key] = item;
                        result.FileCount++;
                        result.TotalFileBytes += item.Length;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw new BackupException($"Не удалось прочитать «{currentDisplayPath}»: {ex.Message}", ex);
            }
            finally
            {
                enumerator?.Dispose();
            }
        }
    }

    private static FileAttributes GetAttributesOrThrow(string readPath, string displayPath)
    {
        try
        {
            return File.GetAttributes(PathUtil.Ext(readPath));
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            throw new BackupException($"Источник недоступен: «{displayPath}». {ex.Message}", ex);
        }
    }

    private static bool IsIoError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException or ArgumentException;
}
