namespace ShadowBackup.Core.Infrastructure;

public class ShadowBackupException : Exception
{
    public ShadowBackupException(string message) : base(message) { }
    public ShadowBackupException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Ошибка задания/бэкапа, пригодная для показа пользователю.</summary>
public sealed class BackupException : ShadowBackupException
{
    public BackupException(string message) : base(message) { }
    public BackupException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Повреждены или отсутствуют метаданные резервных копий.</summary>
public sealed class BackupDataException : ShadowBackupException
{
    public BackupDataException(string message) : base(message) { }
    public BackupDataException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Задание уже выполняется другим процессом или окном.</summary>
public sealed class JobBusyException : ShadowBackupException
{
    public JobBusyException(string message) : base(message) { }
    public JobBusyException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Теневое копирование недоступно (нет прав, том не поддерживает VSS и т.п.).</summary>
public sealed class VssUnavailableException : ShadowBackupException
{
    public VssUnavailableException(string message) : base(message) { }
    public VssUnavailableException(string message, Exception inner) : base(message, inner) { }
}
