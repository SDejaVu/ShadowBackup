using ShadowBackup.App.Ui;
using ShadowBackup.Core.Infrastructure;

namespace ShadowBackup.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        StartupDiagnostics.Initialize();
        try
        {
            if (args.Length > 0)
            {
                var command = args[0].ToLowerInvariant();
                if (command is "--run-job" or "--cleanup-job" or "--uninstall-tasks"
                    or "--service-install" or "--service-uninstall" or "--service-start" or "--service-stop" or "--service-status")
                {
                    StartupDiagnostics.Write("Режим CLI: " + command);
                    return CliRunner.RunAsync(args).GetAwaiter().GetResult();
                }
                if (command == "--diagnose")
                {
                    return DiagnosticsRunner.Run(args);
                }
                if (command == "--service")
                {
                    return ServiceHost.Run();
                }
            }

            // При обычном запуске запрашиваем повышение прав: VSS и Планировщик требуют администратора.
            // --no-elevate оставляет программу в ограниченном режиме (диагностика/разработка).
            var noElevate = args.Any(a => string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase));
            var elevated = args.Any(a => string.Equals(a, "--elevated", StringComparison.OrdinalIgnoreCase));
            var isAdmin = WindowsElevation.IsAdministrator();
            StartupDiagnostics.Write($"Режим GUI: администратор={isAdmin}, --no-elevate={noElevate}, --elevated={elevated}.");

            if (!noElevate && !elevated && !isAdmin)
            {
                StartupDiagnostics.Write("Требуется повышение прав, запускаю копию с UAC...");
                if (WindowsElevation.TryRelaunchElevated(out var elevationError))
                {
                    StartupDiagnostics.Write("Копия с повышением прав запущена, исходный процесс завершается.");
                    return 0;
                }
                StartupDiagnostics.Write("Повышение прав не выполнено: " + (elevationError ?? "неизвестная причина") + ". Продолжаю в ограниченном режиме.");
            }

            // Один экземпляр на сеанс: повторный запуск разворачивает уже работающее окно (в том числе из трея).
            using var singleInstance = SingleInstance.TryAcquire(out var signaledExisting);
            if (singleInstance == null)
            {
                StartupDiagnostics.Write(signaledExisting
                    ? "Обнаружен уже запущенный экземпляр; ему отправлена команда развернуть окно."
                    : "Обнаружен уже запущенный экземпляр, но связаться с ним не удалось.");
                if (!signaledExisting)
                    TryShowError("ShadowBackup уже запущен. Найдите его значок в области уведомлений рядом с часами.", "ShadowBackup");
                return 0;
            }

            StartupDiagnostics.Write("Инициализация WinForms...");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Application.ThreadException += (_, e) =>
            {
                StartupDiagnostics.Write("Ошибка интерфейса (ThreadException): " + e.Exception);
                try { new FileLogger().Error("Ошибка интерфейса: " + e.Exception); } catch { }
                TryShowError(
                    "Произошла непредвиденная ошибка:\n" + e.Exception.Message +
                    "\n\nПодробности записаны в журнал." + DiagnosticPathNote(),
                    "ShadowBackup");
            };

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                StartupDiagnostics.Write("Критическая ошибка (UnhandledException): " + e.ExceptionObject);
                try { new FileLogger().Error("Критическая ошибка: " + e.ExceptionObject); } catch { }
            };

            try
            {
                StartupDiagnostics.Write("Создание главного окна...");
                using var form = new MainForm(singleInstance.ShowEvent);
                StartupDiagnostics.Write("Главное окно создано, запуск цикла сообщений.");
                Application.Run(form);
                StartupDiagnostics.Write("Цикл сообщений завершён штатно.");
                return 0;
            }
            catch (Exception ex)
            {
                StartupDiagnostics.Write("Не удалось запустить приложение: " + ex);
                try { new FileLogger().Error("Не удалось запустить приложение: " + ex); } catch { }
                TryShowError(
                    "Не удалось запустить ShadowBackup:\n" + ex.Message + DiagnosticPathNote(),
                    "ShadowBackup");
                return 1;
            }
        }
        catch (Exception ex)
        {
            StartupDiagnostics.Write("Критическая ошибка запуска: " + ex);
            TryShowError(
                "Не удалось запустить ShadowBackup:\n" + ex.Message + DiagnosticPathNote(),
                "ShadowBackup");
            return 1;
        }
    }

    private static string DiagnosticPathNote()
    {
        var path = StartupDiagnostics.LogPath;
        return string.IsNullOrEmpty(path)
            ? string.Empty
            : $"\n\nЖурнал запуска: {path}\nДля полной диагностики выполните в командной строке: ShadowBackup.exe --diagnose";
    }

    private static void TryShowError(string text, string title)
    {
        try
        {
            MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            // Например, в неинтерактивном сеансе Windows MessageBox недоступен — ошибка уже в журнале запуска.
            StartupDiagnostics.Write("Не удалось показать MessageBox: " + ex.Message);
        }
    }
}
