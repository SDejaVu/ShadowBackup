using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ShadowBackup.App;

/// <summary>Команда --diagnose: формирует отчёт о среде запуска и проверяет возможность создать окно WinForms.</summary>
internal static class DiagnosticsRunner
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    public static int Run(string[] args)
    {
        TryAttachConsole();
        var lines = new List<string>
        {
            "ShadowBackup — диагностика запуска",
            "Дата: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            "Версия: " + StartupDiagnostics.AppVersion,
            ""
        };
        lines.AddRange(StartupDiagnostics.BuildSummaryLines());
        lines.Add("");

        var formProbe = ProbeWinForms(out var formProbeOk);
        lines.Add("Проверка WinForms (создание окна): " + formProbe);

        var installationType = StartupDiagnostics.GetInstallationType();
        var isCore = installationType.Contains("Core", StringComparison.OrdinalIgnoreCase);
        if (isCore)
        {
            lines.Add("");
            lines.Add("ВЫВОД: Windows установлена в варианте Server Core (без графической оболочки / Desktop Experience).");
            lines.Add("Графический интерфейс ShadowBackup в таком режиме не отображается. Нужен сервер с ролью");
            lines.Add("«Сервер с графическим интерфейсом» (Desktop Experience) либо запуск на компьютере с Windows 10/11.");
            lines.Add("Резервное копирование по расписанию при этом может работать через CLI: ShadowBackup.exe --run-job <GUID>.");
        }
        if (!Environment.UserInteractive)
        {
            lines.Add("");
            lines.Add("ВЫВОД: процесс запущен в неинтерактивном сеансе — окно будет не видно. Запускайте программу в сеансе RDP/консоли пользователя.");
        }

        var report = string.Join(Environment.NewLine, lines);
        var reportPath = string.Empty;
        try
        {
            var tempDir = Core.Infrastructure.AppPaths.GetWritableTempDirectory();
            reportPath = Path.Combine(tempDir, "ShadowBackup-diagnostics.txt");
            File.WriteAllText(reportPath, report + Environment.NewLine, new UTF8Encoding(true));
        }
        catch
        {
            reportPath = string.Empty;
        }

        // Дублируем отчёт в ProgramData, если туда есть доступ на запись.
        try
        {
            var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ShadowBackup", "logs");
            if (StartupDiagnostics.IsDirectoryWritable(common))
                File.WriteAllText(Path.Combine(common, "diagnostics.txt"), report + Environment.NewLine, new UTF8Encoding(true));
        }
        catch { }

        try
        {
            Console.WriteLine(report);
            Console.WriteLine();
            Console.WriteLine(string.IsNullOrEmpty(reportPath) ? "Не удалось сохранить отчёт в TEMP." : "Отчёт сохранён: " + reportPath);
        }
        catch { }

        StartupDiagnostics.Write("Команда --diagnose выполнена; WinForms probe: " + formProbe);
        return formProbeOk ? 0 : 2;
    }

    private static string ProbeWinForms(out bool ok)
    {
        ok = false;
        try
        {
            var assembly = Assembly.Load("System.Windows.Forms");
            var formType = assembly.GetType("System.Windows.Forms.Form", throwOnError: true);
            if (formType == null) return "тип Form не найден";
            var form = Activator.CreateInstance(formType);
            try
            {
                var handle = formType.GetProperty("Handle")?.GetValue(form);
                ok = handle is IntPtr ptr && ptr != IntPtr.Zero;
                return ok ? "OK, окно создано" : "окно не создано (нулевой Handle)";
            }
            finally
            {
                (form as IDisposable)?.Dispose();
            }
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            return $"ОШИБКА: {inner.GetType().Name}: {inner.Message}";
        }
    }

    private static void TryAttachConsole()
    {
        try
        {
            if (!AttachConsole(AttachParentProcess)) return;
            var stdout = Console.OpenStandardOutput();
            Console.SetOut(new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true });
            var stderr = Console.OpenStandardError();
            Console.SetError(new StreamWriter(stderr, new UTF8Encoding(false)) { AutoFlush = true });
        }
        catch
        {
            // Без консоли отчёт всё равно сохраняется в файл.
        }
    }
}
