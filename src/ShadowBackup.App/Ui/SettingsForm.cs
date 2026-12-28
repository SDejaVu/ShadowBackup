using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

/// <summary>Общие настройки программы: уведомления, трей и управление службой Windows.</summary>
internal sealed class SettingsForm : Form
{
    private readonly CheckBox _chkNotify;
    private readonly CheckBox _chkMinimizeHint;
    private readonly CheckBox _chkStartMinimized;
    private readonly bool _isAdmin;
    private readonly IAppLogger? _logger;

    private Label _lblServiceStatus = null!;
    private Label _lblServiceDetails = null!;
    private RoundedButton _btnServiceInstall = null!;
    private RoundedButton _btnServiceStart = null!;
    private RoundedButton _btnServiceStop = null!;
    private RoundedButton _btnServiceRemove = null!;

    public AppSettings? ResultSettings { get; private set; }

    public SettingsForm(AppSettings current, bool isAdmin, IAppLogger? logger = null)
    {
        _isAdmin = isAdmin;
        _logger = logger;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "Настройки программы — ShadowBackup";
        ClientSize = new Size(660, 692);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiTheme.Page;
        Font = UiTheme.Font(9.5f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = UiTheme.Sidebar };
        var title = new Label
        {
            AutoSize = true, Location = new Point(24, 13), Text = "Настройки программы",
            Font = UiTheme.Font(14f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        var subtitle = new Label
        {
            AutoSize = true, Location = new Point(24, 42), Text = "Работа в трее, уведомления и служба Windows",
            Font = UiTheme.Font(9f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 18, 24, 10), Size = new Size(660, 556) };
        var content = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(612, 528) };
        body.Controls.Add(content);

        content.Controls.Add(new Label
        {
            AutoSize = true, Location = new Point(0, 0), Text = "Поведение и уведомления",
            Font = UiTheme.Font(10.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page
        });

        _chkNotify = MakeCheckBox("Показывать уведомления о завершении копирования и ошибках", 38, current.NotifyOnCompletion);
        _chkMinimizeHint = MakeCheckBox("Показывать подсказку при сворачивании окна в трей", 72, current.MinimizeHint);
        _chkStartMinimized = MakeCheckBox("Запускать программу свёрнутой в трей", 106, current.StartMinimized);
        content.Controls.Add(_chkNotify);
        content.Controls.Add(_chkMinimizeHint);
        content.Controls.Add(_chkStartMinimized);

        content.Controls.Add(new Label
        {
            Location = new Point(24, 132), Size = new Size(588, 20),
            Text = "При следующем запуске окно сразу скроется, а значок останется в области уведомлений.",
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
        });

        // Карточка «Работа в трее»
        var info = new CardPanel { Location = new Point(0, 166), Size = new Size(612, 132) };
        var infoTitle = new Label
        {
            AutoSize = true, Location = new Point(16, 10), Text = "Работа в трее",
            Font = UiTheme.Font(9.75f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White
        };
        var infoBody = new Label
        {
            Location = new Point(16, 34), Size = new Size(580, 90),
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White,
            Text = "•  Кнопка закрытия окна и Alt+F4 сворачивают ShadowBackup в область уведомлений — копирование продолжается.\r\n" +
                   "•  Двойной щелчок по значку в трее или «Развернуть программу» в меню значка открывает окно.\r\n" +
                   "•  «Настройки программы» в меню значка открывает этот диалог.\r\n" +
                   "•  Полный выход — «Выход из программы»; при выполняющейся операции программа попросит подтверждение."
        };
        info.Controls.Add(infoTitle);
        info.Controls.Add(infoBody);
        content.Controls.Add(info);

        // Карточка «Служба Windows»
        var serviceCard = new CardPanel { Location = new Point(0, 308), Size = new Size(612, 208) };
        var serviceTitle = new Label
        {
            AutoSize = true, Location = new Point(16, 11), Text = "Служба Windows",
            Font = UiTheme.Font(9.75f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White
        };
        _lblServiceStatus = new Label
        {
            Location = new Point(16, 36), Size = new Size(580, 20), AutoEllipsis = true,
            Font = UiTheme.Font(9.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White
        };
        _lblServiceDetails = new Label
        {
            Location = new Point(16, 58), Size = new Size(580, 56),
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White
        };
        _btnServiceInstall = new RoundedButton(ButtonKind.Secondary, "Установить и запустить", 190, 34) { Margin = new Padding(4, 3, 4, 3), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnServiceStart = new RoundedButton(ButtonKind.Secondary, "Запустить", 104, 34) { Margin = new Padding(4, 3, 4, 3), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnServiceStop = new RoundedButton(ButtonKind.Secondary, "Остановить", 108, 34) { Margin = new Padding(4, 3, 4, 3), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnServiceRemove = new RoundedButton(ButtonKind.Danger, "Удалить службу", 130, 34) { Margin = new Padding(4, 3, 4, 3), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnServiceInstall.Click += (_, _) => InstallService();
        _btnServiceStart.Click += (_, _) => StartService();
        _btnServiceStop.Click += (_, _) => StopService();
        _btnServiceRemove.Click += (_, _) => RemoveService();
        var serviceButtons = new FlowLayoutPanel
        {
            Location = new Point(12, 116), Size = new Size(588, 40), BackColor = Color.White,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0)
        };
        serviceButtons.Controls.Add(_btnServiceInstall);
        serviceButtons.Controls.Add(_btnServiceStart);
        serviceButtons.Controls.Add(_btnServiceStop);
        serviceButtons.Controls.Add(_btnServiceRemove);
        var serviceNote = new Label
        {
            Location = new Point(16, 158), Size = new Size(580, 44),
            Font = UiTheme.Font(8.25f), ForeColor = UiTheme.TextMuted, BackColor = Color.White,
            Text = "Служба выполняется от имени системы и не требует входа пользователя. При установке службы задачи Планировщика Windows удаляются, при удалении — создаются заново. Изменения в этом разделе применяются сразу."
        };
        serviceCard.Controls.AddRange(new Control[]
        {
            serviceTitle, _lblServiceStatus, _lblServiceDetails, serviceButtons, serviceNote
        });
        content.Controls.Add(serviceCard);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Color.White, Size = new Size(660, 62) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var btnSave = new RoundedButton(ButtonKind.Primary, "Сохранить", 140, 36)
        {
            Location = new Point(660 - 24 - 140, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnCancel = new RoundedButton(ButtonKind.Secondary, "Отмена", 108, 36)
        {
            Location = new Point(660 - 24 - 140 - 10 - 108, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            DialogResult = DialogResult.Cancel
        };
        btnSave.Click += (_, _) => Save();
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);
        CancelButton = btnCancel;

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);

        RefreshServiceUi();
    }

    private static CheckBox MakeCheckBox(string text, int y, bool isChecked) => new()
    {
        AutoSize = true, Location = new Point(0, y), Text = text, Checked = isChecked,
        Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
    };

    private void RefreshServiceUi()
    {
        var status = WindowsServiceManager.GetStatus();
        const string adminNote = " Для управления службой запустите программу от имени администратора.";

        if (!status.Installed)
        {
            _lblServiceStatus.Text = "Служба не установлена";
            _lblServiceStatus.ForeColor = UiTheme.TextMuted;
            _lblServiceDetails.Text = "Автозапуск выполняют задачи Планировщика Windows. Установите службу, чтобы резервное копирование работало в фоне без входа пользователя." +
                                      (status.Error != null ? " (" + status.Error + ")" : string.Empty) +
                                      (_isAdmin ? string.Empty : adminNote);
            _btnServiceInstall.Visible = true;
            _btnServiceStart.Visible = false;
            _btnServiceStop.Visible = false;
            _btnServiceRemove.Visible = false;
        }
        else if (status.State == WindowsServiceState.Running)
        {
            _lblServiceStatus.Text = "Служба установлена и работает";
            _lblServiceStatus.ForeColor = UiTheme.Success;
            _lblServiceDetails.Text = "Автозапуск от имени системы. Служба сама перечитывает расписания заданий и выполняет копирование и очистку (проверка каждые 10 секунд)." +
                                      (_isAdmin ? string.Empty : adminNote);
            _btnServiceInstall.Visible = false;
            _btnServiceStart.Visible = false;
            _btnServiceStop.Visible = true;
            _btnServiceRemove.Visible = true;
        }
        else if (status.State == WindowsServiceState.Stopped)
        {
            _lblServiceStatus.Text = "Служба установлена, но остановлена";
            _lblServiceStatus.ForeColor = UiTheme.Warning;
            _lblServiceDetails.Text = "Автозапуск по расписанию сейчас не работает. Запустите службу или удалите её, чтобы вернуть задачи Планировщика Windows." +
                                      (_isAdmin ? string.Empty : adminNote);
            _btnServiceInstall.Visible = false;
            _btnServiceStart.Visible = true;
            _btnServiceStop.Visible = false;
            _btnServiceRemove.Visible = true;
        }
        else
        {
            _lblServiceStatus.Text = "Служба: " + StateName(status.State);
            _lblServiceStatus.ForeColor = UiTheme.Warning;
            _lblServiceDetails.Text = (status.Error ?? "Служба находится в переходном состоянии. Обновите диалог или повторите попытку через несколько секунд.") +
                                      (_isAdmin ? string.Empty : adminNote);
            _btnServiceInstall.Visible = false;
            _btnServiceStart.Visible = false;
            _btnServiceStop.Visible = true;
            _btnServiceRemove.Visible = false;
        }

        _btnServiceInstall.Enabled = _isAdmin;
        _btnServiceStart.Enabled = _isAdmin;
        _btnServiceStop.Enabled = _isAdmin;
        _btnServiceRemove.Enabled = _isAdmin;
    }

    private static string StateName(WindowsServiceState state) => state switch
    {
        WindowsServiceState.StartPending => "запускается…",
        WindowsServiceState.StopPending => "останавливается…",
        WindowsServiceState.Paused => "приостановлена",
        WindowsServiceState.PausePending => "приостанавливается…",
        WindowsServiceState.ContinuePending => "возобновляется…",
        _ => "состояние неизвестно"
    };

    private void InstallService()
    {
        if (!EnsureAdminForService()) return;
        var confirm = MessageBox.Show(this,
            "Установить службу Windows ShadowBackup?\n\n" +
            "Служба будет запускаться автоматически от имени системы и выполнять расписания без входа пользователя. " +
            "Задачи Планировщика Windows для заданий будут удалены, чтобы избежать дублирования.",
            "Служба Windows", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (confirm != DialogResult.Yes) return;

        RunServiceOperation("Установка службы…",
            () => { var ok = ServiceInstallHelper.Install(_logger, out var error); return (ok, error); },
            "Служба ShadowBackup установлена и запущена.\n\nРасписания заданий теперь обслуживает служба Windows; задачи Планировщика для них удалены.");
    }

    private void StartService()
    {
        if (!EnsureAdminForService()) return;
        RunServiceOperation("Запуск службы…",
            () => { var ok = ServiceInstallHelper.Start(_logger, out var error); return (ok, error); },
            "Служба ShadowBackup запущена. Расписания заданий снова выполняются.");
    }

    private void StopService()
    {
        if (!EnsureAdminForService()) return;
        RunServiceOperation("Остановка службы…",
            () => { var ok = ServiceInstallHelper.Stop(_logger, out var error); return (ok, error); },
            "Служба ShadowBackup остановлена. Автозапуск по расписанию приостановлен.");
    }

    private void RemoveService()
    {
        if (!EnsureAdminForService()) return;
        var confirm = MessageBox.Show(this,
            "Удалить службу ShadowBackup?\n\n" +
            "Служба будет остановлена и удалена. Расписания заданий будут переведены обратно в Планировщик Windows.",
            "Служба Windows", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes) return;

        RunServiceOperation("Удаление службы…",
            () => { var ok = ServiceInstallHelper.Uninstall(_logger, restoreTaskScheduler: true, out var error); return (ok, error); },
            "Служба ShadowBackup удалена. Расписания заданий переведены обратно в Планировщик Windows.");
    }

    private bool EnsureAdminForService()
    {
        if (_isAdmin) return true;
        MessageBox.Show(this, "Для управления службой Windows запустите программу от имени администратора.", "Служба Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private void RunServiceOperation(string busyText, Func<(bool Ok, string? Error)> operation, string successMessage)
    {
        SetServiceButtonsEnabled(false);
        var previousCursor = Cursor;
        UseWaitCursor = true;
        Cursor = Cursors.WaitCursor;
        _lblServiceStatus.Text = busyText;
        _lblServiceStatus.ForeColor = UiTheme.Accent;
        Refresh();
        bool ok;
        string? error;
        try
        {
            (ok, error) = operation();
        }
        catch (Exception ex)
        {
            ok = false;
            error = ex.Message;
        }
        finally
        {
            UseWaitCursor = false;
            Cursor = previousCursor;
        }

        RefreshServiceUi();
        if (!ok)
        {
            MessageBox.Show(this, error ?? "Операция со службой не выполнена.", "Служба Windows", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else
        {
            MessageBox.Show(this, successMessage, "Служба Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void SetServiceButtonsEnabled(bool enabled)
    {
        _btnServiceInstall.Enabled = enabled;
        _btnServiceStart.Enabled = enabled;
        _btnServiceStop.Enabled = enabled;
        _btnServiceRemove.Enabled = enabled;
    }

    private void Save()
    {
        ResultSettings = new AppSettings
        {
            NotifyOnCompletion = _chkNotify.Checked,
            MinimizeHint = _chkMinimizeHint.Checked,
            StartMinimized = _chkStartMinimized.Checked
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}
