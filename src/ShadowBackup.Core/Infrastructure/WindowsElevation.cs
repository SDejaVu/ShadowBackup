using System.Diagnostics;
using System.Security.Principal;

namespace ShadowBackup.Core.Infrastructure;

public static class WindowsElevation
{
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRelaunchElevated(out string? error)
    {
        error = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                error = "Не удалось определить путь к программе.";
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory
            };
            if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var dll = Path.Combine(AppContext.BaseDirectory, "ShadowBackup.dll");
                psi.FileName = exe;
                psi.Arguments = $"\"{dll}\" --elevated";
            }
            else
            {
                psi.Arguments = "--elevated";
            }

            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Запуск от имени администратора отменён пользователем.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
