using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using ShadowBackup.Core.Infrastructure;

namespace ShadowBackup.Core.Services;

public sealed class ShadowSnapshot
{
    public string Id { get; init; } = string.Empty;
    public string DeviceObject { get; init; } = string.Empty;
    public string VolumeRoot { get; init; } = string.Empty;
}

/// <summary>
/// Создание и удаление теневых копий томов через Win32_ShadowCopy (WMI/CIM).
/// Используется штатный Windows PowerShell 5.1, входящий в состав Windows 10/11.
/// </summary>
public sealed class VssService
{
    private const string ScriptFileName = "vss-helper.ps1";
    private readonly string _scriptDir;
    private readonly IAppLogger? _logger;

    private static readonly Regex VolumeRegex = new(@"^[A-Za-z]:\\$", RegexOptions.Compiled);
    private static readonly Regex ShadowIdRegex = new(@"^\{[0-9A-Fa-f\-]+\}$", RegexOptions.Compiled);
    private static readonly Regex DeviceRegex = new(@"^\\\\\?\\GLOBALROOT\\Device\\[A-Za-z0-9]+$", RegexOptions.Compiled);

    public VssService(string? scriptDirectory = null, IAppLogger? logger = null)
    {
        _scriptDir = scriptDirectory ?? AppPaths.DataDir;
        _logger = logger;
    }

    public string ScriptPath => Path.Combine(_scriptDir, ScriptFileName);

    public async Task<ShadowSnapshot> CreateSnapshotAsync(string volumeRoot, CancellationToken cancellationToken = default)
    {
        if (!WindowsElevation.IsAdministrator())
            throw new VssUnavailableException("Для создания теневой копии нужны права администратора.");

        if (string.IsNullOrEmpty(volumeRoot) || !VolumeRegex.IsMatch(volumeRoot))
            throw new VssUnavailableException($"Некорректный том для теневой копии: «{volumeRoot}».");

        var stdout = await RunPowerShellAsync("create", volumeRoot, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(stdout.Trim());
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var device = root.TryGetProperty("device", out var devEl) ? devEl.GetString() ?? string.Empty : string.Empty;
            if (!ShadowIdRegex.IsMatch(id) || !DeviceRegex.IsMatch(device))
                throw new VssUnavailableException("VSS вернул неожиданный идентификатор или путь теневой копии.");
            _logger?.Info($"Создана теневая копия тома {volumeRoot} ({id}).");
            return new ShadowSnapshot { Id = id, DeviceObject = device, VolumeRoot = volumeRoot.ToUpperInvariant() };
        }
        catch (JsonException ex)
        {
            throw new VssUnavailableException("Не удалось разобрать ответ VSS: " + Truncate(stdout, 300), ex);
        }
    }

    public async Task DeleteSnapshotAsync(string shadowId, CancellationToken cancellationToken = default)
    {
        if (!ShadowIdRegex.IsMatch(shadowId))
            throw new VssUnavailableException("Некорректный идентификатор теневой копии для удаления.");

        try
        {
            await RunPowerShellAsync("delete", shadowId, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            _logger?.Info($"Теневая копия {shadowId} удалена.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Удаление снимка — best effort в финализаторе: не маскируем исходную ошибку, но пишем в журнал.
            _logger?.Warn($"Не удалось удалить теневую копию {shadowId}: {ex.Message}");
            throw new VssUnavailableException($"Не удалось удалить теневую копию {shadowId}: {ex.Message}", ex);
        }
    }

    /// <summary>Преобразует обычный путь тома в путь внутри теневой копии.</summary>
    public static string MapToSnapshotPath(string fullPath, string volumeRoot, string deviceObject)
    {
        if (!DeviceRegex.IsMatch(deviceObject))
            throw new ArgumentException("Некорректное устройство теневой копии.", nameof(deviceObject));
        if (!fullPath.StartsWith(volumeRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Путь не принадлежит тому теневой копии.", nameof(fullPath));

        var relative = fullPath.Substring(volumeRoot.Length).TrimStart('\\', '/');
        if (relative.Length == 0) return deviceObject;

        foreach (var part in relative.Split('\\', '/'))
        {
            if (part is "." or "..")
                throw new ArgumentException("Путь содержит недопустимые элементы.", nameof(fullPath));
        }
        return deviceObject + "\\" + relative.Replace('/', '\\');
    }

    private async Task<string> RunPowerShellAsync(string action, string value, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var scriptPath = EnsureScript();
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell)) powershell = "powershell.exe";

        var psi = new ProcessStartInfo
        {
            FileName = powershell,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[]
                 {
                     "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-OutputFormat", "Text", "-File", scriptPath, "-Action", action, "-Value", value
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                throw new VssUnavailableException("Не удалось запустить Windows PowerShell для работы с VSS.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new VssUnavailableException("Не удалось запустить Windows PowerShell для работы с VSS: " + ex.Message, ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new VssUnavailableException($"Операция VSS не завершилась за {(int)timeout.TotalMinutes} мин.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new VssUnavailableException(ExtractErrorMessage(stderr, stdout, process.ExitCode));
        return stdout;
    }

    private string EnsureScript()
    {
        try
        {
            Directory.CreateDirectory(PathUtil.Ext(_scriptDir));
            var ext = PathUtil.Ext(ScriptPath);
            if (!File.Exists(ext) || !string.Equals(File.ReadAllText(ext), ScriptBody, StringComparison.Ordinal))
                File.WriteAllText(ext, ScriptBody, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return ScriptPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VssUnavailableException($"Не удалось подготовить вспомогательный скрипт VSS в «{_scriptDir}»: {ex.Message}", ex);
        }
    }

    private static string ExtractErrorMessage(string stderr, string stdout, int exitCode)
    {
        var text = (stderr ?? string.Empty).Trim();
        if (text.Length == 0) text = (stdout ?? string.Empty).Trim();
        if (text.Length == 0) return $"VSS завершился с кодом {exitCode} (без описания). Возможно, том не поддерживает теневое копирование или недостаточно прав.";

        // Ошибки PowerShell при перенаправлении stderr иногда приходят в CLIXML.
        if (text.Contains("<S S=\"Error\">", StringComparison.Ordinal))
        {
            try
            {
                var doc = new XmlDocument();
                var xmlStart = text.IndexOf("<Objs", StringComparison.Ordinal);
                if (xmlStart >= 0)
                {
                    doc.LoadXml(text[xmlStart..]);
                    var nodes = doc.SelectNodes("//*[local-name()='S' and @S='Error']");
                    if (nodes != null)
                    {
                        var sb = new StringBuilder();
                        foreach (XmlNode node in nodes) sb.Append(node.InnerText);
                        var joined = sb.ToString().Trim();
                        if (joined.Length > 0) text = joined;
                    }
                }
            }
            catch (XmlException) { }
        }

        var lines = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = lines.FirstOrDefault(l => !l.StartsWith('+') && !l.StartsWith("CategoryInfo", StringComparison.OrdinalIgnoreCase)
                                              && !l.StartsWith("FullyQualifiedErrorId", StringComparison.OrdinalIgnoreCase));
        var message = (first ?? text).Replace(" | ", " ").Trim();
        return Truncate(message, 500);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";

    private const string ScriptBody = """
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('create', 'delete')]
    [string]$Action,
    [Parameter(Mandatory = $true)]
    [string]$Value
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try {
    [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

    if ($Action -eq 'create') {
        if ($Value -notmatch '^[A-Za-z]:\\$') { throw 'Некорректный том для теневой копии.' }
        $result = Invoke-CimMethod -ClassName Win32_ShadowCopy -MethodName Create -Arguments @{ Volume = $Value; Context = 'ClientAccessible' }
        if ($null -eq $result -or [int]$result.ReturnValue -ne 0) {
            $code = if ($null -eq $result) { 'нет ответа' } else { [string]$result.ReturnValue }
            throw "Win32_ShadowCopy.Create завершился с кодом $code. Том должен поддерживать VSS (NTFS/ReFS), а программа должна быть запущена от имени администратора."
        }
        $shadowId = [string]$result.ShadowID
        $shadow = Get-CimInstance -ClassName Win32_ShadowCopy -Filter "ID='$shadowId'"
        if ($null -eq $shadow) { throw 'Теневая копия создана, но не найдена в списке Win32_ShadowCopy.' }
        [pscustomobject]@{ id = $shadowId; device = [string]$shadow.DeviceObject } | ConvertTo-Json -Compress
    }
    else {
        if ($Value -notmatch '^\{[0-9A-Fa-f\-]+\}$') { throw 'Некорректный идентификатор теневой копии.' }
        $shadow = Get-CimInstance -ClassName Win32_ShadowCopy -Filter "ID='$Value'"
        if ($null -ne $shadow) {
            $result = Invoke-CimMethod -InputObject $shadow -MethodName Delete
            if ($null -eq $result -or [int]$result.ReturnValue -ne 0) {
                $code = if ($null -eq $result) { 'нет ответа' } else { [string]$result.ReturnValue }
                throw "Win32_ShadowCopy.Delete завершился с кодом $code."
            }
        }
    }
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
""";
}
