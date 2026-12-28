using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = new();
    private static readonly BackupEngine Engine = new();

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 2 && args[0] == "--emit-tasks")
        {
            EmitTaskXmlSamples(args[1]);
            return 0;
        }
        Console.WriteLine("ShadowBackup.Core — интеграционные тесты");
        Console.WriteLine("==========================================");

        var tests = new (string Name, Func<Task> Body)[]
        {
            ("Полный бэкап, исключения, скрытые файлы и восстановление", TestFullBackupAndRestore),
            ("Инкрементальный бэкап: цепочка, изменения, удаления", TestIncrementalChain),
            ("Дифференциальный бэкап: база — полный, затем переход на инкрементальный", TestDifferentialChain),
            ("Замена файла папкой и папки файлом", TestTypeTransitions),
            ("Автоматический полный бэкап по FullEveryDays", TestFullPromotion),
            ("Одиночный файл как источник", TestSingleFileSource),
            ("Восстановление в исходные папки", TestRestoreOriginalLocations),
            ("Повреждение payload: контрольная сумма и сохранность цели", TestCorruptPayload),
            ("Повреждённая цепочка: откат к полному бэкапу", TestBrokenChainFallback),
            ("Политика хранения: возраст, количество, полные, цепочки", TestRetentionPlanner),
            ("Очистка: реальное удаление каталогов и каталог", TestCleanupActual),
            ("Восстановление каталога из .bak", TestCatalogRecovery),
            ("Блокировка задания от параллельного запуска", TestJobLock),
            ("Настройки программы и файл статуса выполнения", TestSettingsAndRunStatus),
            ("Многопоточное копирование и восстановление", TestParallelCopyAndRestore),
            ("Просмотр содержимого копии и выборочное восстановление", TestBrowseAndSelectiveRestore),
            ("Планировщик службы Windows: расписание и догоняющий запуск", TestServiceScheduler),
            ("Защита от рекурсивного копирования на уровне движка", TestRuntimeOverlapGuard),
            ("VSS без прав администратора: ошибка и резервный режим", TestVssFallback),
            ("Маппинг путей теневой копии", TestVssPathMapping),
            ("Расписание: следующие запуски", TestScheduleCalculator),
            ("XML задач Планировщика Windows", TestTaskXml),
            ("Синтаксис вспомогательного скрипта VSS", TestVssScriptSyntax),
            ("Валидация заданий", TestValidation),
            ("Маски исключений", TestExclusionMatcher),
            ("Длинные пути (>260 символов)", TestLongPaths)
        };

        var filter = args.Length > 0 ? args[0] : null;
        foreach (var (name, body) in tests)
        {
            if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await body();
                _passed++;
                Console.WriteLine($"  OK   {name} ({sw.ElapsedMilliseconds} мс)");
            }
            catch (Exception ex)
            {
                _failed++;
                Failures.Add(name + ": " + ex.Message);
                Console.WriteLine($"  FAIL {name} ({sw.ElapsedMilliseconds} мс)");
                Console.WriteLine("       " + ex.GetType().Name + ": " + ex.Message);
                Console.WriteLine("       " + (ex.StackTrace ?? string.Empty).Split('\n').FirstOrDefault()?.Trim());
            }
        }

        Console.WriteLine("==========================================");
        Console.WriteLine($"Пройдено: {_passed}, ошибок: {_failed}");
        if (_failed > 0)
        {
            foreach (var f in Failures) Console.WriteLine("  - " + f);
            return 1;
        }
        return 0;
    }

    private static void EmitTaskXmlSamples(string dir)
    {
        Directory.CreateDirectory(dir);
        var now = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Local);
        var samples = new (string File, ScheduleConfig Schedule, bool Cleanup)[]
        {
            ("daily.xml", new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "03:00" }, false),
            ("weekly.xml", new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Weekly, Time = "23:30", DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday } }, false),
            ("monthly.xml", new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "04:15", DayOfMonth = 5 }, false),
            ("cleanup-monthly.xml", new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "04:15", DayOfMonth = 5 }, true)
        };
        foreach (var (file, schedule, cleanup) in samples)
        {
            var job = Defaults.CreateJob();
            job.Id = Guid.Parse("11111111-2222-3333-4444-555555555555");
            job.Name = "Проверка схемы";
            job.Schedule = schedule;
            job.CleanupSchedule = schedule;
            var xml = TaskSchedulerService.BuildTaskXml(job, cleanup, @"C:\Windows\System32\cmd.exe", now);
            File.WriteAllText(Path.Combine(dir, file), xml, new UnicodeEncoding(false, true));
        }
    }

    // ---------- Инфраструктура тестов ----------

    private sealed class TestDir : IDisposable
    {
        public string Root { get; }

        public TestDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "ShadowBackupTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(PathUtil.Ext(Root));
        }

        public string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

        public void Dispose()
        {
            try { FileSystemUtil.DeleteDirectoryRobust(Root); } catch { }
        }
    }

    private static void Write(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(PathUtil.Ext(dir));
        File.WriteAllText(PathUtil.Ext(path), text, new UTF8Encoding(false));
    }

    private static void WriteBytes(string path, byte[] data)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(PathUtil.Ext(dir));
        File.WriteAllBytes(PathUtil.Ext(path), data);
    }

    private static string Read(string path) => File.ReadAllText(PathUtil.Ext(path));
    private static bool Exists(string path) => File.Exists(PathUtil.Ext(path));
    private static bool DirExists(string path) => Directory.Exists(PathUtil.Ext(path));
    private static void SetMtime(string path, DateTime utc) => File.SetLastWriteTimeUtc(PathUtil.Ext(path), utc);

    private static BackupJob NewJob(TestDir td, string name, BackupType type, params string[] sources)
    {
        var job = Defaults.CreateJob();
        job.Id = Guid.NewGuid();
        job.Name = name;
        job.Destination = td.P("dest");
        job.Sources = sources.Select(s => new SourceItem { Id = Guid.NewGuid().ToString("N")[..8], Path = s }).ToList();
        job.Type = type;
        job.UseVss = false;
        job.FallbackToLive = false;
        job.FullEveryDays = 7;
        job.ExcludePatterns = new List<string>();
        JobStorage.EnsureStorageFolder(job);
        return job;
    }

    private static string Restored(TestDir td, string target, string originalSourceRoot, string rel) =>
        Path.Combine(target, PathUtil.MakeSourceLabel(originalSourceRoot), rel.Replace('\\', Path.DirectorySeparatorChar));

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what}: ожидалось «{expected}», получено «{actual}»");
    }

    private static async Task<T> AssertThrowsAsync<T>(Func<Task> action, string what) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new Exception($"{what}: ожидалось исключение {typeof(T).Name}, получено {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception($"{what}: ожидалось исключение {typeof(T).Name}, но операция завершилась успешно");
    }

    // ---------- Тесты ----------

    private static async Task TestFullBackupAndRestore()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "alpha");
        Write(Path.Combine(src, "sub", "b.bin"), new string('B', 300_000));
        Write(Path.Combine(src, "sub", "skip.tmp"), "temp");
        Write(Path.Combine(src, "hidden.txt"), "hidden");
        File.SetAttributes(PathUtil.Ext(Path.Combine(src, "hidden.txt")), FileAttributes.Hidden);
        Directory.CreateDirectory(PathUtil.Ext(Path.Combine(src, "empty")));

        var job = NewJob(td, "Полный тест", BackupType.Full, src);
        job.ExcludePatterns.Add("*.tmp");

        var result = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, result.Set.Type, "Тип набора");
        AssertEqual<string?>(null, result.Set.BaseSetId, "База полного набора");
        AssertEqual(3, result.Set.FilesAdded, "Добавлено файлов");
        AssertEqual(0, result.Set.FilesModified, "Изменено файлов");
        AssertEqual(3, result.Set.TotalFiles, "Всего файлов");
        AssertEqual(300_000L + "alpha".Length + "hidden".Length, result.Set.StoredBytes, "Объём сохранённых данных");
        AssertTrue(!result.UsedShadowCopy, "VSS должен быть выключен");
        AssertTrue(DirExists(JobStorage.GetRoot(job)), "Папка хранения должна существовать");
        AssertTrue(Exists(JobStorage.GetManifestPath(JobStorage.GetRoot(job), result.Set.Id)), "Манифест должен существовать");

        var catalog = new CatalogStore().Load(JobStorage.GetRoot(job));
        AssertEqual(1, catalog.Sets.Count, "Наборов в каталоге");

        var target = td.P("restore");
        var restore = await new RestoreEngine().RestoreAsync(job, result.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target });
        AssertEqual(3, restore.FilesRestored, "Восстановлено файлов");
        AssertEqual(2, restore.DirectoriesRestored, "Явных папок восстановлено");
        AssertEqual("alpha", Read(Restored(td, target, src, "a.txt")), "a.txt");
        AssertEqual(new string('B', 300_000), Read(Restored(td, target, src, @"sub\b.bin")), "b.bin");
        AssertEqual("hidden", Read(Restored(td, target, src, "hidden.txt")), "hidden.txt");
        AssertTrue(!Exists(Restored(td, target, src, @"sub\skip.tmp")), "Исключённый файл не должен восстанавливаться");
        AssertTrue(DirExists(Restored(td, target, src, "empty")), "Пустая папка должна восстановиться");
        AssertEqual(File.GetLastWriteTimeUtc(PathUtil.Ext(Path.Combine(src, "a.txt"))),
            File.GetLastWriteTimeUtc(PathUtil.Ext(Restored(td, target, src, "a.txt"))), "Время изменения файла");
    }

    private static async Task TestIncrementalChain()
    {
        using var td = new TestDir();
        var src = td.P("src");
        var dest = td.P("dest");
        Write(Path.Combine(src, "a.txt"), "one");
        Write(Path.Combine(src, "b.txt"), "two");
        Write(Path.Combine(src, "keep", "k.txt"), "k");

        var job = NewJob(td, "Инкрементальный тест", BackupType.Incremental, src);
        var full = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, full.Set.Type, "Первый запуск должен быть полным");

        await Task.Delay(20);
        Write(Path.Combine(src, "a.txt"), "one-plus");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(2));
        File.Delete(PathUtil.Ext(Path.Combine(src, "b.txt")));
        File.Delete(PathUtil.Ext(Path.Combine(src, "keep", "k.txt")));
        Directory.Delete(PathUtil.Ext(Path.Combine(src, "keep")));
        Write(Path.Combine(src, "c.txt"), "three");
        Directory.CreateDirectory(PathUtil.Ext(Path.Combine(src, "empty2")));
        Write(Path.Combine(src, "ignored.tmp"), "ignored");
        job.ExcludePatterns.Add("*.tmp");

        var inc1 = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, inc1.Set.Type, "Тип второго набора");
        AssertEqual(full.Set.Id, inc1.Set.BaseSetId, "База инкрементального");
        AssertEqual(1, inc1.Set.FilesAdded, "Добавлено файлов (c.txt)");
        AssertEqual(1, inc1.Set.FilesModified, "Изменено файлов (a.txt)");
        AssertEqual(2, inc1.Set.FilesDeleted, "Удалено файлов (b.txt, k.txt)");
        AssertEqual(2, inc1.Set.TotalFiles, "Всего файлов в снимке");
        AssertEqual((long)("one-plus".Length + "three".Length), inc1.Set.StoredBytes, "Скопировано в инкрементальном наборе");

        var root = JobStorage.GetRoot(job);
        var payloadDir = Path.Combine(JobStorage.GetSetDir(root, inc1.Set.Id), "payload");
        var payloadFiles = Directory.GetFiles(PathUtil.Ext(payloadDir), "*", SearchOption.AllDirectories);
        AssertEqual(2, payloadFiles.Length, "В payload инкрементального набора только изменённые файлы");
        AssertTrue(payloadFiles.All(p => !p.EndsWith("skip.tmp", StringComparison.OrdinalIgnoreCase)), "Исключённые файлы не копируются");

        var target1 = td.P("restore1");
        await new RestoreEngine().RestoreAsync(job, inc1.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target1 });
        AssertEqual("one-plus", Read(Restored(td, target1, src, "a.txt")), "a.txt после инкремента");
        AssertEqual("three", Read(Restored(td, target1, src, "c.txt")), "c.txt после инкремента");
        AssertTrue(!Exists(Restored(td, target1, src, "b.txt")), "b.txt должен отсутствовать в снимке");
        AssertTrue(!DirExists(Restored(td, target1, src, "keep")), "Удалённая папка не должна восстанавливаться");
        AssertTrue(DirExists(Restored(td, target1, src, "empty2")), "Новая пустая папка должна восстановиться");
        AssertTrue(!Exists(Restored(td, target1, src, "ignored.tmp")), "Исключённый файл не должен восстанавливаться");

        // Третий набор — инкрементальный от предыдущего инкрементального.
        await Task.Delay(20);
        Write(Path.Combine(src, "c.txt"), "three-plus");
        SetMtime(Path.Combine(src, "c.txt"), DateTime.UtcNow.AddMinutes(4));
        var inc2 = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, inc2.Set.Type, "Тип третьего набора");
        AssertEqual(inc1.Set.Id, inc2.Set.BaseSetId, "База третьего набора — предыдущий инкрементальный");
        AssertEqual(1, inc2.Set.FilesModified, "Изменено файлов в третьем наборе");
        AssertEqual("3 набора(ов)", inc2.ChainLabel, "Длина цепочки");

        var catalog = new CatalogStore().Load(root);
        var chain = ChainHelper.GetChain(catalog, root, inc2.Set.Id);
        AssertEqual(3, chain.Count, "Цепочка из трёх наборов");
        AssertEqual(full.Set.Id, chain[0].Id, "Начало цепочки — полный набор");
        AssertEqual(inc1.Set.Id, chain[1].Id, "Середина цепочки");
        AssertEqual(inc2.Set.Id, chain[2].Id, "Конец цепочки");

        var target2 = td.P("restore2");
        await new RestoreEngine().RestoreAsync(job, inc2.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target2 });
        AssertEqual("one-plus", Read(Restored(td, target2, src, "a.txt")), "a.txt в третьем снимке");
        AssertEqual("three-plus", Read(Restored(td, target2, src, "c.txt")), "c.txt в третьем снимке");
        AssertTrue(!Exists(Restored(td, target2, src, "b.txt")), "b.txt отсутствует в третьем снимке");

        // Восстановление более старого набора не должно «затягивать» новые изменения.
        var targetOld = td.P("restore-old");
        await new RestoreEngine().RestoreAsync(job, inc1.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = targetOld });
        AssertEqual("three", Read(Restored(td, targetOld, src, "c.txt")), "Старый снимок должен содержать старую версию c.txt");
    }

    private static async Task TestDifferentialChain()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a0");
        Write(Path.Combine(src, "b.txt"), "b0");

        var job = NewJob(td, "Дифференциальный тест", BackupType.Differential, src);
        var full = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, full.Set.Type, "Первый запуск — полный");

        await Task.Delay(20);
        Write(Path.Combine(src, "a.txt"), "a1");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(2));
        var diff1 = await Engine.RunAsync(job);
        AssertEqual(BackupType.Differential, diff1.Set.Type, "Второй набор — дифференциальный");
        AssertEqual(full.Set.Id, diff1.Set.BaseSetId, "База дифференциального — полный набор");
        AssertEqual(1, diff1.Set.FilesModified, "Изменён только a.txt");
        AssertEqual(0, diff1.Set.FilesAdded, "Лишних добавлений нет");
        AssertEqual(2, diff1.Set.TotalFiles, "В снимке оба файла");

        await Task.Delay(20);
        Write(Path.Combine(src, "b.txt"), "b1");
        SetMtime(Path.Combine(src, "b.txt"), DateTime.UtcNow.AddMinutes(3));
        Write(Path.Combine(src, "d.txt"), "d0");
        var diff2 = await Engine.RunAsync(job);
        AssertEqual(BackupType.Differential, diff2.Set.Type, "Третий набор — дифференциальный");
        AssertEqual(full.Set.Id, diff2.Set.BaseSetId, "Второй дифференциальный тоже основан на полном");
        AssertEqual(1, diff2.Set.FilesAdded, "Добавлен d.txt");
        AssertEqual(2, diff2.Set.FilesModified, "Изменены a.txt и b.txt относительно полного");
        AssertEqual((long)("a1".Length + "b1".Length + "d0".Length), diff2.Set.StoredBytes, "Дифференциальный хранит все изменения с момента полного");
        AssertEqual(2, ChainHelper.GetChain(new CatalogStore().Load(JobStorage.GetRoot(job)), JobStorage.GetRoot(job), diff2.Set.Id).Count, "Цепочка диффа — полный + один дифф");

        var target = td.P("restore-diff");
        await new RestoreEngine().RestoreAsync(job, diff2.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target });
        AssertEqual("a1", Read(Restored(td, target, src, "a.txt")), "a.txt в диффе");
        AssertEqual("b1", Read(Restored(td, target, src, "b.txt")), "b.txt в диффе");
        AssertEqual("d0", Read(Restored(td, target, src, "d.txt")), "d.txt в диффе");

        // Переключили тип задания на инкрементальный: база — последний завершённый набор (дифф).
        job.Type = BackupType.Incremental;
        await Task.Delay(20);
        Write(Path.Combine(src, "b.txt"), "b2");
        SetMtime(Path.Combine(src, "b.txt"), DateTime.UtcNow.AddMinutes(5));
        var inc = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, inc.Set.Type, "После смены типа — инкрементальный");
        AssertEqual(diff2.Set.Id, inc.Set.BaseSetId, "База инкрементального — последний дифференциальный");
        AssertEqual(1, inc.Set.FilesModified, "Инкрементальный копирует только изменение после диффа");
        var target2 = td.P("restore-diff-inc");
        await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target2 });
        AssertEqual("a1", Read(Restored(td, target2, src, "a.txt")), "a.txt в цепочке полный→дифф→инкрементальный");
        AssertEqual("b2", Read(Restored(td, target2, src, "b.txt")), "b.txt в цепочке полный→дифф→инкрементальный");
        AssertEqual("d0", Read(Restored(td, target2, src, "d.txt")), "d.txt в цепочке полный→дифф→инкрементальный");

        // Удаление старого дифференциального набора не должно ломать последнюю цепочку (она на него не ссылается).
        var root = JobStorage.GetRoot(job);
        var catalog = new CatalogStore().Load(root);
        catalog.Sets.RemoveAll(s => s.Id == diff1.Set.Id);
        new CatalogStore().Save(root, catalog);
        FileSystemUtil.DeleteDirectoryRobust(JobStorage.GetSetDir(root, diff1.Set.Id));
        var target3 = td.P("restore-diff-no-diff1");
        await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target3 });
        AssertEqual("a1", Read(Restored(td, target3, src, "a.txt")), "Цепочка не зависит от удалённого diff1");
    }

    private static async Task TestTypeTransitions()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "x"), "file-x");
        Write(Path.Combine(src, "d", "inner.txt"), "inner");

        var job = NewJob(td, "Смена типов", BackupType.Incremental, src);
        await Engine.RunAsync(job);

        await Task.Delay(20);
        File.Delete(PathUtil.Ext(Path.Combine(src, "x")));
        Write(Path.Combine(src, "x", "child.txt"), "child");
        File.Delete(PathUtil.Ext(Path.Combine(src, "d", "inner.txt")));
        Directory.Delete(PathUtil.Ext(Path.Combine(src, "d")));
        Write(Path.Combine(src, "d"), "file-d");

        var inc = await Engine.RunAsync(job);
        AssertEqual(2, inc.Set.FilesAdded, "Добавлены child.txt и файл d на месте папки");
        AssertEqual(0, inc.Set.FilesModified, "Замена папки файлом учитывается как новый файл");
        AssertEqual(1, inc.Set.FilesDeleted, "Удалён d\\inner.txt");

        var target = td.P("restore");
        await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target });
        AssertTrue(DirExists(Restored(td, target, src, "x")), "x должен стать папкой");
        AssertEqual("child", Read(Restored(td, target, src, @"x\child.txt")), "x\\child.txt");
        AssertTrue(!DirExists(Restored(td, target, src, "d")), "d должен стать файлом, а не папкой");
        AssertEqual("file-d", Read(Restored(td, target, src, "d")), "d как файл");
        AssertTrue(!Exists(Restored(td, target, src, @"d\inner.txt")), "старого inner.txt быть не должно");
    }

    private static async Task TestFullPromotion()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "f.txt"), "data");
        var job = NewJob(td, "Автополный", BackupType.Incremental, src);
        job.FullEveryDays = 7;

        var first = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, first.Set.Type, "Первый запуск — полный");

        await Task.Delay(20);
        Write(Path.Combine(src, "g.txt"), "more");
        var second = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, second.Set.Type, "Свежий полный — инкрементальный");

        // Искусственно «состарим» полный набор.
        var root = JobStorage.GetRoot(job);
        var store = new CatalogStore();
        var catalog = store.Load(root);
        var full = catalog.Sets.Single(s => s.Id == first.Set.Id);
        full.CreatedUtc = DateTime.UtcNow.AddDays(-8);
        full.CompletedUtc = DateTime.UtcNow.AddDays(-8);
        store.Save(root, catalog);

        await Task.Delay(20);
        Write(Path.Combine(src, "h.txt"), "new");
        var promoted = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, promoted.Set.Type, "Просроченный полный — создаётся новый полный");
        AssertEqual<string?>(null, promoted.Set.BaseSetId, "Новый полный не имеет базы");
        AssertEqual(3, promoted.Set.TotalFiles, "Все три файла в новом полном");
        AssertEqual(3, promoted.Set.FilesAdded, "Все файлы скопированы заново");

        await Task.Delay(20);
        Write(Path.Combine(src, "h.txt"), "new2");
        SetMtime(Path.Combine(src, "h.txt"), DateTime.UtcNow.AddMinutes(1));
        var after = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, after.Set.Type, "После нового полного — снова инкрементальный");
        AssertEqual(promoted.Set.Id, after.Set.BaseSetId, "База — новый полный");

        // FullEveryDays = 0 — принудительный полный не создаётся.
        job.FullEveryDays = 0;
        catalog = store.Load(root);
        var latestFull = catalog.Sets.Where(s => s.Type == BackupType.Full).OrderBy(s => s.CreatedUtc).Last();
        latestFull.CreatedUtc = DateTime.UtcNow.AddDays(-100);
        store.Save(root, catalog);
        await Task.Delay(20);
        Write(Path.Combine(src, "i.txt"), "i");
        var noForced = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, noForced.Set.Type, "FullEveryDays=0 не форсирует полный");
    }

    private static async Task TestSingleFileSource()
    {
        using var td = new TestDir();
        var dir = td.P("single");
        var file = Path.Combine(dir, "document.txt");
        Write(file, "v1");
        Write(Path.Combine(dir, "neighbor.txt"), "not-included");
        var job = NewJob(td, "Одиночный файл", BackupType.Incremental, file);

        var full = await Engine.RunAsync(job);
        AssertEqual(1, full.Set.TotalFiles, "Только один файл");
        AssertEqual(1, full.Set.FilesAdded, "Добавлен один файл");

        await Task.Delay(20);
        Write(file, "v2-longer");
        SetMtime(file, DateTime.UtcNow.AddMinutes(2));
        var inc = await Engine.RunAsync(job);
        AssertEqual(1, inc.Set.FilesModified, "Одиночный файл изменён");
        AssertEqual(1, inc.Set.TotalFiles, "По-прежнему один файл");

        var target = td.P("restore");
        await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target });
        AssertEqual("v2-longer", Read(Restored(td, target, dir, "document.txt")), "Содержимое одиночного файла");
        AssertTrue(!Exists(Restored(td, target, dir, "neighbor.txt")), "Соседний файл не входит в копию");
    }

    private static async Task TestRestoreOriginalLocations()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "old-a");
        Write(Path.Combine(src, "c.txt"), "old-c");
        var job = NewJob(td, "Восстановление на место", BackupType.Full, src);
        var full = await Engine.RunAsync(job);

        Write(Path.Combine(src, "a.txt"), "new-a");
        File.Delete(PathUtil.Ext(Path.Combine(src, "c.txt")));
        Write(Path.Combine(src, "untouched.txt"), "after-backup");

        var result = await new RestoreEngine().RestoreAsync(job, full.Set.Id, new RestoreOptions { Mode = RestoreMode.OriginalLocations });
        AssertEqual(2, result.FilesRestored, "Восстановлено два файла");
        AssertEqual("old-a", Read(Path.Combine(src, "a.txt")), "a.txt перезаписан старой версией");
        AssertEqual("old-c", Read(Path.Combine(src, "c.txt")), "c.txt восстановлен");
        AssertEqual("after-backup", Read(Path.Combine(src, "untouched.txt")), "Файлы, созданные после копии, не удаляются");
    }

    private static async Task TestCorruptPayload()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "f.txt"), "important-data");
        var job = NewJob(td, "Повреждение", BackupType.Full, src);
        var full = await Engine.RunAsync(job);
        var root = JobStorage.GetRoot(job);
        var payload = JobStorage.GetPayloadFile(JobStorage.GetSetDir(root, full.Set.Id), job.Sources[0].Id, "f.txt");
        AssertTrue(Exists(payload), "payload должен существовать");
        var bytes = File.ReadAllBytes(PathUtil.Ext(payload));
        bytes[0] ^= 0xFF;
        File.WriteAllBytes(PathUtil.Ext(payload), bytes);

        var target = td.P("restore");
        var dst = Restored(td, target, src, "f.txt");
        Write(dst, "OLD-TARGET");
        var ex = await AssertThrowsAsync<BackupException>(
            () => new RestoreEngine().RestoreAsync(job, full.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target }),
            "Повреждённый payload");
        AssertTrue(ex.Message.Contains("контрольная сумма", StringComparison.OrdinalIgnoreCase), "Сообщение должно упоминать контрольную сумму: " + ex.Message);
        AssertEqual("OLD-TARGET", Read(dst), "Целевой файл не должен быть перезаписан повреждёнными данными");
        var tempFiles = Directory.Exists(PathUtil.Ext(Path.GetDirectoryName(dst)!))
            ? Directory.GetFiles(PathUtil.Ext(Path.GetDirectoryName(dst)!), "*.shadowbackup-restore-*.tmp")
            : Array.Empty<string>();
        AssertEqual(0, tempFiles.Length, "Временные файлы восстановления должны быть удалены");
    }

    private static async Task TestBrokenChainFallback()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");
        var job = NewJob(td, "Сломанная цепочка", BackupType.Incremental, src);
        var full = await Engine.RunAsync(job);
        await Task.Delay(20);
        Write(Path.Combine(src, "a.txt"), "a2");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(1));
        var inc = await Engine.RunAsync(job);

        var root = JobStorage.GetRoot(job);
        var fullManifest = PathUtil.Ext(JobStorage.GetManifestPath(root, full.Set.Id));
        File.Delete(fullManifest);

        await Task.Delay(20);
        Write(Path.Combine(src, "b.txt"), "b");
        var fallback = await Engine.RunAsync(job);
        AssertEqual(BackupType.Full, fallback.Set.Type, "При повреждённой базе создаётся полный набор");
        AssertEqual<string?>(null, fallback.Set.BaseSetId, "У аварийного полного нет базы");
        AssertEqual(2, fallback.Set.TotalFiles, "В аварийном полном оба файла");

        var restoreOld = await AssertThrowsAsync<BackupException>(
            () => new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = td.P("restore-old") }),
            "Восстановление повреждённой цепочки");
        AssertTrue(restoreOld.Message.Contains("Цепочка", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о цепочке: " + restoreOld.Message);

        var target = td.P("restore-new");
        await new RestoreEngine().RestoreAsync(job, fallback.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target });
        AssertEqual("a2", Read(Restored(td, target, src, "a.txt")), "Новый полный содержит актуальные данные");
        AssertEqual("b", Read(Restored(td, target, src, "b.txt")), "Новый полный содержит b.txt");
    }

    private static BackupSetInfo Set(string id, BackupType type, DateTime created, string? baseId, long stored = 1000) => new()
    {
        Id = id, Type = type, CreatedUtc = created, CompletedUtc = created.AddMinutes(1), BaseSetId = baseId, StoredBytes = stored, TotalFiles = 1
    };

    private static Task TestRetentionPlanner()
    {
        var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var sets = new List<BackupSetInfo>
        {
            Set("f1", BackupType.Full, now.AddDays(-50), null),
            Set("i1", BackupType.Incremental, now.AddDays(-40), "f1"),
            Set("f2", BackupType.Full, now.AddDays(-20), null),
            Set("d1", BackupType.Differential, now.AddDays(-10), "f2"),
            Set("i2", BackupType.Incremental, now.AddDays(-5), "d1"),
            Set("f3", BackupType.Full, now.AddDays(-1), null)
        };

        // Возраст 15 дней + всегда 1 полный: f2 удерживается как база d1/i2.
        var plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByAge = true, KeepDays = 15, AlwaysKeepFull = true, KeepFullCount = 1 }, now);
        AssertTrue(plan.KeepIds.OrderBy(x => x).SequenceEqual(new[] { "d1", "f2", "f3", "i2" }), "Возраст+полный: keep=" + string.Join(",", plan.KeepIds));
        AssertTrue(plan.DeleteIds.OrderBy(x => x).SequenceEqual(new[] { "f1", "i1" }), "Возраст+полный: delete=" + string.Join(",", plan.DeleteIds));

        // Всегда 2 полных: f2 и f3 сохраняются принудительно, даже если f2 старше срока.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByAge = true, KeepDays = 15, AlwaysKeepFull = true, KeepFullCount = 2 }, now);
        AssertTrue(plan.KeepIds.OrderBy(x => x).SequenceEqual(new[] { "d1", "f2", "f3", "i2" }), "Два полных: keep=" + string.Join(",", plan.KeepIds));
        AssertTrue(plan.DeleteIds.OrderBy(x => x).SequenceEqual(new[] { "f1", "i1" }), "Два полных: delete=" + string.Join(",", plan.DeleteIds));

        // Принудительное сохранение двух полных, даже если они старше срока и не нужны цепочкам.
        var longAgo = new List<BackupSetInfo>
        {
            Set("fa", BackupType.Full, now.AddDays(-100), null),
            Set("fb", BackupType.Full, now.AddDays(-90), null),
            Set("fc", BackupType.Full, now.AddDays(-80), null),
            Set("ib", BackupType.Incremental, now.AddDays(-1), "fb")
        };
        var forced = RetentionPlanner.Plan(longAgo, new RetentionPolicy { LimitByAge = true, KeepDays = 15, AlwaysKeepFull = true, KeepFullCount = 2 }, now);
        AssertTrue(forced.KeepIds.OrderBy(x => x).SequenceEqual(new[] { "fb", "fc", "ib" }), "Принудительно 2 полных: keep=" + string.Join(",", forced.KeepIds));
        AssertTrue(forced.DeleteIds.SequenceEqual(new[] { "fa" }), "Принудительно 2 полных: delete=" + string.Join(",", forced.DeleteIds));

        // Только количество: последние 2 версии (i2,f3), плюс предки i2 (d1,f2), плюс последний полный f3.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByCount = true, KeepLastCount = 2, AlwaysKeepFull = true, KeepFullCount = 1 }, now);
        AssertTrue(plan.KeepIds.OrderBy(x => x).SequenceEqual(new[] { "d1", "f2", "f3", "i2" }), "Количество 2: keep=" + string.Join(",", plan.KeepIds));
        AssertTrue(plan.DeleteIds.OrderBy(x => x).SequenceEqual(new[] { "f1", "i1" }), "Количество 2: delete=" + string.Join(",", plan.DeleteIds));

        // Только количество 1, без обязательных полных: остаётся f3, всё остальное удаляется.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByCount = true, KeepLastCount = 1, AlwaysKeepFull = false }, now);
        AssertTrue(plan.KeepIds.SequenceEqual(new[] { "f3" }), "Количество 1: keep=" + string.Join(",", plan.KeepIds));

        // Возраст 45 дней, без количества и полных: i1 (40 дней) остаётся, f1 (50) удаляется, но f1 — база i1, поэтому остаётся.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByAge = true, KeepDays = 45, AlwaysKeepFull = false }, now);
        AssertTrue(plan.KeepIds.OrderBy(x => x).SequenceEqual(new[] { "d1", "f1", "f2", "f3", "i1", "i2" }), "Возраст 45: keep=" + string.Join(",", plan.KeepIds));
        AssertTrue(plan.DeleteIds.Count == 0, "Возраст 45: ничего не удаляется");

        // Строгий возраст 3 дня без обязательных полных: f3 (1 день) остаётся, f2 удаляется, d1/i2 старше 3 дней — тоже.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByAge = true, KeepDays = 3, AlwaysKeepFull = false }, now);
        AssertTrue(plan.KeepIds.SequenceEqual(new[] { "f3" }), "Возраст 3: keep=" + string.Join(",", plan.KeepIds));

        // Пустой каталог.
        plan = RetentionPlanner.Plan(Array.Empty<BackupSetInfo>(), new RetentionPolicy(), now);
        AssertEqual(0, plan.KeepIds.Count + plan.DeleteIds.Count, "Пустой план");

        // Ни одно правило не включено — ничего не удаляется.
        plan = RetentionPlanner.Plan(sets, new RetentionPolicy { LimitByAge = false, LimitByCount = false, AlwaysKeepFull = false }, now);
        AssertEqual(6, plan.KeepIds.Count, "Без правил всё сохраняется");
        return Task.CompletedTask;
    }

    private static async Task TestCleanupActual()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");
        var job = NewJob(td, "Очистка", BackupType.Full, src);
        job.Retention = new RetentionPolicy { LimitByAge = true, KeepDays = 30, LimitByCount = false, AlwaysKeepFull = true, KeepFullCount = 1 };

        var r1 = await Engine.RunAsync(job);
        await Task.Delay(20);
        Write(Path.Combine(src, "a.txt"), "a2");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(1));
        var r2 = await Engine.RunAsync(job);
        await Task.Delay(20);
        var r3 = await Engine.RunAsync(job);

        var root = JobStorage.GetRoot(job);
        var store = new CatalogStore();
        var catalog = store.Load(root);
        catalog.Sets.Single(s => s.Id == r1.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-45);
        catalog.Sets.Single(s => s.Id == r2.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-40);
        store.Save(root, catalog);

        var result = new CleanupService().Run(job);
        AssertEqual(3, result.TotalBefore, "Всего до очистки");
        AssertEqual(2, result.DeletedCount, "Удалено наборов");
        AssertEqual(1, result.KeptCount, "Сохранено наборов");
        AssertEqual(1, result.RemainingCount, "Осталось в каталоге");
        AssertEqual(0, result.FailedCount, "Ошибок нет");
        AssertTrue(result.FreedBytes > 0, "Освобождено байт");
        AssertTrue(!DirExists(JobStorage.GetSetDir(root, r1.Set.Id)), "Каталог r1 удалён");
        AssertTrue(!DirExists(JobStorage.GetSetDir(root, r2.Set.Id)), "Каталог r2 удалён");
        AssertTrue(DirExists(JobStorage.GetSetDir(root, r3.Set.Id)), "Каталог r3 сохранён");
        catalog = store.Load(root);
        AssertEqual(r3.Set.Id, catalog.Sets.Single().Id, "В каталоге остался r3");

        // Повторная очистка идемпотентна.
        var again = new CleanupService().Run(job);
        AssertEqual(0, again.DeletedCount, "Повторная очистка ничего не удаляет");
        AssertEqual(1, again.RemainingCount, "После повторной очистки остаётся один набор");

        // Реальная цепочка: старый полный+инкрементальный удаляются, полный-база нового диффа остаётся.
        using var td2 = new TestDir();
        var src2 = td2.P("src");
        Write(Path.Combine(src2, "f.txt"), "v0");
        var job2 = NewJob(td2, "Очистка цепочки", BackupType.Differential, src2);
        job2.Retention = new RetentionPolicy { LimitByAge = true, KeepDays = 15, LimitByCount = false, AlwaysKeepFull = true, KeepFullCount = 1 };
        var f1 = await Engine.RunAsync(job2);                // полный f1
        await Task.Delay(20);
        Write(Path.Combine(src2, "f.txt"), "v1"); SetMtime(Path.Combine(src2, "f.txt"), DateTime.UtcNow.AddMinutes(1));
        var d1 = await Engine.RunAsync(job2);                // дифф d1 от f1
        // Меняем тип на полный, чтобы получить свежий f2, затем снова дифф.
        job2.Type = BackupType.Full;
        await Task.Delay(20);
        Write(Path.Combine(src2, "g.txt"), "g"); SetMtime(Path.Combine(src2, "f.txt"), DateTime.UtcNow.AddMinutes(2));
        var f2 = await Engine.RunAsync(job2);                // полный f2
        job2.Type = BackupType.Differential;
        await Task.Delay(20);
        Write(Path.Combine(src2, "f.txt"), "v2"); SetMtime(Path.Combine(src2, "f.txt"), DateTime.UtcNow.AddMinutes(3));
        var d2 = await Engine.RunAsync(job2);                // дифф d2 от f2
        var root2 = JobStorage.GetRoot(job2);
        var catalog2 = new CatalogStore().Load(root2);
        catalog2.Sets.Single(s => s.Id == f1.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-50);
        catalog2.Sets.Single(s => s.Id == d1.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-40);
        catalog2.Sets.Single(s => s.Id == f2.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-20);
        catalog2.Sets.Single(s => s.Id == d2.Set.Id).CreatedUtc = DateTime.UtcNow.AddDays(-2);
        new CatalogStore().Save(root2, catalog2);

        var clean2 = new CleanupService().Run(job2);
        AssertEqual(2, clean2.DeletedCount, "Удалены f1 и d1");
        AssertEqual(2, clean2.RemainingCount, "Остались f2 и d2");
        AssertTrue(!DirExists(JobStorage.GetSetDir(root2, f1.Set.Id)), "f1 удалён");
        AssertTrue(!DirExists(JobStorage.GetSetDir(root2, d1.Set.Id)), "d1 удалён");
        AssertTrue(DirExists(JobStorage.GetSetDir(root2, f2.Set.Id)), "f2 сохранён как база d2");
        AssertTrue(DirExists(JobStorage.GetSetDir(root2, d2.Set.Id)), "d2 сохранён");
        var target2 = td2.P("restore-after-cleanup");
        await new RestoreEngine().RestoreAsync(job2, d2.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target2 });
        AssertEqual("v2", Read(Restored(td2, target2, src2, "f.txt")), "После очистки дифф восстанавливается");
        AssertEqual("g", Read(Restored(td2, target2, src2, "g.txt")), "g.txt из f2");
    }

    private static Task TestCatalogRecovery()
    {
        using var td = new TestDir();
        var logDir = td.P("logs");
        var logger = new FileLogger(Path.Combine(logDir, "test.log"));
        var store = new CatalogStore(logger);
        var root = td.P("root");
        var now = DateTime.UtcNow;
        var c1 = new BackupCatalog { JobId = Guid.NewGuid(), Sets = { Set("f1", BackupType.Full, now.AddDays(-2), null) } };
        store.Save(root, c1);
        var c2 = new BackupCatalog { JobId = c1.JobId, Sets = { c1.Sets[0], Set("f2", BackupType.Full, now.AddDays(-1), null) } };
        store.Save(root, c2);

        var catalogPath = JobStorage.GetCatalogPath(root);
        File.WriteAllText(PathUtil.Ext(catalogPath), "{ это не json");
        var recovered = store.Load(root);
        AssertEqual(1, recovered.Sets.Count, "Восстановлен предыдущий каталог из .bak");
        AssertEqual("f1", recovered.Sets[0].Id, "Идентификатор из .bak");
        AssertTrue(logger.ReadTail(50).Contains("повреждён", StringComparison.OrdinalIgnoreCase), "В журнале должно быть предупреждение о повреждении");

        // Повреждены и основной, и .bak — понятная ошибка.
        File.WriteAllText(PathUtil.Ext(catalogPath + ".bak"), "тоже мусор");
        try
        {
            store.Load(root);
            throw new Exception("Ожидалось BackupDataException");
        }
        catch (BackupDataException) { }
        return Task.CompletedTask;
    }

    private static async Task TestJobLock()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");
        var job = NewJob(td, "Блокировка", BackupType.Full, src);
        var root = JobStorage.GetRoot(job);
        using (var jobLock = JobLock.Acquire(root))
        {
            await AssertThrowsAsync<JobBusyException>(() => Engine.RunAsync(job), "Параллельный запуск");
            await AssertThrowsAsync<JobBusyException>(
                () => new RestoreEngine().RestoreAsync(job, "x", new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = td.P("r") }),
                "Восстановление во время блокировки");
            await AssertThrowsAsync<JobBusyException>(() => Task.Run(() => new CleanupService().Run(job)), "Очистка во время блокировки");
        }
        var result = await Engine.RunAsync(job);
        AssertEqual(1, result.Set.TotalFiles, "После снятия блокировки запуск успешен");
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public SyncProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    private static async Task TestSettingsAndRunStatus()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");

        // Настройки программы сохраняются и читаются вместе с конфигурацией.
        var store = new ConfigStore(td.P("data", "config.json"));
        var config = store.Load();
        AssertTrue(config.Settings != null, "Настройки по умолчанию должны быть созданы");
        AssertTrue(config.Settings!.NotifyOnCompletion && config.Settings.MinimizeHint, "Уведомления и подсказка включены по умолчанию");
        AssertTrue(!config.Settings.StartMinimized, "Запуск в трее по умолчанию выключен");
        var job = NewJob(td, "Статус", BackupType.Full, src);
        job.StorageFolder = "status-test-" + job.Id.ToString("N")[..8];
        config.Jobs.Add(job);
        config.Settings.NotifyOnCompletion = false;
        config.Settings.MinimizeHint = false;
        config.Settings.StartMinimized = true;
        store.Save(config);
        var loaded = store.Load();
        AssertTrue(!loaded.Settings.NotifyOnCompletion && !loaded.Settings.MinimizeHint && loaded.Settings.StartMinimized, "Изменённые настройки должны сохраняться");
        AssertEqual(1, loaded.Jobs.Count, "Задание сохраняется вместе с настройками");

        // Файл статуса: запись, чтение, актуальность, удаление.
        var root = JobStorage.GetRoot(job);
        Directory.CreateDirectory(PathUtil.Ext(root));
        var reported = new List<BackupProgress>();
        var writer = new RunStatusWriter(root, job, "backup", new SyncProgress<BackupProgress>(reported.Add), minIntervalMs: 50);
        try
        {
            await Task.Delay(70); // троттлинг записи статуса: первая запись после создания — через minIntervalMs
            writer.Report(new BackupProgress { Phase = "Копирование файлов", Percent = 0.42, ProcessedItems = 2, TotalItems = 5, CurrentItem = "file.bin", ProcessedBytes = 42, TotalBytes = 100 });
            AssertEqual(1, reported.Count, "Прогресс должен передаваться получателю");
            var snapshot = RunStatusFile.Read(root);
            AssertTrue(snapshot != null, "Файл статуса должен читаться во время выполнения");
            AssertEqual("backup", snapshot!.Operation, "Операция в статусе");
            AssertEqual(job.Id, snapshot.JobId, "Идентификатор задания в статусе");
            AssertEqual("Копирование файлов", snapshot.Phase, "Фаза в статусе");
            AssertEqual(0.42, snapshot.Percent ?? -1, "Процент в статусе");
            AssertEqual(2, snapshot.ProcessedItems, "Обработано элементов");
            AssertTrue(RunStatusFile.IsFresh(snapshot), "Свежий статус должен считаться актуальным");
            AssertTrue(!RunStatusFile.IsFresh(new RunStatusSnapshot { UpdatedUtc = DateTime.UtcNow.AddSeconds(-30) }), "Устаревший статус не должен считаться актуальным");

            await Task.Delay(90);
            writer.Report(new BackupProgress { Phase = "Копирование файлов", Percent = 0.8, ProcessedItems = 4, TotalItems = 5, CurrentItem = "file.bin" });
            AssertEqual(0.8, RunStatusFile.Read(root)?.Percent ?? -1, "Статус обновляется при поступлении прогресса");
        }
        finally
        {
            writer.Complete();
        }
        AssertTrue(RunStatusFile.Read(root) == null, "После завершения операции файл статуса должен удаляться");

        // Полный прогон движка не оставляет файл статуса.
        var result = await Engine.RunAsync(job);
        AssertEqual(1, result.Set.TotalFiles, "Бэкап выполнен");
        AssertTrue(!File.Exists(PathUtil.Ext(RunStatusFile.GetPath(root))), "После бэкапа файл run-status.json должен отсутствовать");
    }

    private static async Task TestParallelCopyAndRestore()
    {
        // Выбор числа потоков.
        AssertEqual(1, ParallelFileWork.ResolveWorkerCount(8, 1), "Один файл — один поток");
        AssertEqual(4, ParallelFileWork.ResolveWorkerCount(4, 100), "Явно заданное число потоков");
        AssertEqual(ParallelFileWork.AutoWorkerCount, ParallelFileWork.ResolveWorkerCount(0, 100), "Автоматическое число потоков");
        AssertEqual(ParallelFileWork.MaxWorkers, ParallelFileWork.ResolveWorkerCount(100, 1000), "Ограничение максимального числа потоков");
        AssertEqual(3, ParallelFileWork.ResolveWorkerCount(8, 3), "Потоков не больше, чем файлов");

        // Сам планировщик действительно выполняет работу параллельно и корректно обрабатывает ошибки/отмену.
        var items = Enumerable.Range(0, 64).ToList();
        var active = 0;
        var maxActive = 0;
        var processed = new ConcurrentBag<int>();
        var usedWorkers = ParallelFileWork.Run(items, 4, CancellationToken.None, (x, ct) =>
        {
            var nowActive = Interlocked.Increment(ref active);
            while (true)
            {
                var snapshot = Volatile.Read(ref maxActive);
                if (snapshot >= nowActive) break;
                if (Interlocked.CompareExchange(ref maxActive, nowActive, snapshot) == snapshot) break;
            }
            Thread.Sleep(8);
            processed.Add(x);
            Interlocked.Decrement(ref active);
        });
        AssertEqual(4, usedWorkers, "Запрошено 4 потока");
        AssertEqual(64, processed.Count, "Все элементы обработаны");
        AssertTrue(maxActive >= 2, $"Должно выполняться параллельно, максимум одновременно: {maxActive}");

        var errorPropagated = false;
        try
        {
            ParallelFileWork.Run(items, 4, CancellationToken.None, (x, ct) =>
            {
                if (x == 7) throw new InvalidOperationException("parallel-boom");
                Thread.Sleep(2);
            });
        }
        catch (InvalidOperationException ex) when (ex.Message == "parallel-boom")
        {
            errorPropagated = true;
        }
        AssertTrue(errorPropagated, "Ошибка рабочего потока должна пробрасываться");

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var wasCanceled = false;
            try
            {
                ParallelFileWork.Run(items, 4, cts.Token, (x, ct) => { });
            }
            catch (OperationCanceledException)
            {
                wasCanceled = true;
            }
            AssertTrue(wasCanceled, "Отмена должна останавливать параллельную работу");
        }

        // Реальные многопоточные бэкап и восстановление множества мелких файлов.
        using var td = new TestDir();
        var src = td.P("src");
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var d = 0; d < 10; d++)
        {
            for (var f = 0; f < 30; f++)
            {
                var rel = $@"dir{d:00}\file{f:00}.txt";
                var content = $"data-{d}-{f}-{new string((char)('a' + d), 80)}";
                Write(Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar)), content);
                expected[rel] = content;
            }
        }

        var job = NewJob(td, "Параллельное копирование", BackupType.Full, src);
        job.CopyThreads = 8;
        var full = await Engine.RunAsync(job);
        AssertEqual(300, full.Set.TotalFiles, "Все мелкие файлы скопированы");
        AssertEqual(300, full.Set.FilesAdded, "Добавлено 300 файлов");
        AssertEqual(expected.Values.Sum(v => (long)Encoding.UTF8.GetByteCount(v)), full.Set.StoredBytes, "Объём скопированных данных");

        var target1 = td.P("restore1");
        var restore1 = await new RestoreEngine().RestoreAsync(job, full.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target1 });
        AssertEqual(300, restore1.FilesRestored, "Восстановлено 300 файлов");
        foreach (var pair in expected)
            AssertEqual(pair.Value, Read(Restored(td, target1, src, pair.Key)), "Содержимое " + pair.Key);

        // Инкрементальный набор с изменениями, удалениями и добавлениями при многопоточном копировании.
        job.Type = BackupType.Incremental;
        await Task.Delay(30);
        var paths = expected.Keys.ToList();
        for (var i = 0; i < 30; i++)
        {
            var rel = paths[i];
            var content = $"changed-{i}-{new string('Z', 120)}";
            Write(Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar)), content);
            SetMtime(Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar)), DateTime.UtcNow.AddMinutes(2));
            expected[rel] = content;
        }
        for (var i = 30; i < 40; i++)
        {
            var rel = paths[i];
            File.Delete(PathUtil.Ext(Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar))));
            expected.Remove(rel);
        }
        for (var i = 0; i < 20; i++)
        {
            var rel = $@"newdir\added{i:00}.txt";
            var content = $"added-{i}";
            Write(Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar)), content);
            expected[rel] = content;
        }

        var inc = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, inc.Set.Type, "Инкрементальный набор");
        AssertEqual(full.Set.Id, inc.Set.BaseSetId, "База — полный набор");
        AssertEqual(30, inc.Set.FilesModified, "Изменено 30 файлов");
        AssertEqual(20, inc.Set.FilesAdded, "Добавлено 20 файлов");
        AssertEqual(10, inc.Set.FilesDeleted, "Удалено 10 файлов");
        AssertEqual(310, inc.Set.TotalFiles, "Итоговое число файлов в снимке");

        var target2 = td.P("restore2");
        var restore2 = await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target2 });
        AssertEqual(310, restore2.FilesRestored, "Восстановлено 310 файлов из инкрементальной цепочки");
        foreach (var pair in expected)
            AssertEqual(pair.Value, Read(Restored(td, target2, src, pair.Key)), "Содержимое после инкремента: " + pair.Key);
        foreach (var deleted in paths.Skip(30).Take(10))
            AssertTrue(!Exists(Restored(td, target2, src, deleted)), "Удалённый файл не должен восстанавливаться: " + deleted);

        // Последовательный режим (1 поток) также должен работать.
        job.CopyThreads = 1;
        var target3 = td.P("restore3");
        var restore3 = await new RestoreEngine().RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target3 });
        AssertEqual(310, restore3.FilesRestored, "Последовательное восстановление");
        foreach (var pair in expected.Take(25))
            AssertEqual(pair.Value, Read(Restored(td, target3, src, pair.Key)), "Содержимое при 1 потоке: " + pair.Key);
    }

    private static async Task TestBrowseAndSelectiveRestore()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a0");
        Write(Path.Combine(src, "sub", "b.txt"), "b0");
        Write(Path.Combine(src, "sub", "c.txt"), "c0");
        Write(Path.Combine(src, "other", "d.txt"), "d0");
        Write(Path.Combine(src, "skip.tmp"), "temp");
        Directory.CreateDirectory(PathUtil.Ext(Path.Combine(src, "empty")));

        var job = NewJob(td, "Просмотр и выбор", BackupType.Incremental, src);
        job.CopyThreads = 4;
        job.ExcludePatterns.Add("*.tmp");
        var full = await Engine.RunAsync(job);

        await Task.Delay(30);
        Write(Path.Combine(src, "a.txt"), "a1");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(2));
        File.Delete(PathUtil.Ext(Path.Combine(src, "sub", "c.txt")));
        Write(Path.Combine(src, "sub", "e.txt"), "e0");
        var inc = await Engine.RunAsync(job);
        AssertEqual(BackupType.Incremental, inc.Set.Type, "Второй набор — инкрементальный");

        var restoreEngine = new RestoreEngine();
        var listing = restoreEngine.GetContents(job, inc.Set.Id);
        AssertEqual(inc.Set.Id, listing.SetId, "Идентификатор набора в описании содержимого");
        AssertEqual(BackupType.Incremental, listing.Type, "Тип набора");
        AssertEqual(2, listing.ChainLength, "Длина цепочки");
        AssertEqual(1, listing.Sources.Count, "Один источник");
        AssertEqual(4, listing.TotalFiles, "Файлов в итоговом снимке (a, b, e, d)");
        AssertEqual(3, listing.TotalDirectories, "Папок в итоговом снимке (sub, other, empty)");
        AssertEqual((long)("a1".Length + "b0".Length + "e0".Length + "d0".Length), listing.TotalBytes, "Объём файлов в снимке");

        var sourceId = job.Sources[0].Id;
        string Key(string rel) => ChainHelper.MakeKey(sourceId, rel);
        AssertTrue(listing.Items.Any(i => i.RelativePath == "a.txt" && !i.IsDirectory && i.Length == "a1".Length), "В содержимом есть актуальный a.txt");
        AssertTrue(listing.Items.Any(i => i.RelativePath == @"sub\e.txt" && !i.IsDirectory), "В содержимом есть добавленный sub\\e.txt");
        AssertTrue(listing.Items.Any(i => i.RelativePath == "empty" && i.IsDirectory), "В содержимом есть пустая папка empty");
        AssertTrue(!listing.Items.Any(i => i.RelativePath == @"sub\c.txt"), "Удалённый sub\\c.txt не должен отображаться");
        AssertTrue(!listing.Items.Any(i => i.RelativePath == "skip.tmp"), "Исключённый файл не должен отображаться");
        AssertTrue(listing.Items.All(i => !string.IsNullOrEmpty(i.Key) && i.SourceRoot == src), "У элементов заполнены ключ и корень источника");

        // 1. Выбор папки sub и отдельного файла other\d.txt.
        var target1 = td.P("restore-selected");
        var res1 = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.AlternateFolder,
            TargetFolder = target1,
            SelectedKeys = new[] { Key("sub"), Key(@"other\d.txt") }
        });
        AssertEqual(4, res1.SelectedItems, "Выбор охватил 4 элемента снимка (папка sub, файлы sub\\b, sub\\e и other\\d)");
        AssertEqual(3, res1.FilesRestored, "Восстановлено 3 файла (sub\\b, sub\\e, other\\d)");
        AssertEqual(1, res1.DirectoriesRestored, "Явно восстановлена папка sub");
        AssertEqual("b0", Read(Restored(td, target1, src, @"sub\b.txt")), "sub\\b.txt из полного набора");
        AssertEqual("e0", Read(Restored(td, target1, src, @"sub\e.txt")), "sub\\e.txt из инкрементального набора");
        AssertEqual("d0", Read(Restored(td, target1, src, @"other\d.txt")), "other\\d.txt выбран отдельно");
        AssertTrue(!Exists(Restored(td, target1, src, "a.txt")), "Невыбранный a.txt не восстанавливается");
        AssertTrue(!Exists(Restored(td, target1, src, @"sub\c.txt")), "Удалённый файл не восстанавливается");
        AssertTrue(!DirExists(Restored(td, target1, src, "empty")), "Невыбранная пустая папка не создаётся");

        // 2. Выбор только файла a.txt.
        var target2 = td.P("restore-one-file");
        var res2 = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.AlternateFolder,
            TargetFolder = target2,
            SelectedKeys = new[] { Key("a.txt") }
        });
        AssertEqual(1, res2.FilesRestored, "Восстановлен один файл");
        AssertEqual(0, res2.DirectoriesRestored, "Явных папок не выбрано");
        AssertEqual("a1", Read(Restored(td, target2, src, "a.txt")), "a.txt актуальной версии");
        AssertTrue(!Exists(Restored(td, target2, src, @"sub\b.txt")), "Остальные файлы не восстановлены");

        // 3. Выбор только пустой папки.
        var target3 = td.P("restore-empty-dir");
        var res3 = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.AlternateFolder,
            TargetFolder = target3,
            SelectedKeys = new[] { Key("empty") }
        });
        AssertEqual(0, res3.FilesRestored, "Файлов в пустой папке нет");
        AssertEqual(1, res3.DirectoriesRestored, "Пустая папка восстановлена");
        AssertTrue(DirExists(Restored(td, target3, src, "empty")), "Пустая папка существует на диске");

        // 4. Выбор источника целиком (ключ с пустым относительным путём).
        var target4 = td.P("restore-source-root");
        var res4 = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.AlternateFolder,
            TargetFolder = target4,
            SelectedKeys = new[] { ChainHelper.MakeKey(sourceId, string.Empty) }
        });
        AssertEqual(4, res4.FilesRestored, "Выбор источника целиком восстанавливает все 4 файла");
        AssertEqual(3, res4.DirectoriesRestored, "И все 3 папки");
        AssertEqual("a1", Read(Restored(td, target4, src, "a.txt")), "a.txt");
        AssertEqual("e0", Read(Restored(td, target4, src, @"sub\e.txt")), "sub\\e.txt");
        AssertTrue(DirExists(Restored(td, target4, src, "empty")), "empty");

        // 5. Некорректные ключи и пустой выбор.
        var badKey = await AssertThrowsAsync<BackupException>(
            () => restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = td.P("restore-bad"), SelectedKeys = new[] { Key("no-such-file.txt") } }),
            "Несуществующий выбранный элемент");
        AssertTrue(badKey.Message.Contains("отсутствует", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о несуществующем элементе: " + badKey.Message);

        var emptySelection = await AssertThrowsAsync<BackupException>(
            () => restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = td.P("restore-empty-sel"), SelectedKeys = Array.Empty<string>() }),
            "Пустой выбор");
        AssertTrue(emptySelection.Message.Contains("Не выбрано", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о пустом выборе");

        // 6. Выборочное восстановление в исходные папки: затрагиваются только выбранные элементы.
        Write(Path.Combine(src, "a.txt"), "changed-after");
        SetMtime(Path.Combine(src, "a.txt"), DateTime.UtcNow.AddMinutes(5));
        Write(Path.Combine(src, "sub", "b.txt"), "changed-after");
        SetMtime(Path.Combine(src, "sub", "b.txt"), DateTime.UtcNow.AddMinutes(5));
        Write(Path.Combine(src, "other", "d.txt"), "changed-after");
        SetMtime(Path.Combine(src, "other", "d.txt"), DateTime.UtcNow.AddMinutes(5));

        var resOriginalFile = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.OriginalLocations,
            SelectedKeys = new[] { Key("a.txt") }
        });
        AssertEqual(1, resOriginalFile.FilesRestored, "В исходные папки восстановлен только выбранный файл");
        AssertEqual("a1", Read(Path.Combine(src, "a.txt")), "a.txt восстановлен в исходную папку");
        AssertEqual("changed-after", Read(Path.Combine(src, "sub", "b.txt")), "Невыбранный b.txt не изменён");
        AssertEqual("changed-after", Read(Path.Combine(src, "other", "d.txt")), "Невыбранный d.txt не изменён");

        var resOriginalDir = await restoreEngine.RestoreAsync(job, inc.Set.Id, new RestoreOptions
        {
            Mode = RestoreMode.OriginalLocations,
            SelectedKeys = new[] { Key("sub") }
        });
        AssertEqual(2, resOriginalDir.FilesRestored, "Из папки sub восстановлены b.txt и e.txt");
        AssertEqual("b0", Read(Path.Combine(src, "sub", "b.txt")), "sub\\b.txt восстановлен");
        AssertEqual("e0", Read(Path.Combine(src, "sub", "e.txt")), "sub\\e.txt восстановлен");
        AssertEqual("changed-after", Read(Path.Combine(src, "other", "d.txt")), "d.txt всё ещё не тронут");

        // 7. Просмотр во время выполнения задания запрещён (защита от чтения удаляемых наборов).
        var root = JobStorage.GetRoot(job);
        using (var jobLock = JobLock.Acquire(root))
        {
            await AssertThrowsAsync<JobBusyException>(() => Task.Run(() => restoreEngine.GetContents(job, inc.Set.Id)), "Просмотр содержимого во время блокировки");
        }
        var missingSet = await AssertThrowsAsync<BackupException>(
            () => Task.Run(() => restoreEngine.GetContents(job, "no-such-set")),
            "Несуществующий набор");
        AssertTrue(missingSet.Message.Contains("не найдена", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о ненайденном наборе");
    }

    private static async Task TestServiceScheduler()
    {
        // Предыдущие запуски для планировщика службы.
        var daily = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "03:00" };
        AssertEqual(new DateTime(2026, 1, 9, 3, 0, 0), ScheduleCalculator.GetPreviousOccurrence(daily, new DateTime(2026, 1, 10, 2, 59, 0)), "Ежедневно: вчерашний запуск до наступления времени");
        AssertEqual(new DateTime(2026, 1, 10, 3, 0, 0), ScheduleCalculator.GetPreviousOccurrence(daily, new DateTime(2026, 1, 10, 3, 0, 0)), "Ежедневно: запуск ровно в момент расписания");
        var weekly = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Weekly, Time = "03:00", DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Wednesday } };
        AssertEqual(new DateTime(2026, 1, 7, 3, 0, 0), ScheduleCalculator.GetPreviousOccurrence(weekly, new DateTime(2026, 1, 10, 12, 0, 0)), "Еженедельно: последняя среда");
        var monthly = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "04:15", DayOfMonth = 5 };
        AssertEqual(new DateTime(2026, 1, 5, 4, 15, 0), ScheduleCalculator.GetPreviousOccurrence(monthly, new DateTime(2026, 1, 10, 12, 0, 0)), "Ежемесячно: 5 число");
        AssertEqual(new DateTime(2025, 12, 5, 4, 15, 0), ScheduleCalculator.GetPreviousOccurrence(monthly, new DateTime(2026, 1, 3, 12, 0, 0)), "Ежемесячно: прошлый месяц");
        AssertEqual<DateTime?>(null, ScheduleCalculator.GetPreviousOccurrence(new ScheduleConfig { Enabled = false, Frequency = ScheduleFrequency.Daily, Time = "03:00" }, new DateTime(2026, 1, 10, 12, 0, 0)), "Выключенное расписание");

        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "service-backup");
        var job = NewJob(td, "Служба-тест", BackupType.Full, src);
        job.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "03:00" };
        job.CleanupSchedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "04:00" };
        job.Retention = new RetentionPolicy { LimitByAge = true, KeepDays = 30, LimitByCount = false, AlwaysKeepFull = true, KeepFullCount = 2 };
        job.Enabled = true;
        job.UseVss = false;

        var store = new ConfigStore(td.P("data", "config.json"));
        store.Save(new BackupConfig { Settings = new AppSettings(), Jobs = new() { job } });
        var statePath = td.P("data", ServiceScheduler.StateFileName);
        var scheduler = new ServiceScheduler(null, store, null, null, statePath);
        var root = JobStorage.GetRoot(job);
        int SetCount() => new CatalogStore().Load(root).Sets.Count;

        DateTime Local(int day, int hour, int minute, int second = 0) => new(2026, 1, day, hour, minute, second, DateTimeKind.Local);

        // Первый проход: задание ставится на учёт, прошлые запуски не выполняются.
        var r0 = scheduler.Tick(Local(10, 2, 59));
        AssertEqual(0, r0.BackupsStarted + r0.CleanupsStarted, "Первый проход только запоминает расписание");
        AssertEqual(0, SetCount(), "При первом обнаружении задания бэкап не создаётся");
        AssertTrue(File.Exists(PathUtil.Ext(statePath)), "Файл состояния службы должен быть создан");

        // Наступает 03:00 — плановый бэкап; повторный проход в тот же момент не дублирует запуск.
        var r1 = scheduler.Tick(Local(10, 3, 0, 30));
        AssertEqual(1, r1.BackupsStarted, "Плановый бэкап в 03:00");
        AssertEqual(0, r1.CleanupsStarted, "Очистка ещё не наступила");
        AssertEqual(1, SetCount(), "Создан один набор");
        var r1Repeat = scheduler.Tick(Local(10, 3, 5));
        AssertEqual(0, r1Repeat.BackupsStarted, "Повторный проход не запускает бэкап второй раз");
        AssertEqual(1, SetCount(), "Количество наборов не изменилось");

        // 04:00 — плановая очистка, без повторного бэкапа.
        var r2 = scheduler.Tick(Local(10, 4, 0, 10));
        AssertEqual(0, r2.BackupsStarted, "В 04:00 бэкап не запускается повторно");
        AssertEqual(1, r2.CleanupsStarted, "Плановая очистка в 04:00");
        var r2Repeat = scheduler.Tick(Local(10, 4, 5));
        AssertEqual(0, r2Repeat.CleanupsStarted, "Повторная очистка не запускается");

        // Служба была остановлена несколько дней: при следующем проходе выполняется один догоняющий запуск.
        var r3 = scheduler.Tick(Local(13, 5, 0));
        AssertEqual(1, r3.BackupsStarted, "Пропущенный плановый бэкап выполняется один раз");
        AssertEqual(1, r3.CleanupsStarted, "Пропущенная очистка выполняется один раз");
        AssertEqual(2, SetCount(), "После догоняющего запуска два набора");
        var r3Repeat = scheduler.Tick(Local(13, 5, 1));
        AssertEqual(0, r3Repeat.BackupsStarted + r3Repeat.CleanupsStarted, "После догоняющего запуска повторов нет");
        AssertEqual(2, SetCount(), "Количество наборов — два");

        // Состояние сохраняется в service-state.json.
        var stateJson = File.ReadAllText(PathUtil.Ext(statePath));
        var state = System.Text.Json.JsonSerializer.Deserialize<ServiceState>(stateJson, JsonDefaults.Config);
        AssertTrue(state != null && state.Jobs.ContainsKey(job.Id.ToString("D")), "Состояние задания сохранено в файле службы");
        AssertTrue(state!.Jobs[job.Id.ToString("D")].LastBackupOccurrenceUtc.HasValue, "Запомнен момент последнего планового бэкапа");
        AssertTrue(state.Jobs[job.Id.ToString("D")].LastCleanupOccurrenceUtc.HasValue, "Запомнен момент последней плановой очистки");

        // Следующий день: снова плановый бэкап.
        var r4 = scheduler.Tick(Local(14, 3, 1));
        AssertEqual(1, r4.BackupsStarted, "На следующий день бэкап снова выполняется");
        AssertEqual(3, SetCount(), "Создан третий набор");

        // Отключённое задание не выполняется.
        job.Enabled = false;
        store.Save(new BackupConfig { Settings = new AppSettings(), Jobs = new() { job } });
        var r5 = scheduler.Tick(Local(15, 3, 1));
        AssertEqual(0, r5.BackupsStarted + r5.CleanupsStarted, "Отключённое задание не запускается службой");
        AssertEqual(3, SetCount(), "Новых наборов нет");

        // Пустой список заданий и отсутствие состояния не приводят к ошибкам.
        store.Save(new BackupConfig { Settings = new AppSettings(), Jobs = new() });
        var r6 = scheduler.Tick(Local(16, 12, 0));
        AssertEqual(0, r6.BackupsStarted + r6.CleanupsStarted, "Без заданий служба ничего не делает");
    }

    private static async Task TestRuntimeOverlapGuard()
    {
        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");

        var job = NewJob(td, "Рекурсия", BackupType.Full, src);
        job.Destination = src; // назначение совпадает с источником
        var ex = await AssertThrowsAsync<BackupException>(() => Engine.RunAsync(job), "Назначение внутри источника");
        AssertTrue(ex.Message.Contains("вкладываться", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о рекурсии: " + ex.Message);
        AssertTrue(!DirExists(JobStorage.GetRoot(job)), "Папка хранения не должна создаваться внутри источника");

        job.Destination = Path.Combine(src, "nested-backup");
        ex = await AssertThrowsAsync<BackupException>(() => Engine.RunAsync(job), "Назначение вложено в источник");
        AssertTrue(ex.Message.Contains("вкладываться", StringComparison.OrdinalIgnoreCase), "Понятное сообщение о вложенном назначении: " + ex.Message);
        AssertTrue(!DirExists(job.Destination), "Вложенная папка назначения не должна создаваться");
    }

    private static async Task TestVssFallback()
    {
        if (WindowsElevation.IsAdministrator()) return; // тест рассчитан на запуск без повышенных прав

        using var td = new TestDir();
        var src = td.P("src");
        Write(Path.Combine(src, "a.txt"), "a");

        var strictJob = NewJob(td, "VSS строгий", BackupType.Full, src);
        strictJob.UseVss = true;
        strictJob.FallbackToLive = false;
        var ex = await AssertThrowsAsync<BackupException>(() => Engine.RunAsync(strictJob), "VSS без администратора");
        AssertTrue(ex.Message.Contains("теневую копию", StringComparison.OrdinalIgnoreCase), "Сообщение про теневую копию: " + ex.Message);
        var root = JobStorage.GetRoot(strictJob);
        var cat = new CatalogStore().Load(root);
        AssertEqual(0, cat.Sets.Count, "Неудачный запуск не должен оставлять набор в каталоге");
        var backupsDir = Path.Combine(root, "backups");
        AssertTrue(!DirExists(backupsDir) || Directory.GetDirectories(PathUtil.Ext(backupsDir)).Length == 0, "Частичный набор должен быть удалён");

        var fallbackJob = NewJob(td, "VSS резервный", BackupType.Full, src);
        fallbackJob.UseVss = true;
        fallbackJob.FallbackToLive = true;
        var logDir = td.P("logs");
        var logger = new FileLogger(Path.Combine(logDir, "test.log"));
        var engine = new BackupEngine(logger);
        var result = await engine.RunAsync(fallbackJob);
        AssertTrue(!result.UsedShadowCopy, "Должен использоваться резервный режим без VSS");
        AssertEqual(1, result.Set.TotalFiles, "Файл скопирован в резервном режиме");
        AssertTrue(logger.ReadTail(100).Contains("резервный режим без VSS", StringComparison.Ordinal), "В журнале должно быть предупреждение о резервном режиме: " + logger.ReadTail(100));
    }

    private static Task TestVssPathMapping()
    {
        const string device = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7";
        AssertEqual(device, VssService.MapToSnapshotPath(@"C:\", @"C:\", device), "Корень тома");
        AssertEqual(device + @"\Users\Test\file.txt", VssService.MapToSnapshotPath(@"C:\Users\Test\file.txt", @"C:\", device), "Путь внутри тома");
        AssertEqual(device + @"\Docs\file.txt", VssService.MapToSnapshotPath(@"D:\Docs\file.txt", @"D:\", device), "Другой том");

        try { VssService.MapToSnapshotPath(@"D:\file.txt", @"C:\", device); throw new Exception("Ожидалось ArgumentException"); }
        catch (ArgumentException) { }
        try { VssService.MapToSnapshotPath(@"C:\file.txt", @"C:\", @"C:\Windows"); throw new Exception("Ожидалось ArgumentException"); }
        catch (ArgumentException) { }
        try { VssService.MapToSnapshotPath(@"C:\..\file.txt", @"C:\", device); throw new Exception("Ожидалось ArgumentException"); }
        catch (ArgumentException) { }

        AssertEqual("C_Users_Test_Documents", PathUtil.MakeSourceLabel(@"C:\Users\Test\Documents"), "Метка источника");
        AssertEqual("C_drive", PathUtil.MakeSourceLabel(@"C:\"), "Метка корня диска");
        return Task.CompletedTask;
    }

    private static Task TestScheduleCalculator()
    {
        var now = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Unspecified); // понедельник
        DateTime? Next(ScheduleConfig s) => ScheduleCalculator.GetNextOccurrence(s, now);

        AssertEqual(new DateTime(2026, 12, 28, 11, 0, 0), Next(new ScheduleConfig { Frequency = ScheduleFrequency.Daily, Time = "11:00" }), "Ежедневно, время ещё не наступило");
        AssertEqual(new DateTime(2026, 12, 29, 9, 0, 0), Next(new ScheduleConfig { Frequency = ScheduleFrequency.Daily, Time = "09:00" }), "Ежедневно, время прошло");
        AssertEqual(new DateTime(2026, 12, 29, 10, 0, 0), Next(new ScheduleConfig { Frequency = ScheduleFrequency.Daily, Time = "10:00" }), "Ежедневно, ровно сейчас — следующий день");

        AssertEqual(new DateTime(2026, 12, 28, 11, 0, 0),
            Next(new ScheduleConfig { Frequency = ScheduleFrequency.Weekly, Time = "11:00", DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Wednesday } }), "Еженедельно, сегодня ещё будет");
        AssertEqual(new DateTime(2026, 12, 30, 9, 0, 0),
            Next(new ScheduleConfig { Frequency = ScheduleFrequency.Weekly, Time = "09:00", DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Wednesday } }), "Еженедельно, следующий выбранный день");
        AssertEqual(new DateTime(2027, 1, 3, 9, 0, 0),
            Next(new ScheduleConfig { Frequency = ScheduleFrequency.Weekly, Time = "09:00", DaysOfWeek = new() { DayOfWeek.Sunday } }), "Еженедельно, воскресенье на следующей неделе");
        AssertEqual<DateTime?>(null, Next(new ScheduleConfig { Frequency = ScheduleFrequency.Weekly, Time = "09:00", DaysOfWeek = new() }), "Еженедельно без дней");
        AssertEqual<DateTime?>(null, Next(new ScheduleConfig { Enabled = false, Frequency = ScheduleFrequency.Daily, Time = "09:00" }), "Выключенное расписание");

        AssertEqual(new DateTime(2027, 1, 5, 3, 0, 0), Next(new ScheduleConfig { Frequency = ScheduleFrequency.Monthly, Time = "03:00", DayOfMonth = 5 }), "Ежемесячно, 5 число уже прошло");
        AssertEqual(new DateTime(2026, 12, 28, 11, 0, 0), Next(new ScheduleConfig { Frequency = ScheduleFrequency.Monthly, Time = "11:00", DayOfMonth = 28 }), "Ежемесячно, сегодня 28 и время ещё не наступило");
        AssertEqual<DateTime?>(null, Next(new ScheduleConfig { Frequency = ScheduleFrequency.Monthly, Time = "03:00", DayOfMonth = 29 }), "29 число не поддерживается");
        AssertEqual<DateTime?>(null, Next(new ScheduleConfig { Frequency = ScheduleFrequency.Daily, Time = "25:99" }), "Некорректное время");

        var runs = ScheduleCalculator.GetNextRuns(new ScheduleConfig { Frequency = ScheduleFrequency.Daily, Time = "09:00" }, now, 3);
        AssertEqual(3, runs.Count, "Три следующих запуска");
        AssertEqual(new DateTime(2026, 12, 29, 9, 0, 0), runs[0], "Запуск 1");
        AssertEqual(new DateTime(2026, 12, 30, 9, 0, 0), runs[1], "Запуск 2");
        AssertEqual(new DateTime(2026, 12, 31, 9, 0, 0), runs[2], "Запуск 3");
        return Task.CompletedTask;
    }

    private static Task TestTaskXml()
    {
        var now = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Local);
        var job = Defaults.CreateJob();
        job.Id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        job.Name = "Документы & <отчёты>";
        job.Type = BackupType.Incremental;
        job.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Weekly, Time = "23:30", DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Friday } };
        job.CleanupSchedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "04:15", DayOfMonth = 5 };

        var dailyXml = TaskSchedulerService.BuildTaskXml(job, cleanup: false, @"C:\Program Files\Shadow Backup\ShadowBackup.exe", now);
        var doc = XDocument.Parse(dailyXml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        AssertTrue(dailyXml.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", StringComparison.Ordinal), "XML должен объявлять UTF-16 (файл пишется в Unicode)");

        var backupTask = doc.Root!.Element(ns + "Triggers")!.Element(ns + "CalendarTrigger")!;
        AssertEqual("2026-12-28T23:30:00", backupTask.Element(ns + "StartBoundary")!.Value, "StartBoundary — ближайший запуск (сегодня понедельник)");
        var week = backupTask.Element(ns + "ScheduleByWeek")!;
        AssertEqual(1, int.Parse(week.Element(ns + "WeeksInterval")!.Value), "WeeksInterval");
        var days = week.Element(ns + "DaysOfWeek")!.Elements().Select(e => e.Name.LocalName).ToList();
        AssertTrue(days.SequenceEqual(new[] { "Monday", "Friday" }), "Дни недели: " + string.Join(",", days));

        AssertEqual("S-1-5-18", doc.Root.Element(ns + "Principals")!.Element(ns + "Principal")!.Element(ns + "UserId")!.Value, "Задача выполняется от SYSTEM");
        AssertEqual("true", doc.Root.Element(ns + "Settings")!.Element(ns + "StartWhenAvailable")!.Value, "Пропущенный запуск выполняется при первой возможности");
        AssertEqual("false", doc.Root.Element(ns + "Settings")!.Element(ns + "DisallowStartIfOnBatteries")!.Value, "Запуск от батареи разрешён");
        AssertEqual("PT0S", doc.Root.Element(ns + "Settings")!.Element(ns + "ExecutionTimeLimit")!.Value, "Без ограничения времени выполнения");

        var exec = doc.Root.Element(ns + "Actions")!.Element(ns + "Exec")!;
        AssertEqual(@"C:\Program Files\Shadow Backup\ShadowBackup.exe", exec.Element(ns + "Command")!.Value, "Команда");
        AssertEqual("--run-job \"11111111-2222-3333-4444-555555555555\" --scheduled", exec.Element(ns + "Arguments")!.Value, "Аргументы запуска копирования");
        AssertTrue(doc.Root.Element(ns + "RegistrationInfo")!.Element(ns + "Description")!.Value.Contains("Документы & <отчёты>"), "Спецсимволы в описании должны быть экранированы и сохраняться");

        var cleanupXml = TaskSchedulerService.BuildTaskXml(job, cleanup: true, @"C:\Tools\ShadowBackup.exe", now);
        var cdoc = XDocument.Parse(cleanupXml);
        var ctrigger = cdoc.Root!.Element(ns + "Triggers")!.Element(ns + "CalendarTrigger")!;
        AssertEqual("2027-01-05T04:15:00", ctrigger.Element(ns + "StartBoundary")!.Value, "Ближайшая очистка — 5 января");
        var month = ctrigger.Element(ns + "ScheduleByMonth")!;
        AssertEqual("5", month.Element(ns + "DaysOfMonth")!.Element(ns + "Day")!.Value, "День месяца");
        AssertEqual(12, month.Element(ns + "Months")!.Elements().Count(), "Все 12 месяцев");
        AssertEqual("--cleanup-job \"11111111-2222-3333-4444-555555555555\" --scheduled",
            cdoc.Root.Element(ns + "Actions")!.Element(ns + "Exec")!.Element(ns + "Arguments")!.Value, "Аргументы очистки");

        var dailyJob = Defaults.CreateJob();
        dailyJob.Id = Guid.NewGuid();
        dailyJob.Name = "Ежедневный";
        dailyJob.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "03:00" };
        var ddoc = XDocument.Parse(TaskSchedulerService.BuildTaskXml(dailyJob, cleanup: false, @"C:\x\ShadowBackup.exe", now));
        AssertEqual("1", ddoc.Root!.Element(ns + "Triggers")!.Element(ns + "CalendarTrigger")!.Element(ns + "ScheduleByDay")!.Element(ns + "DaysInterval")!.Value, "Ежедневный интервал = 1");
        AssertEqual("2026-12-29T03:00:00", ddoc.Root.Element(ns + "Triggers")!.Element(ns + "CalendarTrigger")!.Element(ns + "StartBoundary")!.Value, "Ежедневный запуск завтра в 03:00");
        return Task.CompletedTask;
    }

    private static Task TestVssScriptSyntax()
    {
        using var td = new TestDir();
        var vss = new VssService(td.P("vss"));
        var ensure = typeof(VssService).GetMethod("EnsureScript", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                     ?? throw new Exception("Метод EnsureScript не найден");
        var scriptPath = (string)(ensure.Invoke(vss, null) ?? throw new Exception("Скрипт не создан"));
        AssertTrue(File.Exists(PathUtil.Ext(scriptPath)), "vss-helper.ps1 должен быть создан");
        var bytes = File.ReadAllBytes(PathUtil.Ext(scriptPath));
        AssertTrue(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "Скрипт должен быть в UTF-8 с BOM (для Windows PowerShell 5.1)");

        var parseCommand =
            "$t=$null;$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:SB_VSS_SCRIPT,[ref]$t,[ref]$e); " +
            "if($e.Count -gt 0){ $e | ForEach-Object { [Console]::Error.WriteLine($_.Message) }; exit 1 } else { exit 0 }";
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(parseCommand);
        psi.Environment["SB_VSS_SCRIPT"] = scriptPath;
        using var process = Process.Start(psi) ?? throw new Exception("Не удалось запустить powershell.exe");
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(20000);
        AssertEqual(0, process.ExitCode, "Синтаксических ошибок в vss-helper.ps1 быть не должно: " + stderr);
        return Task.CompletedTask;
    }

    private static Task TestValidation()
    {
        using var td = new TestDir();
        var src = td.P("src");
        var dest = td.P("dest");
        Directory.CreateDirectory(PathUtil.Ext(src));
        Directory.CreateDirectory(PathUtil.Ext(dest));
        Write(Path.Combine(src, "a.txt"), "a");

        BackupJob Job() => NewJob(td, "Валидация", BackupType.Full, src);

        var ok = Job();
        AssertTrue(JobValidator.TryValidate(ok, true, out var err), "Корректное задание должно проходить проверку: " + err);

        var j = Job(); j.Name = "  "; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Пустое имя");
        j = Job(); j.Sources.Clear(); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Нет источников");
        j = Job(); j.Destination = Path.Combine(src, "backup"); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Назначение внутри источника");
        j = Job(); j.Destination = td.P(); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Источник внутри назначения");
        j = Job(); j.Sources.Add(new SourceItem { Path = Path.Combine(src, "sub") }); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Вложенные источники");
        j = Job(); j.Sources.Add(new SourceItem { Path = src + Path.DirectorySeparatorChar }); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Дубликат источника");
        j = Job(); j.Sources.Add(new SourceItem { Path = td.P("missing") }); AssertTrue(!JobValidator.TryValidate(j, true, out _), "Несуществующий источник при сохранении");
        AssertTrue(JobValidator.TryValidate(j, false, out _), "Несуществующий источник допустим без проверки наличия");
        j = Job(); j.Destination = ""; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Пустое назначение");

        j = Job(); j.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Weekly, Time = "03:00", DaysOfWeek = new() }; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Нет дней недели");
        j = Job(); j.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Monthly, Time = "03:00", DayOfMonth = 29 }; AssertTrue(!JobValidator.TryValidate(j, true, out _), "День месяца 29");
        j = Job(); j.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "3:00" }; AssertTrue(JobValidator.TryValidate(j, true, out _), "Время 3:00 допустимо");
        j = Job(); j.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "25:00" }; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Неверное время");
        j = Job(); j.CleanupSchedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "99:99" }; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Неверное время очистки");
        j = Job(); j.Enabled = false; j.Schedule = new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Weekly, Time = "03:00", DaysOfWeek = new() }; AssertTrue(JobValidator.TryValidate(j, true, out _), "У отключённого задания расписание не проверяется");

        j = Job(); j.Retention = new RetentionPolicy { LimitByAge = false, LimitByCount = false, AlwaysKeepFull = false }; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Нет правил хранения");
        j = Job(); j.Retention.KeepDays = 0; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Срок хранения 0");
        j = Job(); j.Retention.LimitByCount = true; j.Retention.KeepLastCount = 0; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Количество версий 0");
        j = Job(); j.Retention.KeepFullCount = 0; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Обязательных полных 0");
        j = Job(); j.FullEveryDays = 366; AssertTrue(!JobValidator.TryValidate(j, true, out _), "FullEveryDays > 365");
        j = Job(); j.CopyThreads = 33; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Потоков копирования больше 32");
        j = Job(); j.CopyThreads = -1; AssertTrue(!JobValidator.TryValidate(j, true, out _), "Отрицательное число потоков");
        j = Job(); j.CopyThreads = 0; AssertTrue(JobValidator.TryValidate(j, true, out _), "0 потоков — автоматически");
        j = Job(); j.CopyThreads = 8; AssertTrue(JobValidator.TryValidate(j, true, out _), "8 потоков допустимо");
        j = Job(); j.Type = BackupType.Differential; j.FullEveryDays = 0; AssertTrue(JobValidator.TryValidate(j, true, out _), "Дифференциальный с FullEveryDays=0 допустим");
        return Task.CompletedTask;
    }

    private static Task TestExclusionMatcher()
    {
        var m = new ExclusionMatcher(new[] { "*.tmp", "node_modules", @"cache\*.log", "?.bak", @"logs\debug\*", " trailing " });
        AssertTrue(m.IsExcluded("a.tmp", "a.tmp", false), "*.tmp по имени");
        AssertTrue(m.IsExcluded(@"sub\deep\a.tmp", "a.tmp", false), "*.tmp на любой глубине");
        AssertTrue(m.IsExcluded(@"x\node_modules", "node_modules", true), "папка node_modules на любой глубине");
        AssertTrue(m.IsExcluded(@"cache\old.log", "old.log", false), @"cache\*.log по пути");
        AssertTrue(!m.IsExcluded(@"sub\cache\old.log", "old.log", false), @"cache\*.log не должен совпадать с вложенным cache");
        AssertTrue(m.IsExcluded("a.bak", "a.bak", false), "?.bak — один символ");
        AssertTrue(!m.IsExcluded("ab.bak", "ab.bak", false), "?.bak не совпадает с двумя символами");
        AssertTrue(m.IsExcluded(@"logs\debug\x.txt", "x.txt", false), @"logs\debug\*");
        AssertTrue(!m.IsExcluded("normal.txt", "normal.txt", false), "обычный файл");
        AssertTrue(!m.IsExcluded("trailing.txt", "trailing.txt", false), "пробелы в маске обрезаются");
        AssertTrue(new ExclusionMatcher(Array.Empty<string>()).HasRules == false, "Пустой список масок");
        return Task.CompletedTask;
    }

    private static async Task TestLongPaths()
    {
        using var td = new TestDir();
        var src = td.P("long-source");
        var segment = new string('s', 55);
        var rel = string.Join("\\", Enumerable.Repeat(segment, 5)) + "\\deep-file.txt";
        var deepSource = Path.Combine(src, rel.Replace('\\', Path.DirectorySeparatorChar));
        AssertTrue(deepSource.Length > 300, "Путь источника должен быть длиннее 300 символов");
        Write(deepSource, "deep-content");

        var job = NewJob(td, "Длинные пути", BackupType.Full, src);
        // Сделаем и папку хранения длинной.
        job.StorageFolder = new string('d', 70) + "-" + job.Id.ToString("N")[..8];
        var full = await Engine.RunAsync(job);
        AssertEqual(1, full.Set.TotalFiles, "Глубокий файл должен быть найден");
        AssertEqual("deep-content", Read(Path.Combine(JobStorage.GetSetDir(JobStorage.GetRoot(job), full.Set.Id), "payload", job.Sources[0].Id, rel)), "payload глубокого файла");

        var targetBase = Path.Combine(td.P("restore-target"), new string('r', 60));
        var target = Restored(td, targetBase, src, rel);
        AssertTrue(target.Length > 300, "Путь восстановления должен быть длиннее 300 символов");
        var restore = await new RestoreEngine().RestoreAsync(job, full.Set.Id, new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = Path.Combine(td.P("restore-target"), new string('r', 60)) });
        AssertEqual(1, restore.FilesRestored, "Глубокий файл восстановлен");
        AssertEqual("deep-content", Read(Path.Combine(Path.Combine(td.P("restore-target"), new string('r', 60)), PathUtil.MakeSourceLabel(src), rel)), "Содержимое глубокого файла после восстановления");
    }
}
