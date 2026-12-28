using System.ComponentModel;
using System.Runtime.InteropServices;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App;

/// <summary>
/// Хост службы Windows (без внешних пакетов): подключается к Service Control Manager,
/// запускает ServiceScheduler и корректно обрабатывает Stop/Shutdown.
/// </summary>
internal static class ServiceHost
{
    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_ACCEPT_STOP = 0x00000001;
    private const uint SERVICE_ACCEPT_SHUTDOWN = 0x00000004;

    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_START_PENDING = 2;
    private const uint SERVICE_STOP_PENDING = 3;
    private const uint SERVICE_RUNNING = 4;

    private const uint SERVICE_CONTROL_STOP = 1;
    private const uint SERVICE_CONTROL_INTERROGATE = 4;
    private const uint SERVICE_CONTROL_SHUTDOWN = 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ServiceName;

        [MarshalAs(UnmanagedType.FunctionPtr)]
        public ServiceMainFunction? ServiceProc;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void ServiceMainFunction(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint HandlerExFunction(uint control, uint eventType, IntPtr eventData, IntPtr context);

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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW([In] SERVICE_TABLE_ENTRY[] serviceTable);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string serviceName, HandlerExFunction handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr statusHandle, ref SERVICE_STATUS serviceStatus);

    private static readonly ServiceMainFunction ServiceMainDelegate = ServiceMain;
    private static readonly HandlerExFunction HandlerDelegate = ServiceControlHandler;
    private static readonly ManualResetEventSlim WorkerDone = new(false);

    private static IntPtr _statusHandle = IntPtr.Zero;
    private static CancellationTokenSource? _cts;
    private static FileLogger? _logger;
    private static uint _currentState = SERVICE_STOPPED;
    private static uint _checkPoint;

    public static int Run()
    {
        _logger = new FileLogger();
        try
        {
            var table = new[]
            {
                new SERVICE_TABLE_ENTRY { ServiceName = WindowsServiceManager.ServiceName, ServiceProc = ServiceMainDelegate },
                new SERVICE_TABLE_ENTRY { ServiceName = null, ServiceProc = null }
            };

            if (!StartServiceCtrlDispatcherW(table))
            {
                var error = Marshal.GetLastWin32Error();
                _logger.Error($"Служба: не удалось подключиться к диспетчеру служб Windows (код {error}: {new Win32Exception(error).Message}). Запускайте режим --service только через установленную службу (--service-install).");
                return 1;
            }
            return 0;
        }
        catch (Exception ex)
        {
            _logger.Error("Служба: критическая ошибка хоста — " + ex);
            return 1;
        }
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        try
        {
            _statusHandle = RegisterServiceCtrlHandlerExW(WindowsServiceManager.ServiceName, HandlerDelegate, IntPtr.Zero);
            if (_statusHandle == IntPtr.Zero) return;

            SetStatus(SERVICE_START_PENDING, 0, 3000);
            _cts = new CancellationTokenSource();
            _checkPoint = 0;
            WorkerDone.Reset();
            var tokenSource = _cts;

            var worker = new Thread(() =>
            {
                try
                {
                    _logger?.Info("Служба ShadowBackup: запуск.");
                    var scheduler = new ServiceScheduler(_logger);
                    scheduler.Run(tokenSource.Token);
                }
                catch (Exception ex)
                {
                    _logger?.Error("Служба ShadowBackup: критическая ошибка планировщика — " + ex);
                }
                finally
                {
                    try { WorkerDone.Set(); } catch { }
                }
            })
            {
                IsBackground = true,
                Name = "ShadowBackup-Service"
            };
            worker.Start();

            if (!tokenSource.IsCancellationRequested)
                SetStatus(SERVICE_RUNNING, SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN, 0);
            WorkerDone.Wait();
            _logger?.Info("Служба ShadowBackup: остановлена.");
            SetStatus(SERVICE_STOPPED, 0, 0);
        }
        catch (Exception ex)
        {
            _logger?.Error("Служба ShadowBackup: ошибка ServiceMain — " + ex);
            if (_statusHandle != IntPtr.Zero)
            {
                try { SetStatus(SERVICE_STOPPED, 0, 0); } catch { }
            }
        }
    }

    private static uint ServiceControlHandler(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case SERVICE_CONTROL_STOP:
            case SERVICE_CONTROL_SHUTDOWN:
                if (_currentState == SERVICE_RUNNING || _currentState == SERVICE_START_PENDING)
                {
                    SetStatus(SERVICE_STOP_PENDING, 0, 30000);
                    try { _cts?.Cancel(); } catch { }
                }
                return 0;
            case SERVICE_CONTROL_INTERROGATE:
                return 0;
            default:
                return 0;
        }
    }

    private static void SetStatus(uint state, uint controlsAccepted, uint waitHint)
    {
        if (_statusHandle == IntPtr.Zero) return;
        _currentState = state;
        _checkPoint = state is SERVICE_START_PENDING or SERVICE_STOP_PENDING ? _checkPoint + 1 : 0;
        var status = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = state,
            dwControlsAccepted = controlsAccepted,
            dwWin32ExitCode = 0,
            dwServiceSpecificExitCode = 0,
            dwCheckPoint = _checkPoint,
            dwWaitHint = waitHint
        };
        SetServiceStatus(_statusHandle, ref status);
    }
}
