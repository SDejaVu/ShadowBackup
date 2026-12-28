using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ShadowBackup.Core.Infrastructure;

public enum WindowsServiceState
{
    Unknown = 0,
    Stopped = 1,
    StartPending = 2,
    StopPending = 3,
    Running = 4,
    ContinuePending = 5,
    PausePending = 6,
    Paused = 7
}

public sealed record WindowsServiceStatusInfo(bool Installed, WindowsServiceState State, string? Error = null);

/// <summary>
/// Установка, удаление, запуск и остановка службы ShadowBackupService через Service Control Manager.
/// Не требует внешних пакетов и не зависит от локализованного вывода sc.exe.
/// </summary>
public static class WindowsServiceManager
{
    public const string ServiceName = "ShadowBackupService";
    public const string DisplayName = "ShadowBackup Backup Service";
    public const string Description = "Фоновая служба резервного копирования ShadowBackup: выполняет задания по расписанию без входа пользователя в Windows.";

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint DELETE = 0x10000;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_AUTO_START = 0x00000002;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_CONFIG_DESCRIPTION = 1;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
    private const int ERROR_SERVICE_CANNOT_ACCEPT_CTRL = 1061;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_DESCRIPTION
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpDescription;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateServiceW(
        IntPtr scManager, string serviceName, string displayName, uint desiredAccess, uint serviceType,
        uint startType, uint errorControl, string binaryPathName, string? loadOrderGroup, IntPtr tagId,
        string? dependencies, string? serviceStartName, string? password);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(
        IntPtr service, uint serviceType, uint startType, uint errorControl, string? binaryPathName,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string? serviceStartName,
        string? password, string? displayName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig2W(IntPtr service, uint infoLevel, ref SERVICE_DESCRIPTION info);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS serviceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartServiceW(IntPtr service, uint numArgs, IntPtr args);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS serviceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    public static string ServiceBinaryPath(string exePath) => $"\"{exePath}\" --service";

    public static WindowsServiceStatusInfo GetStatus()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            return new WindowsServiceStatusInfo(false, WindowsServiceState.Unknown, Win32Message(error));
        }

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                return error == ERROR_SERVICE_DOES_NOT_EXIST
                    ? new WindowsServiceStatusInfo(false, WindowsServiceState.Stopped)
                    : new WindowsServiceStatusInfo(false, WindowsServiceState.Unknown, Win32Message(error));
            }

            if (!QueryServiceStatus(service, out var status))
                return new WindowsServiceStatusInfo(true, WindowsServiceState.Unknown, Win32Message(Marshal.GetLastWin32Error()));

            return new WindowsServiceStatusInfo(true, (WindowsServiceState)status.dwCurrentState);
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    public static bool IsInstalled() => GetStatus().Installed;

    /// <summary>Создаёт службу (автозапуск, LocalSystem) или обновляет путь к исполняемому файлу существующей службы.</summary>
    public static bool Install(string exePath, out string? error)
    {
        error = null;
        if (!WindowsElevation.IsAdministrator())
        {
            error = "Для установки службы нужны права администратора.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(PathUtil.Ext(exePath)))
        {
            error = $"Исполняемый файл службы не найден: «{exePath}».";
            return false;
        }

        var binaryPath = ServiceBinaryPath(exePath);
        var scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            error = "Не удалось открыть менеджер служб Windows: " + Win32Message(Marshal.GetLastWin32Error());
            return false;
        }

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
            if (service != IntPtr.Zero)
            {
                if (!ChangeServiceConfigW(service, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                        binaryPath, null, IntPtr.Zero, null, null, null, DisplayName))
                {
                    error = "Не удалось обновить параметры существующей службы: " + Win32Message(Marshal.GetLastWin32Error());
                    return false;
                }
            }
            else
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError != ERROR_SERVICE_DOES_NOT_EXIST)
                {
                    error = "Не удалось открыть службу: " + Win32Message(openError);
                    return false;
                }

                service = CreateServiceW(scm, ServiceName, DisplayName, SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS,
                    SERVICE_AUTO_START, SERVICE_ERROR_NORMAL, binaryPath, null, IntPtr.Zero, null, null, null);
                if (service == IntPtr.Zero)
                {
                    error = "Не удалось создать службу Windows: " + Win32Message(Marshal.GetLastWin32Error());
                    return false;
                }
            }

            try
            {
                var description = new SERVICE_DESCRIPTION { lpDescription = Description };
                ChangeServiceConfig2W(service, SERVICE_CONFIG_DESCRIPTION, ref description);
            }
            catch
            {
                // Описание не является обязательным для работы службы.
            }

            return true;
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    public static bool Start(out string? error)
    {
        error = null;
        if (!WindowsElevation.IsAdministrator())
        {
            error = "Для запуска службы нужны права администратора.";
            return false;
        }

        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            error = "Не удалось открыть менеджер служб Windows: " + Win32Message(Marshal.GetLastWin32Error());
            return false;
        }

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS | SERVICE_START);
            if (service == IntPtr.Zero)
            {
                error = "Служба не установлена или недоступна: " + Win32Message(Marshal.GetLastWin32Error());
                return false;
            }

            if (!QueryServiceStatus(service, out var status))
            {
                error = "Не удалось получить состояние службы: " + Win32Message(Marshal.GetLastWin32Error());
                return false;
            }
            if (status.dwCurrentState == (uint)WindowsServiceState.Running) return true;

            if (!StartServiceW(service, 0, IntPtr.Zero))
            {
                var startError = Marshal.GetLastWin32Error();
                if (startError != ERROR_SERVICE_ALREADY_RUNNING)
                {
                    error = "Не удалось запустить службу: " + Win32Message(startError);
                    return false;
                }
            }

            return WaitForState(service, WindowsServiceState.Running, TimeSpan.FromSeconds(25), out error);
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    public static bool Stop(out string? error)
    {
        error = null;
        if (!WindowsElevation.IsAdministrator())
        {
            error = "Для остановки службы нужны права администратора.";
            return false;
        }

        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            error = "Не удалось открыть менеджер служб Windows: " + Win32Message(Marshal.GetLastWin32Error());
            return false;
        }

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS | SERVICE_STOP);
            if (service == IntPtr.Zero)
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError == ERROR_SERVICE_DOES_NOT_EXIST) return true;
                error = "Не удалось открыть службу: " + Win32Message(openError);
                return false;
            }

            if (!QueryServiceStatus(service, out var status))
            {
                error = "Не удалось получить состояние службы: " + Win32Message(Marshal.GetLastWin32Error());
                return false;
            }
            if (status.dwCurrentState == (uint)WindowsServiceState.Stopped) return true;

            // Если служба ещё запускается, даём ей перейти в Running, затем посылаем Stop.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (status.dwCurrentState == (uint)WindowsServiceState.StartPending ||
                   status.dwCurrentState == (uint)WindowsServiceState.ContinuePending)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    error = "Служба не завершила запуск за отведённое время.";
                    return false;
                }
                Thread.Sleep(200);
                if (!QueryServiceStatus(service, out status))
                {
                    error = "Не удалось получить состояние службы: " + Win32Message(Marshal.GetLastWin32Error());
                    return false;
                }
            }
            if (status.dwCurrentState == (uint)WindowsServiceState.Stopped) return true;

            if (!ControlService(service, SERVICE_CONTROL_STOP, out _))
            {
                var controlError = Marshal.GetLastWin32Error();
                if (controlError != ERROR_SERVICE_NOT_ACTIVE && controlError != ERROR_SERVICE_CANNOT_ACCEPT_CTRL)
                {
                    error = "Не удалось остановить службу: " + Win32Message(controlError);
                    return false;
                }
            }

            return WaitForState(service, WindowsServiceState.Stopped, TimeSpan.FromSeconds(30), out error);
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    public static bool Uninstall(out string? error)
    {
        error = null;
        if (!WindowsElevation.IsAdministrator())
        {
            error = "Для удаления службы нужны права администратора.";
            return false;
        }

        var current = GetStatus();
        if (!current.Installed) return true;

        if (!Stop(out error)) return false;

        var scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero)
        {
            error = "Не удалось открыть менеджер служб Windows: " + Win32Message(Marshal.GetLastWin32Error());
            return false;
        }

        IntPtr service = IntPtr.Zero;
        try
        {
            service = OpenServiceW(scm, ServiceName, DELETE | SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                var openError = Marshal.GetLastWin32Error();
                if (openError == ERROR_SERVICE_DOES_NOT_EXIST) return true;
                error = "Не удалось открыть службу для удаления: " + Win32Message(openError);
                return false;
            }

            if (!DeleteService(service))
            {
                var deleteError = Marshal.GetLastWin32Error();
                // 1072 — служба уже помечена на удаление; считаем успехом.
                if (deleteError != 1072)
                {
                    error = "Не удалось удалить службу: " + Win32Message(deleteError);
                    return false;
                }
            }

            // Ждём фактического исчезновения службы (до 15 секунд).
            for (var i = 0; i < 75; i++)
            {
                Thread.Sleep(200);
                if (!GetStatus().Installed) return true;
            }
            return true;
        }
        finally
        {
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(scm);
        }
    }

    private static bool WaitForState(IntPtr service, WindowsServiceState wanted, TimeSpan timeout, out string? error)
    {
        error = null;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (QueryServiceStatus(service, out var status))
            {
                if (status.dwCurrentState == (uint)wanted) return true;
                if (wanted == WindowsServiceState.Running && status.dwCurrentState == (uint)WindowsServiceState.Stopped)
                {
                    error = "Служба завершилась сразу после запуска. Подробности — в журнале shadowbackup.log.";
                    return false;
                }
            }
            Thread.Sleep(250);
        }
        error = wanted == WindowsServiceState.Running
            ? "Служба не перешла в состояние «Работает» за отведённое время."
            : "Служба не остановилась за отведённое время.";
        return false;
    }

    private static string Win32Message(int error) => new Win32Exception(error).Message + $" (код {error})";
}
