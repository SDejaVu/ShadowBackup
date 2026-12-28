using System.Diagnostics;
using System.Text.Json;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

internal sealed class MainForm : Form
{
    private sealed class OperationOutcome<T>
    {
        public bool Success { get; init; }
        public bool Canceled { get; init; }
        public Exception? Error { get; init; }
        public T? Result { get; init; }
    }

    private readonly ConfigStore _configStore = new();
    private readonly FileLogger _logger = new();
    private readonly CatalogStore _catalogStore;
    private readonly BackupEngine _backupEngine;
    private readonly CleanupService _cleanupService;
    private readonly RestoreEngine _restoreEngine;
    private readonly TaskSchedulerService _tasks;
    private readonly bool _isAdmin;
    private readonly EventWaitHandle _showWindowEvent;
    private readonly ToolTip _tip = new();
    private readonly System.Windows.Forms.Timer _autoRefreshTimer = new() { Interval = 20000 };
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1000 };
    private readonly Stopwatch _operationWatch = new();

    private BackupConfig _config = new();
    private List<JobListEntry> _entries = new();
    private Guid? _selectedJobId;
    private bool _suppressSelection;
    private bool _modalOpen;
    private bool _busy;
    private bool _exitRequested;
    private bool _closeAfterOperation;
    private CancellationTokenSource? _cts;
    private int _activePage;
    private BackupCatalog? _currentCatalog;
    private string? _currentCatalogError;
    private string _currentRoot = string.Empty;

    // Трей
    private NotifyIcon _trayIcon = null!;
    private ContextMenuStrip _trayMenu = null!;
    private ToolStripMenuItem _trayStatusItem = null!;
    private ToolStripMenuItem _trayRestoreItem = null!;
    private ToolStripMenuItem _traySettingsItem = null!;
    private ToolStripMenuItem _trayExitItem = null!;
    private Icon? _trayIconImage;
    private RegisteredWaitHandle? _showWaitRegistration;

    // Индикатор выполнения
    private double? _currentPercent;
    private TimeSpan? _estimatedRemaining;
    private double? _smoothedEtaSeconds;
    private string _operationKind = string.Empty;
    private string _operationTitle = string.Empty;
    private bool _externalBackupActive;
    private Guid _externalJobId;
    private string _externalJobName = string.Empty;
    private int _externalStartCount;
    private DateTime? _externalStartLastUtc;
    private double? _externalSmoothedEtaSeconds;
    private string _externalEtaPhase = string.Empty;

    // Каркас
    private Panel _sidebar = null!;
    private Panel _contentHost = null!;
    private Panel _pageJobs = null!;
    private Panel _pageLogs = null!;
    private Panel _statusBar = null!;
    private SidebarButton _navJobs = null!;
    private SidebarButton _navLogs = null!;
    private SidebarButton _navSettings = null!;
    private Label _lblStateDot = null!;
    private Label _lblBackupState = null!;
    private Label _lblBackupEta = null!;
    private MiniProgressBar _miniProgress = null!;
    private Label _lblAdminStatus = null!;
    private Label _lblAdminDetail = null!;
    private RoundedButton _btnElevate = null!;

    // Строка состояния
    private Label _lblStatusPhase = null!;
    private Label _lblStatusDetail = null!;
    private Label _lblStatusPercent = null!;
    private Label _lblStatusEta = null!;
    private ProgressBar _progress = null!;
    private RoundedButton _btnCancel = null!;

    // Список заданий
    private JobListBox _jobList = null!;
    private Label _lblEmptyJobs = null!;
    private RoundedButton _btnNew = null!;

    // Детали задания
    private Label _titleLabel = null!;
    private Label _subTitleLabel = null!;
    private RoundedButton _btnEdit = null!;
    private RoundedButton _btnDelete = null!;
    private RoundedButton _btnStart = null!;
    private RoundedButton _btnCleanup = null!;
    private RoundedButton _btnRestore = null!;
    private Label _valSchedule = null!;
    private Label _valRetention = null!;
    private Label _valDestination = null!;
    private Label _valAutostart = null!;
    private Label _lblBackupsInfo = null!;
    private RoundedButton _btnBrowseBackup = null!;
    private ListView _backupsList = null!;
    private Label _lblEmptyBackups = null!;
    private CardPanel _backupsCard = null!;

    // Журнал
    private TextBox _txtLog = null!;

    public MainForm(EventWaitHandle showWindowEvent)
    {
        _showWindowEvent = showWindowEvent;
        _isAdmin = WindowsElevation.IsAdministrator();
        _catalogStore = new CatalogStore(_logger);
        _backupEngine = new BackupEngine(_logger);
        _cleanupService = new CleanupService(_logger);
        _restoreEngine = new RestoreEngine(_logger);
        _tasks = new TaskSchedulerService(logger: _logger);

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "ShadowBackup — резервное копирование";
        ClientSize = new Size(1280, 800);
        MinimumSize = new Size(1120, 700);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.Page;
        Font = UiTheme.Font(9.5f);
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi();
        _config = _configStore.Load();
        ApplyAdminUi();
        BuildTrayIcon();

        _jobList.SelectedIndexChanged += OnJobSelectionChanged;
        _autoRefreshTimer.Tick += OnAutoRefreshTick;
        _statusTimer.Tick += (_, _) => CheckExternalBackupStatus();
        _showWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showWindowEvent,
            (_, _) =>
            {
                try { BeginInvoke(new Action(RestoreMainWindow)); }
                catch { /* окно уже закрывается */ }
            },
            null, Timeout.Infinite, executeOnlyOnce: false);

        Shown += (_, _) =>
        {
            StartupDiagnostics.Write($"Главное окно показано: {Width}x{Height}, позиция {Location.X},{Location.Y}, экран {Screen.FromControl(this).Bounds.Width}x{Screen.FromControl(this).Bounds.Height}.");
            RefreshJobs(preserveSelection: false, silent: true);
            SetStatus("Готово", _entries.Count == 0
                ? "Создайте первое задание, чтобы настроить резервное копирование."
                : $"Заданий: {_entries.Count}. Выберите нужное в списке слева или запустите выбранное.");
            UpdateIdleIndicator();
            _autoRefreshTimer.Start();
            _statusTimer.Start();

            if (_config.Settings.StartMinimized)
            {
                BeginInvoke(new Action(() =>
                {
                    if (!_exitRequested) MinimizeToTray(showHint: false);
                }));
            }
        };
        FormClosing += OnFormClosing;
    }

    // ============================== Построение интерфейса ==============================

    private void BuildUi()
    {
        _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(1048, 800) };
        _sidebar = new Panel { Dock = DockStyle.Left, Width = 232, BackColor = UiTheme.Sidebar };
        BuildSidebar();

        _statusBar = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Color.White, Size = new Size(1048, 58) };
        _statusBar.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, _statusBar.Width, 0);
        };
        _lblStatusPhase = new Label
        {
            AutoSize = false, Location = new Point(24, 8), Size = new Size(900, 19), AutoEllipsis = true,
            Font = UiTheme.Font(9.25f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White, Text = "Готово"
        };
        _lblStatusDetail = new Label
        {
            AutoSize = false, Location = new Point(24, 30), Size = new Size(950, 18), AutoEllipsis = true,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = Color.White, Text = "Выберите задание или создайте новое."
        };
        _lblStatusPercent = new Label
        {
            AutoSize = false, Size = new Size(48, 24), Visible = false, TextAlign = ContentAlignment.MiddleRight,
            Font = UiTheme.Font(10.5f, FontStyle.Bold), ForeColor = UiTheme.Accent, BackColor = Color.White
        };
        _lblStatusEta = new Label
        {
            AutoSize = false, Size = new Size(150, 20), Visible = false, TextAlign = ContentAlignment.MiddleRight,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White
        };
        _progress = new ProgressBar
        {
            Style = ProgressBarStyle.Marquee, Size = new Size(200, 8), Visible = false
        };
        _btnCancel = new RoundedButton(ButtonKind.Secondary, "Отменить", 96, 34) { Visible = false };
        _btnCancel.Click += (_, _) =>
        {
            if (_cts == null || _cts.IsCancellationRequested) return;
            _btnCancel.Enabled = false;
            _lblStatusPhase.Text = "Отмена…";
            _lblStatusDetail.Text = "Завершается текущая операция…";
            _cts.Cancel();
        };
        _statusBar.Controls.AddRange(new Control[]
        {
            _lblStatusPhase, _lblStatusDetail, _progress, _lblStatusPercent, _lblStatusEta, _btnCancel
        });
        _statusBar.Resize += (_, _) => LayoutStatusBar();

        _pageJobs = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 20, 24, 20), Visible = true };
        _pageLogs = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 20, 24, 20), Visible = false };
        BuildJobsPage();
        BuildLogsPage();

        _contentHost.Controls.Add(_pageJobs);
        _contentHost.Controls.Add(_pageLogs);
        _contentHost.Controls.Add(_statusBar);
        _statusBar.BringToFront();

        Controls.Add(_contentHost);
        Controls.Add(_sidebar);
        LayoutStatusBar();
    }

    private void BuildSidebar()
    {
        _sidebar.Size = new Size(232, 800);

        try
        {
            using var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ico != null)
            {
                var brand = new PictureBox
                {
                    Location = new Point(18, 20), Size = new Size(40, 40), BackColor = UiTheme.Sidebar,
                    SizeMode = PictureBoxSizeMode.Zoom, Image = ico.ToBitmap()
                };
                _sidebar.Controls.Add(brand);
            }
        }
        catch { }

        var brandTitle = new Label
        {
            AutoSize = true, Location = new Point(66, 20), Text = "ShadowBackup",
            Font = UiTheme.Font(13.5f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        var brandSub = new Label
        {
            AutoSize = true, Location = new Point(68, 45), Text = "Windows 10 / 11",
            Font = UiTheme.Font(8.25f), ForeColor = UiTheme.SidebarMuted, BackColor = UiTheme.Sidebar
        };
        var brandLine = new Label
        {
            AutoSize = true, Location = new Point(20, 78), Text = "Резервное копирование с VSS,\r\nрасписанием и хранением версий",
            Font = UiTheme.Font(8.5f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar
        };
        _sidebar.Controls.Add(brandTitle);
        _sidebar.Controls.Add(brandSub);
        _sidebar.Controls.Add(brandLine);

        var sections = new Label
        {
            AutoSize = true, Location = new Point(26, 130), Text = "РАЗДЕЛЫ",
            Font = UiTheme.Font(7.5f, FontStyle.Bold), ForeColor = UiTheme.SidebarMuted, BackColor = UiTheme.Sidebar
        };
        _sidebar.Controls.Add(sections);

        _navJobs = new SidebarButton { Location = new Point(0, 152), Size = new Size(232, 44), Text = "Задания", Selected = true };
        _navLogs = new SidebarButton { Location = new Point(0, 198), Size = new Size(232, 44), Text = "Журнал" };
        _navSettings = new SidebarButton { Location = new Point(0, 244), Size = new Size(232, 44), Text = "Настройки" };
        _navJobs.Click += (_, _) => ShowPage(0);
        _navLogs.Click += (_, _) => ShowPage(1);
        _navSettings.Click += (_, _) => OpenSettings();
        _sidebar.Controls.Add(_navJobs);
        _sidebar.Controls.Add(_navLogs);
        _sidebar.Controls.Add(_navSettings);

        // Нижняя панель: состояние текущей операции и права доступа
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 252, BackColor = UiTheme.Sidebar };
        bottom.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(30, 41, 59));
            e.Graphics.DrawLine(pen, 20, 0, bottom.Width - 20, 0);
            e.Graphics.DrawLine(pen, 20, 92, bottom.Width - 20, 92);
        };
        var stateCaption = new Label
        {
            AutoSize = true, Location = new Point(22, 12), Text = "СОСТОЯНИЕ",
            Font = UiTheme.Font(7.5f, FontStyle.Bold), ForeColor = UiTheme.SidebarMuted, BackColor = UiTheme.Sidebar
        };
        _lblStateDot = new Label
        {
            AutoSize = false, Location = new Point(19, 30), Size = new Size(18, 22), Text = "●", TextAlign = ContentAlignment.MiddleCenter,
            Font = UiTheme.Font(11f, FontStyle.Bold), ForeColor = Color.FromArgb(100, 116, 139), BackColor = UiTheme.Sidebar
        };
        _lblBackupState = new Label
        {
            AutoSize = false, Location = new Point(40, 30), Size = new Size(174, 22), Text = "Бэкап не выполняется",
            Font = UiTheme.Font(9f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar,
            AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft
        };
        _lblBackupEta = new Label
        {
            AutoSize = false, Location = new Point(22, 53), Size = new Size(190, 18), Text = "Система готова к работе",
            Font = UiTheme.Font(8.25f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar,
            AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft
        };
        _miniProgress = new MiniProgressBar { Location = new Point(22, 75), Size = new Size(188, 8), Visible = false };

        var accessCaption = new Label
        {
            AutoSize = true, Location = new Point(22, 102), Text = "ПРАВА ДОСТУПА",
            Font = UiTheme.Font(7.5f, FontStyle.Bold), ForeColor = UiTheme.SidebarMuted, BackColor = UiTheme.Sidebar
        };
        _lblAdminStatus = new Label
        {
            AutoSize = true, Location = new Point(22, 120), Text = "", Font = UiTheme.Font(9.5f, FontStyle.Bold),
            ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        _lblAdminDetail = new Label
        {
            Location = new Point(22, 143), Size = new Size(190, 36), Font = UiTheme.Font(8.25f),
            ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar
        };
        _btnElevate = new RoundedButton(ButtonKind.Dark, "Перезапуск от администратора", 190, 34)
        {
            Location = new Point(20, 185), Font = UiTheme.Font(8f, FontStyle.Bold)
        };
        _btnElevate.Click += (_, _) => RelaunchElevated();
        var version = new Label
        {
            AutoSize = true, Location = new Point(22, 227), Text = $"Версия {StartupDiagnostics.AppVersion} · .NET 8",
            Font = UiTheme.Font(8f), ForeColor = UiTheme.SidebarMuted, BackColor = UiTheme.Sidebar
        };
        bottom.Controls.AddRange(new Control[]
        {
            stateCaption, _lblStateDot, _lblBackupState, _lblBackupEta, _miniProgress,
            accessCaption, _lblAdminStatus, _lblAdminDetail, _btnElevate, version
        });
        _sidebar.Controls.Add(bottom);
    }

    private void BuildTrayIcon()
    {
        _trayStatusItem = new ToolStripMenuItem("Бэкап не выполняется") { Enabled = false };
        _trayRestoreItem = new ToolStripMenuItem("Развернуть программу");
        _traySettingsItem = new ToolStripMenuItem("Настройки программы…");
        _trayExitItem = new ToolStripMenuItem("Выход из программы");
        _trayRestoreItem.Click += (_, _) => RestoreMainWindow();
        _traySettingsItem.Click += (_, _) => OpenSettings();
        _trayExitItem.Click += (_, _) => ExitFromTray();

        _trayMenu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
        _trayMenu.Items.Add(_trayStatusItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_trayRestoreItem);
        _trayMenu.Items.Add(_traySettingsItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_trayExitItem);

        try { _trayIconImage = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _trayIconImage = null; }
        _trayIcon = new NotifyIcon
        {
            Icon = _trayIconImage ?? SystemIcons.Application,
            Text = "ShadowBackup — бэкап не выполняется",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) RestoreMainWindow();
        };
        _trayIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) RestoreMainWindow();
        };
    }

    private void RestoreMainWindow()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(RestoreMainWindow)); } catch { }
            return;
        }
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        ShowInTaskbar = true;
        Activate();
        BringToFront();
        TopMost = true;
        TopMost = false;
    }

    private void MinimizeToTray(bool showHint)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Hide();
        if (showHint && _config.Settings.MinimizeHint && _trayIcon != null)
        {
            ShowBalloon("ShadowBackup свёрнут в трей",
                "Копирование продолжается в фоне. Двойной щелчок по значку откроет окно.", ToolTipIcon.Info);
        }
    }

    private void SetTrayTooltip(string text)
    {
        if (_trayIcon == null) return;
        var value = string.IsNullOrEmpty(text) ? "ShadowBackup" : text;
        if (value.Length > 63) value = value[..62] + "…";
        try { _trayIcon.Text = value; } catch { }
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        if (_trayIcon == null || !_trayIcon.Visible) return;
        try
        {
            if (title.Length > 63) title = title[..62] + "…";
            if (text.Length > 255) text = text[..254] + "…";
            _trayIcon.BalloonTipTitle = title;
            _trayIcon.BalloonTipText = text;
            _trayIcon.BalloonTipIcon = icon;
            _trayIcon.ShowBalloonTip(5000);
        }
        catch { }
    }

    private void UpdateIdleIndicator()
    {
        if (_externalBackupActive) return;
        _lblStateDot.ForeColor = Color.FromArgb(100, 116, 139);
        _lblBackupState.Text = "Бэкап не выполняется";
        _lblBackupEta.Text = "Система готова к работе";
        _miniProgress.Visible = false;
        _miniProgress.Value = 0;
        _trayStatusItem.Text = "Бэкап не выполняется";
        SetTrayTooltip("ShadowBackup — бэкап не выполняется");
    }

    private void UpdateRunningIndicator(double? percent, TimeSpan? eta, string phase, bool external = false, string? jobName = null)
    {
        var headline = external
            ? "Фоновый бэкап"
            : _operationKind switch
            {
                "backup" => "Бэкап выполняется",
                "restore" => "Восстановление…",
                "cleanup" => "Очистка…",
                _ => "Выполняется…"
            };

        _lblStateDot.ForeColor = Color.FromArgb(96, 165, 250);
        _lblBackupState.Text = headline;
        var etaText = FormatEta(eta, percent, running: true);
        _lblBackupEta.Text = percent.HasValue
            ? $"{percent.Value:0}% · осталось {etaText}"
            : $"{phase} · оценка…";
        _miniProgress.Visible = true;
        _miniProgress.Value = percent.HasValue ? percent.Value / 100.0 : 0.0;

        var tipBase = external && !string.IsNullOrEmpty(jobName)
            ? $"фоновый бэкап «{jobName}»"
            : headline.TrimEnd('…').ToLowerInvariant();
        var trayText = percent.HasValue
            ? $"{tipBase}: {percent.Value:0}%, осталось {FormatEtaShort(eta, percent)}"
            : $"{tipBase}: {phase}";
        _trayStatusItem.Text = trayText.Length > 90 ? trayText[..89] + "…" : trayText;
        SetTrayTooltip("ShadowBackup — " + (external && !string.IsNullOrEmpty(jobName) ? $"бэкап «{jobName}»" : headline.TrimEnd('…').ToLowerInvariant()) +
                       (percent.HasValue ? $": {percent.Value:0}%, осталось {FormatEtaShort(eta, percent)}" : $": {phase}"));
    }

    private static string FormatEta(TimeSpan? eta, double? percent, bool running)
    {
        if (!running) return string.Empty;
        if (percent.HasValue && percent.Value >= 99.5) return "завершение…";
        if (!eta.HasValue) return "оценка…";
        return FormatEtaShort(eta, percent);
    }

    private static string FormatEtaShort(TimeSpan? eta, double? percent)
    {
        if (percent.HasValue && percent.Value >= 99.5) return "завершение";
        if (!eta.HasValue) return "оценка";
        var seconds = Math.Max(1L, (long)Math.Round(eta.Value.TotalSeconds));
        if (seconds < 60) return $"~{seconds} с";
        if (seconds < 3600) return $"~{seconds / 60} мин {seconds % 60:00} с";
        return $"~{seconds / 3600} ч {(seconds % 3600) / 60:00} мин";
    }

    private void UpdateEtaFromPercent(double percent, double elapsedSeconds)
    {
        if (percent >= 99.5)
        {
            _estimatedRemaining = TimeSpan.Zero;
            return;
        }
        if (percent < 1.0)
        {
            _estimatedRemaining = null;
            return;
        }
        var raw = Math.Clamp(elapsedSeconds * (100.0 - percent) / percent, 0, 7 * 24 * 3600);
        _smoothedEtaSeconds = _smoothedEtaSeconds.HasValue ? _smoothedEtaSeconds.Value * 0.65 + raw * 0.35 : raw;
        _estimatedRemaining = TimeSpan.FromSeconds(_smoothedEtaSeconds.Value);
    }

    private void BuildJobsPage()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Vertical, FixedPanel = FixedPanel.Panel1,
            SplitterWidth = 18, BackColor = UiTheme.Page, Size = new Size(1000, 700), SplitterDistance = 310,
            Panel1MinSize = 270, Panel2MinSize = 520
        };
        split.Panel1.BackColor = UiTheme.Page;
        split.Panel2.BackColor = UiTheme.Page;
        split.Panel1.Padding = new Padding(0, 0, 2, 0);
        split.Panel2.Padding = new Padding(6, 0, 0, 0);

        // Левая колонка: заголовок + список заданий
        var listHeader = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = UiTheme.Page };
        var listTitle = new Label
        {
            AutoSize = true, Location = new Point(2, 7), Text = "Задания",
            Font = UiTheme.Font(14f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page
        };
        _btnNew = new RoundedButton(ButtonKind.Primary, "Новое задание", 146, 36)
        {
            Location = new Point(310 - 4 - 146, 2), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        _btnNew.Click += (_, _) => EditJobAsync(isNew: true);
        listHeader.Controls.Add(listTitle);
        listHeader.Resize += (_, _) => { if (_btnNew != null) _btnNew.Location = new Point(listHeader.Width - 4 - _btnNew.Width, 2); };
        listHeader.Controls.Add(_btnNew);

        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(308, 600) };
        _jobList = new JobListBox { Dock = DockStyle.Fill };
        _lblEmptyJobs = new Label
        {
            Dock = DockStyle.Fill, BackColor = UiTheme.Page, TextAlign = ContentAlignment.MiddleCenter,
            Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextMuted, Visible = false,
            Text = "Заданий пока нет.\r\n\r\nНажмите «Новое задание», чтобы настроить\r\nпервую резервную копию."
        };
        listHost.Controls.Add(_jobList);
        listHost.Controls.Add(_lblEmptyJobs);
        _lblEmptyJobs.BringToFront();

        split.Panel1.Controls.Add(listHost);
        split.Panel1.Controls.Add(listHeader);

        // Правая колонка: шапка, сведения, список копий
        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = UiTheme.Page, ColumnCount = 1, RowCount = 5, Margin = new Padding(0), Padding = new Padding(0)
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 92f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 140f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));

        right.Controls.Add(BuildDetailHeader(), 0, 0);
        right.Controls.Add(BuildInfoCard(), 0, 1);
        right.Controls.Add(BuildBackupsHeader(), 0, 2);
        right.Controls.Add(BuildBackupsCard(), 0, 3);
        right.Controls.Add(BuildHint(), 0, 4);

        split.Panel2.Controls.Add(right);
        _pageJobs.Controls.Add(split);
    }

    private Control BuildDetailHeader()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0), Padding = new Padding(0), BackColor = UiTheme.Page
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));

        var titlePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0), Padding = new Padding(0), BackColor = UiTheme.Page
        };
        titlePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 27f));
        titlePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 19f));
        _titleLabel = new Label
        {
            Dock = DockStyle.Fill, Text = "Задание не выбрано", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            Font = UiTheme.Font(15f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, Margin = new Padding(0)
        };
        _subTitleLabel = new Label
        {
            Dock = DockStyle.Fill, Text = "Создайте задание или выберите существующее слева", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page, Margin = new Padding(0)
        };
        titlePanel.Controls.Add(_titleLabel, 0, 0);
        titlePanel.Controls.Add(_subTitleLabel, 0, 1);
        layout.Controls.Add(titlePanel, 0, 0);

        var topButtons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Page, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(0)
        };
        _btnDelete = new RoundedButton(ButtonKind.Danger, "Удалить", 88, 34) { Margin = new Padding(2, 0, 0, 0), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnEdit = new RoundedButton(ButtonKind.Ghost, "Изменить", 100, 34) { Margin = new Padding(2, 0, 0, 0), Font = UiTheme.Font(9f, FontStyle.Bold) };
        _btnDelete.Click += (_, _) => DeleteSelectedJobAsync();
        _btnEdit.Click += (_, _) => EditJobAsync(isNew: false);
        topButtons.Controls.Add(_btnDelete);
        topButtons.Controls.Add(_btnEdit);
        layout.Controls.Add(topButtons, 1, 0);

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Dock = DockStyle.Fill,
            BackColor = UiTheme.Page, Margin = new Padding(0), Padding = new Padding(0, 5, 0, 0)
        };
        _btnStart = new RoundedButton(ButtonKind.Primary, "Запустить сейчас", 184, 36) { Margin = new Padding(0, 0, 8, 0) };
        _btnCleanup = new RoundedButton(ButtonKind.Secondary, "Очистить старые", 154, 36) { Margin = new Padding(0, 0, 8, 0) };
        _btnRestore = new RoundedButton(ButtonKind.Secondary, "Восстановить…", 164, 36) { Margin = new Padding(0) };
        _btnStart.Click += async (_, _) => await StartBackupAsync();
        _btnCleanup.Click += async (_, _) => await RunCleanupAsync();
        _btnRestore.Click += async (_, _) => await OpenRestoreAsync(null);
        actions.Controls.Add(_btnStart);
        actions.Controls.Add(_btnCleanup);
        actions.Controls.Add(_btnRestore);
        layout.Controls.Add(actions, 0, 1);
        layout.SetColumnSpan(actions, 2);
        return layout;
    }

    private Control BuildInfoCard()
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(16, 10, 16, 9) };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Margin = new Padding(0), Padding = new Padding(0), BackColor = Color.White
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var i = 0; i < 4; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 25f));

        _valSchedule = AddInfoRow(grid, 0, "Расписание");
        _valRetention = AddInfoRow(grid, 1, "Хранение");
        _valDestination = AddInfoRow(grid, 2, "Назначение");
        _valAutostart = AddInfoRow(grid, 3, "Автозапуск");
        card.Controls.Add(grid);
        return card;
    }

    private static Label AddInfoRow(TableLayoutPanel grid, int row, string caption)
    {
        var key = new Label
        {
            Dock = DockStyle.Fill, Text = caption, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0),
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = Color.White
        };
        var value = new Label
        {
            Dock = DockStyle.Fill, Text = "—", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = new Padding(0),
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White
        };
        grid.Controls.Add(key, 0, row);
        grid.Controls.Add(value, 1, row);
        return value;
    }

    private Control BuildBackupsHeader()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 0), BackColor = UiTheme.Page };
        var title = new Label
        {
            AutoSize = true, Location = new Point(2, 11), Text = "Резервные копии",
            Font = UiTheme.Font(11.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page
        };
        _lblBackupsInfo = new Label
        {
            AutoSize = false, Location = new Point(155, 15), Size = new Size(300, 18), AutoEllipsis = true,
            Text = "", Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _btnBrowseBackup = new RoundedButton(ButtonKind.Secondary, "Содержимое…", 138, 32)
        {
            Location = new Point(500, 5), Font = UiTheme.Font(9f, FontStyle.Bold)
        };
        _tip.SetToolTip(_btnBrowseBackup, "Открыть содержимое копии: просмотр папок и файлов, выборочное восстановление отмеченных элементов.");
        _btnBrowseBackup.Click += async (_, _) =>
        {
            var selectedSetId = _backupsList.SelectedItems.Count > 0 && _backupsList.SelectedItems[0].Tag is BackupSetInfo s ? s.Id : null;
            await OpenBackupBrowserAsync(selectedSetId);
        };
        panel.Resize += (_, _) =>
        {
            _btnBrowseBackup.Location = new Point(Math.Max(0, panel.Width - _btnBrowseBackup.Width), 5);
            _lblBackupsInfo.Width = Math.Max(40, _btnBrowseBackup.Left - 8 - 155);
        };
        panel.Controls.Add(title);
        panel.Controls.Add(_lblBackupsInfo);
        panel.Controls.Add(_btnBrowseBackup);
        return panel;
    }

    private Control BuildBackupsCard()
    {
        _backupsCard = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(8, 6, 8, 8) };
        _backupsList = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None, BackColor = Color.White,
            ForeColor = UiTheme.Text, Font = UiTheme.Font(9f), OwnerDraw = false
        };
        _backupsList.Columns.Add("Дата", 126, HorizontalAlignment.Left);
        _backupsList.Columns.Add("Тип", 124, HorizontalAlignment.Left);
        _backupsList.Columns.Add("Размер", 86, HorizontalAlignment.Left);
        _backupsList.Columns.Add("Файлов", 62, HorizontalAlignment.Left);
        _backupsList.Columns.Add("Изменения", 94, HorizontalAlignment.Left);
        _backupsList.Columns.Add("Цепочка", 140, HorizontalAlignment.Left);
        _backupsList.Resize += (_, _) => AdjustBackupColumns();
        _backupsList.SelectedIndexChanged += (_, _) => RefreshDetailButtons();
        _backupsList.DoubleClick += async (_, _) =>
        {
            if (_backupsList.SelectedItems.Count > 0 && _backupsList.SelectedItems[0].Tag is BackupSetInfo set)
                await OpenBackupBrowserAsync(set.Id);
        };
        _backupsCard.Controls.Add(_backupsList);

        _lblEmptyBackups = new Label
        {
            Dock = DockStyle.Fill, BackColor = Color.White, TextAlign = ContentAlignment.MiddleCenter,
            Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextMuted, Visible = false,
            Text = "Резервных копий пока нет.\r\n\r\nВыберите задание и нажмите «Запустить сейчас»."
        };
        _backupsCard.Controls.Add(_lblEmptyBackups);
        _lblEmptyBackups.BringToFront();
        return _backupsCard;
    }

    private static Control BuildHint() => new Label
    {
        Dock = DockStyle.Fill, Text = "Двойной щелчок по копии — просмотр содержимого и выборочное восстановление. «Восстановить…» — вся копия целиком.",
        Font = UiTheme.Font(8.25f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(2, 4, 0, 0)
    };

    private void BuildLogsPage()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = UiTheme.Page, Size = new Size(1000, 58) };
        var title = new Label
        {
            AutoSize = true, Location = new Point(0, 0), Text = "Журнал", Font = UiTheme.Font(14f, FontStyle.Bold),
            ForeColor = UiTheme.Text, BackColor = UiTheme.Page
        };
        var subtitle = new Label
        {
            AutoSize = true, Location = new Point(2, 29), Text = "Копирование, очистка, восстановление и автозапуск — последние 800 строк",
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
        };
        var btnRefresh = new RoundedButton(ButtonKind.Ghost, "Обновить", 104, 34)
        {
            Location = new Point(1000 - 104, 4), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnOpen = new RoundedButton(ButtonKind.Secondary, "Открыть папку журналов", 194, 34)
        {
            Location = new Point(1000 - 104 - 8 - 194, 4), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnRefresh.Click += (_, _) => LoadLogs();
        btnOpen.Click += (_, _) => OpenLogsFolder();
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(btnRefresh);
        header.Controls.Add(btnOpen);

        var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 10), Margin = new Padding(0, 10, 0, 0) };
        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White,
            ForeColor = UiTheme.Text, Font = new Font("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point),
            ScrollBars = ScrollBars.Vertical, WordWrap = true, TabStop = false
        };
        card.Controls.Add(_txtLog);

        _pageLogs.Controls.Add(card);
        _pageLogs.Controls.Add(header);
    }

    // ============================== Вспомогательные методы UI ==============================

    private void ApplyAdminUi()
    {
        if (_isAdmin)
        {
            _lblAdminStatus.Text = "Полный доступ";
            _lblAdminStatus.ForeColor = Color.FromArgb(134, 239, 172);
            _lblAdminDetail.Text = "Теневые копии VSS, восстановление и автозапуск доступны.";
            _btnElevate.Visible = false;
        }
        else
        {
            _lblAdminStatus.Text = "Ограниченный доступ";
            _lblAdminStatus.ForeColor = Color.FromArgb(253, 224, 71);
            _lblAdminDetail.Text = "Без прав администратора недоступны теневые копии и регистрация расписания.";
            _btnElevate.Visible = true;
        }
    }

    private void RelaunchElevated()
    {
        if (_busy) return;
        if (WindowsElevation.TryRelaunchElevated(out var error))
        {
            Application.Exit();
            return;
        }
        if (!string.IsNullOrEmpty(error) && !error.Contains("отменён", StringComparison.OrdinalIgnoreCase))
            MessageBox.Show(this, "Не удалось перезапустить программу с правами администратора:\n" + error, "ShadowBackup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ShowPage(int page)
    {
        if (_busy && page != _activePage) return;
        _activePage = page;
        _pageJobs.Visible = page == 0;
        _pageLogs.Visible = page == 1;
        _navJobs.Selected = page == 0;
        _navLogs.Selected = page == 1;
        if (page == 1) LoadLogs();
    }

    private void LoadLogs()
    {
        var text = _logger.ReadTail(800);
        _txtLog.Text = string.IsNullOrWhiteSpace(text)
            ? "Журнал пока пуст. События появятся после первого запуска задания."
            : text;
        ScrollLogsToEnd();
    }

    private void ScrollLogsToEnd()
    {
        if (!_txtLog.IsHandleCreated) return;
        // После смены текста многострочное поле пересчитывает разметку отложенно — прокручиваем в конце цикла сообщений.
        BeginInvoke(new Action(() =>
        {
            if (_txtLog.IsDisposed || !_txtLog.IsHandleCreated) return;
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.SelectionLength = 0;
            _txtLog.ScrollToCaret();
        }));
    }

    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(PathUtil.Ext(AppPaths.LogDir));
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe", Arguments = "\"" + AppPaths.LogDir + "\"", UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось открыть папку журналов:\n" + ex.Message, "Журнал", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void LayoutStatusBar()
    {
        if (_statusBar == null || _lblStatusDetail == null || _lblStatusPhase == null) return;
        var right = _statusBar.Width - 24;

        if (_btnCancel.Visible)
        {
            _btnCancel.Location = new Point(right - _btnCancel.Width, 11);
            right -= _btnCancel.Width + 10;
        }
        if (_lblStatusEta.Visible)
        {
            _lblStatusEta.Location = new Point(right - _lblStatusEta.Width, 21);
            right -= _lblStatusEta.Width + 2;
        }
        if (_lblStatusPercent.Visible)
        {
            _lblStatusPercent.Location = new Point(right - _lblStatusPercent.Width, 16);
            right -= _lblStatusPercent.Width + 6;
        }
        if (_progress.Visible)
        {
            _progress.Location = new Point(right - _progress.Width, 21);
            right -= _progress.Width + 14;
        }

        var textWidth = Math.Max(120, right - 24);
        _lblStatusPhase.Location = new Point(24, 8);
        _lblStatusPhase.Size = new Size(textWidth, 19);
        _lblStatusDetail.Location = new Point(24, 30);
        _lblStatusDetail.Size = new Size(textWidth, 18);
    }

    private void OnProgress(BackupProgress p)
    {
        _lblStatusPhase.Text = string.IsNullOrEmpty(p.Phase) ? "Выполняется…" : p.Phase;
        if (!string.IsNullOrEmpty(p.CurrentItem))
        {
            _lblStatusDetail.Text = p.TotalItems > 0
                ? $"{p.ProcessedItems} из {p.TotalItems} · {p.CurrentItem}"
                : p.CurrentItem;
        }
        else
        {
            _lblStatusDetail.Text = p.TotalItems > 0 ? $"{p.ProcessedItems} из {p.TotalItems}" : string.Empty;
        }

        double? percent = null;
        if (p.Percent.HasValue)
        {
            percent = Math.Clamp(p.Percent.Value * 100.0, 0, 100);
            _currentPercent = percent;
            UpdateEtaFromPercent(percent.Value, _operationWatch.Elapsed.TotalSeconds);
            if (_progress.Style != ProgressBarStyle.Continuous) _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = Math.Clamp((int)Math.Round(percent.Value), 0, 100);
        }
        else
        {
            _currentPercent = null;
            _estimatedRemaining = null;
            if (_progress.Style != ProgressBarStyle.Marquee) _progress.Style = ProgressBarStyle.Marquee;
        }

        _lblStatusPercent.Text = percent.HasValue ? $"{percent.Value:0}%" : string.Empty;
        _lblStatusEta.Text = percent.HasValue ? "осталось " + FormatEta(_estimatedRemaining, percent, running: true) : "оценка…";
        UpdateRunningIndicator(percent, _estimatedRemaining, string.IsNullOrEmpty(p.Phase) ? "Выполняется" : p.Phase);
    }

    private void SetStatus(string phase, string detail)
    {
        _lblStatusPhase.Text = phase;
        _lblStatusDetail.Text = detail;
    }

    private void SetBusyUi(bool busy)
    {
        _progress.Visible = busy;
        _btnCancel.Visible = busy;
        _btnCancel.Enabled = busy;
        _lblStatusPercent.Visible = busy;
        _lblStatusEta.Visible = busy;
        if (busy)
        {
            _lblStatusPhase.Text = "Подготовка…";
            _lblStatusDetail.Text = string.Empty;
            _progress.Style = ProgressBarStyle.Marquee;
            _lblStatusPercent.Text = string.Empty;
            _lblStatusEta.Text = "оценка…";
        }
        else
        {
            _lblStatusPercent.Text = string.Empty;
            _lblStatusEta.Text = string.Empty;
        }
        LayoutStatusBar();
    }

    private async Task<OperationOutcome<T>> RunBusyAsync<T>(string operationKind, string operationTitle, Func<CancellationToken, IProgress<BackupProgress>, Task<T>> operation)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        _busy = true;
        _operationKind = operationKind;
        _operationTitle = operationTitle;
        _operationWatch.Restart();
        _currentPercent = null;
        _estimatedRemaining = null;
        _smoothedEtaSeconds = null;
        SetBusyUi(true);
        UpdateRunningIndicator(null, null, "Подготовка");
        RefreshDetailButtons(); // кнопки действий недоступны, пока идёт операция
        var progress = new Progress<BackupProgress>(OnProgress);
        try
        {
            var result = await operation(cts.Token, progress);
            return new OperationOutcome<T> { Success = true, Result = result };
        }
        catch (OperationCanceledException)
        {
            SetStatus("Отменено", "Операция отменена пользователем.");
            return new OperationOutcome<T> { Canceled = true };
        }
        catch (Exception ex)
        {
            SetStatus("Ошибка", ex.Message);
            return new OperationOutcome<T> { Error = ex };
        }
        finally
        {
            _busy = false;
            _cts = null;
            SetBusyUi(false);
            RefreshJobs(preserveSelection: true, silent: true);
            if (_closeAfterOperation)
            {
                _closeAfterOperation = false;
                try { BeginInvoke(new Action(Close)); } catch { }
            }
            else
            {
                UpdateIdleIndicator();
                CheckExternalBackupStatus();
            }
        }
    }

    private void OpenSettings()
    {
        if (_modalOpen || _exitRequested) return;
        if (!Visible) RestoreMainWindow();
        _modalOpen = true;
        try
        {
            using var dialog = new SettingsForm(_config.Settings ?? new AppSettings(), _isAdmin, _logger);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.ResultSettings == null) return;
            var newConfig = CloneConfig(_config);
            newConfig.Settings = dialog.ResultSettings;
            try
            {
                _configStore.Save(newConfig);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось сохранить настройки:\n" + ex.Message, "ShadowBackup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _config = newConfig;
            _logger.Info($"Настройки программы сохранены: уведомления={(newConfig.Settings.NotifyOnCompletion ? "вкл" : "выкл")}, подсказка при сворачивании={(newConfig.Settings.MinimizeHint ? "вкл" : "выкл")}, запуск в трее={(newConfig.Settings.StartMinimized ? "вкл" : "выкл")}.");
            RefreshJobs(preserveSelection: true, silent: true);
        }
        finally
        {
            _modalOpen = false;
            // В диалоге настроек можно установить/запустить/остановить/удалить службу — обновляем список заданий.
            RefreshJobs(preserveSelection: true, silent: true);
        }
    }

    private void ExitFromTray()
    {
        if (_exitRequested) return;
        if (_busy)
        {
            const string text = "Операция ещё выполняется. Выйти из программы?\n\nТекущая операция будет отменена, а незавершённая резервная копия — удалена.";
            var answer = Visible
                ? MessageBox.Show(this, text, "Выход из ShadowBackup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                : MessageBox.Show(text, "Выход из ShadowBackup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            _exitRequested = true;
            _closeAfterOperation = true;
            if (_btnCancel.Enabled)
            {
                _btnCancel.Enabled = false;
                _lblStatusPhase.Text = "Отмена…";
                _lblStatusDetail.Text = "Завершение операции перед выходом…";
            }
            _cts?.Cancel();
            if (Visible) Hide();
            SetTrayTooltip("ShadowBackup — завершение операции перед выходом…");
            _trayStatusItem.Text = "Завершение операции перед выходом…";
            return;
        }

        _exitRequested = true;
        Close();
    }

    /// <summary>Показывает в индикаторе фоновый бэкап, запущенный Планировщиком или другим процессом.</summary>
    private void CheckExternalBackupStatus()
    {
        if (_busy || _exitRequested || IsDisposed) return;

        RunStatusSnapshot? active = null;
        BackupJob? activeJob = null;
        foreach (var entry in _entries)
        {
            try
            {
                var root = JobStorage.GetRoot(entry.Job);
                var snapshot = RunStatusFile.Read(root);
                if (snapshot == null || !string.Equals(snapshot.Operation, "backup", StringComparison.OrdinalIgnoreCase)) continue;
                if (!RunStatusFile.IsFresh(snapshot)) continue;
                if (active == null || snapshot.UpdatedUtc > active.UpdatedUtc)
                {
                    active = snapshot;
                    activeJob = entry.Job;
                }
            }
            catch
            {
                // Задание с недоступной папкой хранения пропускаем.
            }
        }

        if (active != null && activeJob != null)
        {
            if (!_externalBackupActive || _externalJobId != active.JobId)
            {
                _externalBackupActive = true;
                _externalJobId = active.JobId;
                _externalJobName = string.IsNullOrWhiteSpace(active.JobName) ? activeJob.Name : active.JobName;
                _externalSmoothedEtaSeconds = null;
                _externalEtaPhase = string.Empty;
                var matching = _entries.FirstOrDefault(e => e.Job.Id == active.JobId);
                _externalStartCount = matching?.BackupCount ?? 0;
                _externalStartLastUtc = matching?.LastBackupUtc;
            }

            double? percent = active.Percent.HasValue ? Math.Clamp(active.Percent.Value * 100.0, 0, 100) : null;
            TimeSpan? eta = null;
            if (percent.HasValue)
            {
                if (percent.Value >= 99.5)
                {
                    eta = TimeSpan.Zero;
                }
                else if (percent.Value >= 1.0)
                {
                    var elapsed = Math.Max(0, (DateTime.UtcNow - active.StartedUtc).TotalSeconds);
                    var raw = Math.Clamp(elapsed * (100.0 - percent.Value) / percent.Value, 0, 7 * 24 * 3600);
                    if (!string.Equals(_externalEtaPhase, active.Phase, StringComparison.Ordinal))
                    {
                        _externalEtaPhase = active.Phase;
                        _externalSmoothedEtaSeconds = null;
                    }
                    _externalSmoothedEtaSeconds = _externalSmoothedEtaSeconds.HasValue
                        ? _externalSmoothedEtaSeconds.Value * 0.6 + raw * 0.4
                        : raw;
                    eta = TimeSpan.FromSeconds(_externalSmoothedEtaSeconds.Value);
                }
            }

            UpdateRunningIndicator(percent, eta, string.IsNullOrEmpty(active.Phase) ? "Подготовка" : active.Phase, external: true, jobName: _externalJobName);
            UpdateExternalStatusBar(active, percent, eta);
            return;
        }

        if (_externalBackupActive)
        {
            var finishedName = _externalJobName;
            var finishedId = _externalJobId;
            var startCount = _externalStartCount;
            var startLast = _externalStartLastUtc;
            _externalBackupActive = false;
            _externalJobId = Guid.Empty;
            _externalJobName = string.Empty;
            _externalSmoothedEtaSeconds = null;
            _externalEtaPhase = string.Empty;
            HideExternalStatusBar();
            UpdateIdleIndicator();
            RefreshJobs(preserveSelection: true, silent: true);
            var updated = _entries.FirstOrDefault(e => e.Job.Id == finishedId);
            var completed = updated != null && (updated.BackupCount > startCount || (updated.LastBackupUtc.HasValue && (!startLast.HasValue || updated.LastBackupUtc.Value > startLast.Value)));
            SetStatus("Готово", completed
                ? $"Фоновый бэкап «{finishedName}» завершён: добавлен новый набор."
                : $"Фоновая операция по заданию «{finishedName}» завершена — проверьте журнал.");
            if (_config.Settings.NotifyOnCompletion)
            {
                if (completed)
                    ShowBalloon("Фоновый бэкап завершён", $"Задание «{finishedName}» выполнено. Список копий обновлён.", ToolTipIcon.Info);
                else
                    ShowBalloon("Фоновая операция завершена", $"Задание «{finishedName}»: проверьте журнал и список копий.", ToolTipIcon.Warning);
            }
            return;
        }

        UpdateIdleIndicator();
    }

    private void UpdateExternalStatusBar(RunStatusSnapshot snapshot, double? percent, TimeSpan? eta)
    {
        _btnCancel.Visible = false;
        _progress.Visible = true;
        _lblStatusPercent.Visible = true;
        _lblStatusEta.Visible = true;
        _lblStatusPhase.Text = "Фоновый бэкап · " + (string.IsNullOrEmpty(snapshot.Phase) ? "выполняется" : snapshot.Phase);

        var parts = new List<string>();
        if (snapshot.TotalItems > 0)
            parts.Add($"{snapshot.ProcessedItems} из {snapshot.TotalItems}");
        else if (snapshot.TotalBytes > 0)
            parts.Add($"{FileSystemUtil.FormatBytes(snapshot.ProcessedBytes)} из {FileSystemUtil.FormatBytes(snapshot.TotalBytes)}");
        if (!string.IsNullOrEmpty(snapshot.CurrentItem)) parts.Add(snapshot.CurrentItem);
        _lblStatusDetail.Text = string.Join(" · ", parts);

        if (percent.HasValue)
        {
            if (_progress.Style != ProgressBarStyle.Continuous) _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = Math.Clamp((int)Math.Round(percent.Value), 0, 100);
            _lblStatusPercent.Text = $"{percent.Value:0}%";
            _lblStatusEta.Text = "осталось " + FormatEta(eta, percent, running: true);
        }
        else
        {
            if (_progress.Style != ProgressBarStyle.Marquee) _progress.Style = ProgressBarStyle.Marquee;
            _lblStatusPercent.Text = string.Empty;
            _lblStatusEta.Text = "оценка…";
        }
        LayoutStatusBar();
    }

    private void HideExternalStatusBar()
    {
        _progress.Visible = false;
        _lblStatusPercent.Visible = false;
        _lblStatusEta.Visible = false;
        _lblStatusPercent.Text = string.Empty;
        _lblStatusEta.Text = string.Empty;
        LayoutStatusBar();
    }

    // ============================== Данные и обновление списка ==============================

    private JobListEntry? SelectedEntry => _entries.FirstOrDefault(e => e.Job.Id == _selectedJobId);

    private BackupJob? FindJob(Guid id) => _config.Jobs.FirstOrDefault(j => j.Id == id);

    private void OnAutoRefreshTick(object? sender, EventArgs e)
    {
        if (_busy || _modalOpen || !Visible || WindowState == FormWindowState.Minimized) return;
        if (_activePage != 0) return;
        if (AnyModalDialogOpen()) return;
        RefreshJobs(preserveSelection: true, silent: true);
    }

    private bool AnyModalDialogOpen()
    {
        foreach (Form form in Application.OpenForms)
        {
            if (!ReferenceEquals(form, this) && form.Visible) return true;
        }
        return false;
    }

    private void RefreshJobs(bool preserveSelection, bool silent)
    {
        var previousId = preserveSelection ? _selectedJobId : null;
        var entries = new List<JobListEntry>();
        var serviceStatus = WindowsServiceManager.GetStatus();
        var serviceInstalled = serviceStatus.Installed;
        var serviceRunning = serviceInstalled && serviceStatus.State == WindowsServiceState.Running;

        foreach (var job in _config.Jobs)
        {
            BackupCatalog? catalog = null;
            string? catalogError = null;
            var root = string.Empty;
            try
            {
                root = JobStorage.GetRoot(job);
                catalog = _catalogStore.Load(root);
            }
            catch (Exception ex)
            {
                catalogError = ex.Message;
                if (!silent) _logger.Warn($"Задание «{job.Name}»: не удалось прочитать каталог копий — {ex.Message}");
            }

            DateTime? last = null;
            var count = 0;
            if (catalog != null && catalog.Sets.Count > 0)
            {
                var ordered = ChainHelper.OrderAscending(catalog.Sets);
                last = ordered[^1].CreatedUtc;
                count = ordered.Count;
            }

            var backupReg = !serviceInstalled && job.Enabled && job.Schedule.Enabled && _tasks.IsRegistered(TaskSchedulerService.BackupTaskName(job.Id));
            var cleanupReg = !serviceInstalled && job.Enabled && job.CleanupSchedule.Enabled && _tasks.IsRegistered(TaskSchedulerService.CleanupTaskName(job.Id));
            var nextBackup = job.Enabled && job.Schedule.Enabled ? ScheduleCalculator.GetNextOccurrence(job.Schedule, DateTime.Now) : null;
            var nextCleanup = job.Enabled && job.CleanupSchedule.Enabled ? ScheduleCalculator.GetNextOccurrence(job.CleanupSchedule, DateTime.Now) : null;

            entries.Add(new JobListEntry
            {
                Job = job,
                NextBackup = nextBackup,
                NextCleanup = nextCleanup,
                BackupTaskRegistered = backupReg,
                CleanupTaskRegistered = cleanupReg,
                ServiceInstalled = serviceInstalled,
                ServiceRunning = serviceRunning,
                LastBackupUtc = last,
                BackupCount = count,
                CatalogError = catalogError
            });
        }

        _entries = entries;
        _suppressSelection = true;
        try
        {
            _jobList.BeginUpdate();
            _jobList.Items.Clear();
            foreach (var entry in entries) _jobList.Items.Add(entry);
            _jobList.EndUpdate();

            var selectIndex = -1;
            if (previousId.HasValue) selectIndex = entries.FindIndex(e => e.Job.Id == previousId.Value);
            if (selectIndex < 0 && entries.Count > 0) selectIndex = 0;
            if (selectIndex >= 0)
            {
                _jobList.SelectedIndex = selectIndex;
                _selectedJobId = entries[selectIndex].Job.Id;
            }
            else
            {
                _jobList.ClearSelected();
                _selectedJobId = null;
            }
        }
        finally
        {
            _suppressSelection = false;
        }

        _lblEmptyJobs.Visible = entries.Count == 0;
        if (_lblEmptyJobs.Visible) _lblEmptyJobs.BringToFront();
        UpdateDetail();
    }

    private void OnJobSelectionChanged(object? sender, EventArgs e)
    {
        if (_suppressSelection) return;
        if (_jobList.SelectedItem is JobListEntry entry)
        {
            if (_selectedJobId == entry.Job.Id) return;
            _selectedJobId = entry.Job.Id;
            UpdateDetail();
        }
    }

    private void UpdateDetail()
    {
        var entry = SelectedEntry;
        if (entry == null)
        {
            _currentCatalog = null;
            _currentCatalogError = null;
            _currentRoot = string.Empty;
            _titleLabel.Text = _entries.Count == 0 ? "Создайте первое задание" : "Задание не выбрано";
            _subTitleLabel.Text = _entries.Count == 0
                ? "Укажите источники, папку назначения и расписание"
                : "Выберите задание в списке слева";
            _valSchedule.Text = "—";
            _valRetention.Text = "—";
            _valDestination.Text = "—";
            _valAutostart.Text = "—";
            _valAutostart.ForeColor = UiTheme.TextSecondary;
            SetTip(_valSchedule, null);
            SetTip(_valRetention, null);
            SetTip(_valDestination, null);
            SetTip(_valAutostart, null);
            _lblBackupsInfo.Text = string.Empty;
            _backupsList.Items.Clear();
            _backupsList.Visible = false;
            _lblEmptyBackups.Text = _entries.Count == 0
                ? "Резервных копий пока нет.\r\n\r\nСоздайте задание, чтобы начать резервное копирование."
                : "Резервных копий пока нет.\r\n\r\nВыберите задание и нажмите «Запустить сейчас».";
            _lblEmptyBackups.Visible = true;
            _lblEmptyBackups.BringToFront();
            RefreshDetailButtons();
            return;
        }

        var job = entry.Job;
        _titleLabel.Text = job.Name;
        var vssText = job.UseVss ? "VSS" : "без VSS";
        var disabledText = job.Enabled ? string.Empty : " · задание отключено";
        _subTitleLabel.Text = $"{UiText.TypeName(job.Type)} · {job.Sources.Count} {UiText.SourcesWord(job.Sources.Count)} · {vssText}{disabledText}";

        // Сведения
        if (!job.Enabled)
        {
            _valSchedule.Text = "Задание отключено";
        }
        else if (!job.Schedule.Enabled)
        {
            _valSchedule.Text = "Расписание отключено · только ручной запуск";
        }
        else
        {
            var next = entry.NextBackup.HasValue ? $" · следующий: {UiText.FormatRunRelative(entry.NextBackup.Value)}" : string.Empty;
            _valSchedule.Text = UiText.ScheduleSummary(job.Schedule) + next;
        }
        _valRetention.Text = UiText.RetentionSummary(job.Retention) + " · очистка: " +
                             (job.CleanupSchedule.Enabled ? UiText.ScheduleSummary(job.CleanupSchedule).ToLowerInvariant() : "вручную");

        try { _currentRoot = JobStorage.GetRoot(job); }
        catch (Exception ex) { _currentRoot = string.Empty; _currentCatalogError = ex.Message; }
        _valDestination.Text = string.IsNullOrEmpty(_currentRoot) ? "—" : _currentRoot;

        string autostartTip;
        if (!job.Enabled)
        {
            _valAutostart.Text = "Отключено — автозапуск не выполняется";
            _valAutostart.ForeColor = UiTheme.TextMuted;
            autostartTip = "Задание отключено: служба и Планировщик Windows его не запускают.";
        }
        else if (entry.ServiceInstalled)
        {
            _valAutostart.Text = entry.ServiceRunning
                ? "Служба ShadowBackup работает — копирование и очистка по расписанию"
                : "Служба ShadowBackup остановлена — автозапуск не работает";
            _valAutostart.ForeColor = entry.ServiceRunning ? UiTheme.Success : UiTheme.Warning;
            autostartTip = "Расписанием управляет служба Windows от имени системы. Установка, запуск, остановка и удаление службы — в разделе «Настройки».";
        }
        else
        {
            var backupText = !job.Schedule.Enabled ? "выключено" : entry.BackupTaskRegistered ? "запланировано" : "не зарегистрировано";
            var cleanupText = !job.CleanupSchedule.Enabled ? "выключена" : entry.CleanupTaskRegistered ? "запланирована" : "не зарегистрирована";
            _valAutostart.Text = $"Копирование: {backupText} · Очистка: {cleanupText}";
            var needBackup = job.Schedule.Enabled;
            var needCleanup = job.CleanupSchedule.Enabled;
            var allOk = (!needBackup || entry.BackupTaskRegistered) && (!needCleanup || entry.CleanupTaskRegistered);
            _valAutostart.ForeColor = allOk ? UiTheme.Success : UiTheme.Warning;
            autostartTip = _isAdmin
                ? "Задачи создаются в Планировщике Windows и выполняются от имени системы. В разделе «Настройки» можно включить режим службы Windows."
                : "Для регистрации автозапуска перезапустите программу от имени администратора.";
        }

        SetTip(_valSchedule, _valSchedule.Text);
        SetTip(_valRetention, _valRetention.Text + ". " + UiText.RetentionSentences(job.Retention));
        SetTip(_valDestination, _currentRoot);
        SetTip(_valAutostart, autostartTip);

        // Каталог копий
        _currentCatalog = null;
        _currentCatalogError = null;
        if (!string.IsNullOrEmpty(_currentRoot))
        {
            try
            {
                _currentCatalog = _catalogStore.Load(_currentRoot);
            }
            catch (Exception ex)
            {
                _currentCatalogError = ex.Message;
            }
        }
        else if (entry.CatalogError != null)
        {
            _currentCatalogError = entry.CatalogError;
        }

        _backupsList.BeginUpdate();
        _backupsList.Items.Clear();
        if (_currentCatalogError != null)
        {
            _lblBackupsInfo.Text = string.Empty;
            _lblEmptyBackups.Text = "Не удалось прочитать каталог резервных копий:\r\n" + _currentCatalogError;
            _lblEmptyBackups.Visible = true;
            _backupsList.Visible = false;
            _lblEmptyBackups.BringToFront();
        }
        else if (_currentCatalog == null || _currentCatalog.Sets.Count == 0)
        {
            _lblBackupsInfo.Text = "пока нет";
            _lblEmptyBackups.Text = "Резервных копий пока нет.\r\n\r\nНажмите «Запустить сейчас», чтобы создать первую.";
            _lblEmptyBackups.Visible = true;
            _backupsList.Visible = false;
            _lblEmptyBackups.BringToFront();
        }
        else
        {
            var ordered = ChainHelper.OrderAscending(_currentCatalog.Sets).AsEnumerable().Reverse().ToList();
            var byId = _currentCatalog.Sets.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var set in ordered)
            {
                var item = new ListViewItem(UiText.FormatDateTime(set.CreatedUtc)) { Tag = set };
                item.SubItems.Add(UiText.TypeName(set.Type));
                item.SubItems.Add(FileSystemUtil.FormatBytes(set.StoredBytes));
                item.SubItems.Add(set.TotalFiles.ToString("N0", UiText.Ru));
                item.SubItems.Add(UiText.DeltaText(set));
                item.SubItems.Add(UiText.ChainText(set, byId));
                _backupsList.Items.Add(item);
            }
            _lblBackupsInfo.Text = $"{ordered.Count} {UiText.SetsWord(ordered.Count)} · последняя {UiText.FormatDateTime(ordered[0].CreatedUtc)}";
            _lblEmptyBackups.Visible = false;
            _backupsList.Visible = true;
            AdjustBackupColumns();
        }
        _backupsList.EndUpdate();
        RefreshDetailButtons();
    }

    private void AdjustBackupColumns()
    {
        if (_backupsList == null || _backupsList.Columns.Count < 6) return;
        var fixedWidth = 0;
        for (var i = 0; i < 5; i++) fixedWidth += _backupsList.Columns[i].Width;
        var available = _backupsList.ClientSize.Width - fixedWidth - 22;
        _backupsList.Columns[5].Width = Math.Max(72, available);
    }

    private void RefreshDetailButtons()
    {
        var hasJob = SelectedEntry != null && !_busy;
        _btnEdit.Enabled = hasJob;
        _btnDelete.Enabled = hasJob;
        _btnStart.Enabled = hasJob;
        _btnCleanup.Enabled = hasJob;
        var canRestore = hasJob && _currentCatalog != null && _currentCatalog.Sets.Count > 0 && _currentCatalogError == null;
        _btnRestore.Enabled = canRestore;
        _btnBrowseBackup.Enabled = canRestore;
        _btnNew.Enabled = !_busy;
    }

    private void SetTip(Control control, string? text) => _tip.SetToolTip(control, text ?? string.Empty);

    // ============================== Действия с заданиями ==============================

    private static BackupConfig CloneConfig(BackupConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonDefaults.Config);
        return JsonSerializer.Deserialize<BackupConfig>(json, JsonDefaults.Config) ?? new BackupConfig();
    }

    private void EditJobAsync(bool isNew)
    {
        if (_busy || _modalOpen) return;
        BackupJob draft;
        if (isNew)
        {
            draft = Defaults.CreateJob();
        }
        else
        {
            var current = SelectedEntry?.Job;
            if (current == null) return;
            draft = current;
        }

        _modalOpen = true;
        JobEditorForm dialog;
        try
        {
            dialog = new JobEditorForm(draft, isNew, _isAdmin);
        }
        finally
        {
            _modalOpen = false;
        }

        _modalOpen = true;
        try
        {
            using (dialog)
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.ResultJob == null) return;
            }
        }
        finally
        {
            _modalOpen = false;
        }

        var updated = dialog.ResultJob;
        if (updated == null) return;

        var newConfig = CloneConfig(_config);
        if (isNew)
        {
            newConfig.Jobs.Add(updated);
        }
        else
        {
            var index = newConfig.Jobs.FindIndex(j => j.Id == updated.Id);
            if (index < 0)
            {
                MessageBox.Show(this, "Задание не найдено в настройках. Возможно, оно было удалено.", "ShadowBackup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            newConfig.Jobs[index] = updated;
        }

        try
        {
            _configStore.Save(newConfig);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось сохранить настройки:\n" + ex.Message, "ShadowBackup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _config = newConfig;
        _selectedJobId = updated.Id;
        _logger.Info($"{(isNew ? "Создано" : "Изменено")} задание «{updated.Name}» ({UiText.TypeName(updated.Type)}).");

        var syncErrors = new List<string>();
        var serviceStatus = WindowsServiceManager.GetStatus();
        if (_isAdmin)
        {
            if (serviceStatus.Installed)
            {
                // Расписание ведёт служба (она перечитывает конфигурацию сама). Удаляем возможные старые задачи Планировщика.
                syncErrors.AddRange(_tasks.RemoveAllTasks(updated.Id).Errors);
            }
            else
            {
                var sync = _tasks.Apply(updated);
                syncErrors.AddRange(sync.Errors);
            }
        }
        else if (!serviceStatus.Installed)
        {
            var expected = (updated.Enabled && updated.Schedule.Enabled) || (updated.Enabled && updated.CleanupSchedule.Enabled);
            if (expected)
            {
                syncErrors.Add("Требуются права администратора: перезапустите программу, чтобы зарегистрировать расписание.");
            }
        }

        RefreshJobs(preserveSelection: true, silent: true);
        if (syncErrors.Count > 0)
        {
            MessageBox.Show(this,
                "Настройки задания сохранены, но автозапуск в Планировщике Windows не обновлён:\n\n• " + string.Join("\n• ", syncErrors),
                "Автозапуск", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DeleteSelectedJobAsync()
    {
        if (_busy || _modalOpen) return;
        var entry = SelectedEntry;
        if (entry == null) return;
        var job = entry.Job;
        var answer = MessageBox.Show(this,
            $"Удалить задание «{job.Name}»?\n\n" +
            "Задачи расписания будут удалены из Планировщика Windows. Сами резервные копии в папке назначения останутся на диске — при необходимости удалите их вручную.\n\nПродолжить?",
            "Удаление задания", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        var oldIndex = _config.Jobs.FindIndex(j => j.Id == job.Id);
        var newConfig = CloneConfig(_config);
        newConfig.Jobs.RemoveAll(j => j.Id == job.Id);
        try
        {
            _configStore.Save(newConfig);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось сохранить настройки:\n" + ex.Message, "ShadowBackup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _config = newConfig;
        _selectedJobId = newConfig.Jobs.Count == 0
            ? null
            : newConfig.Jobs[Math.Clamp(oldIndex, 0, newConfig.Jobs.Count - 1)].Id;
        _logger.Info($"Удалено задание «{job.Name}» (резервные копии на диске сохранены).");

        var syncErrors = new List<string>();
        if (_isAdmin)
        {
            syncErrors.AddRange(_tasks.RemoveAllTasks(job.Id).Errors);
        }
        else
        {
            if (_tasks.IsRegistered(TaskSchedulerService.BackupTaskName(job.Id)) || _tasks.IsRegistered(TaskSchedulerService.CleanupTaskName(job.Id)))
                syncErrors.Add("Задачи расписания не удалены: требуются права администратора.");
        }

        RefreshJobs(preserveSelection: true, silent: true);
        if (syncErrors.Count > 0)
        {
            MessageBox.Show(this,
                "Задание удалено из программы, но не все задачи расписания удалены:\n\n• " + string.Join("\n• ", syncErrors),
                "Автозапуск", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task StartBackupAsync()
    {
        if (_busy || _modalOpen) return;
        var entry = SelectedEntry;
        if (entry == null) return;
        var job = entry.Job;

        var outcome = await RunBusyAsync("backup", job.Name, (ct, progress) =>
        {
            progress.Report(new BackupProgress { Phase = "Подготовка", Percent = null });
            return _backupEngine.RunAsync(job, progress, ct);
        });
        if (_exitRequested) return;

        if (outcome.Success && outcome.Result != null)
        {
            var r = outcome.Result;
            var autoFull = r.Set.Type == BackupType.Full && r.PlannedType != BackupType.Full;
            var autoNote = autoFull
                ? $"\nЗапланирован {UiText.TypeName(r.PlannedType).ToLowerInvariant()}, но создан полный (первый запуск, истёк срок полного или база недоступна)."
                : string.Empty;
            SetStatus("Готово", $"Бэкап «{job.Name}» создан за {r.Duration.TotalSeconds:0.0} с: {UiText.TypeName(r.Set.Type).ToLowerInvariant()}, {FileSystemUtil.FormatBytes(r.Set.StoredBytes)}.");
            _logger.Info($"Ручной запуск задания «{job.Name}» завершён.");
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Бэкап завершён", $"Задание «{job.Name}»: {UiText.TypeName(r.Set.Type).ToLowerInvariant()}, {FileSystemUtil.FormatBytes(r.Set.StoredBytes)}. Длительность {r.Duration.TotalSeconds:0.0} с.", ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(this,
                    $"Резервная копия создана.{autoNote}\n\n" +
                    $"Тип: {UiText.TypeName(r.Set.Type)}\n" +
                    $"Дата: {UiText.FormatDateTimeFull(r.Set.CreatedUtc)}\n" +
                    $"Скопировано: {FileSystemUtil.FormatBytes(r.Set.StoredBytes)} · файлов в снимке: {r.Set.TotalFiles:N0}\n" +
                    $"Добавлено: {r.Set.FilesAdded} · изменено: {r.Set.FilesModified} · удалено: {r.Set.FilesDeleted}\n" +
                    $"Теневая копия (VSS): {(r.UsedShadowCopy ? "использована" : "не использована")}\n" +
                    $"Длительность: {r.Duration.TotalSeconds:0.0} с",
                    "Копирование завершено", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        else if (outcome.Error != null)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Ошибка копирования", $"Задание «{job.Name}»: {outcome.Error.Message}", ToolTipIcon.Error);
            }
            else
            {
                MessageBox.Show(this, "Не удалось создать резервную копию:\n\n" + outcome.Error.Message, "Ошибка копирования", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private async Task RunCleanupAsync()
    {
        if (_busy || _modalOpen) return;
        var entry = SelectedEntry;
        if (entry == null) return;
        var job = entry.Job;

        var outcome = await RunBusyAsync("cleanup", job.Name, (ct, progress) =>
        {
            progress.Report(new BackupProgress { Phase = "Очистка старых резервных копий", Percent = null });
            return Task.Run(() => _cleanupService.Run(job), ct);
        });
        if (_exitRequested) return;

        if (outcome.Success && outcome.Result != null)
        {
            var r = outcome.Result;
            SetStatus("Готово", r.DeletedCount == 0
                ? $"Очистка «{job.Name}»: удалять нечего, сохранено {r.RemainingCount}."
                : $"Очистка «{job.Name}»: удалено {r.DeletedCount}, освобождено {FileSystemUtil.FormatBytes(r.FreedBytes)}.");
            var failNote = r.FailedCount > 0 ? $"\nНе удалось удалить: {r.FailedCount} (подробности в журнале)." : string.Empty;
            var text = r.TotalBefore == 0
                ? "Резервных копий для очистки пока нет."
                : $"Очистка завершена.\n\nВсего наборов до очистки: {r.TotalBefore}\nУдалено: {r.DeletedCount}\nСохранено: {r.KeptCount}\nОсталось в каталоге: {r.RemainingCount}\nОсвобождено: {FileSystemUtil.FormatBytes(r.FreedBytes)}{failNote}";
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Очистка завершена", $"Задание «{job.Name}»: удалено {r.DeletedCount}, освобождено {FileSystemUtil.FormatBytes(r.FreedBytes)}.", r.FailedCount > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(this, text, "Очистка старых копий", MessageBoxButtons.OK, r.FailedCount > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
        }
        else if (outcome.Error != null)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Ошибка очистки", $"Задание «{job.Name}»: {outcome.Error.Message}", ToolTipIcon.Error);
            }
            else
            {
                MessageBox.Show(this, "Не удалось выполнить очистку:\n\n" + outcome.Error.Message, "Ошибка очистки", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private async Task OpenRestoreAsync(string? preselectSetId)
    {
        if (_busy || _modalOpen) return;
        var entry = SelectedEntry;
        if (entry == null) return;
        var job = entry.Job;
        if (_currentCatalog == null || _currentCatalog.Sets.Count == 0)
        {
            MessageBox.Show(this, "У этого задания пока нет резервных копий для восстановления.", "Восстановление", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        RestoreForm dialog;
        _modalOpen = true;
        try
        {
            dialog = new RestoreForm(job, _currentCatalog, _currentRoot, preselectSetId);
        }
        finally
        {
            _modalOpen = false;
        }

        RestoreOptions? options;
        _modalOpen = true;
        try
        {
            using (dialog)
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                options = dialog.ResultOptions;
            }
        }
        finally
        {
            _modalOpen = false;
        }
        if (options == null) return;

        var selectedSet = preselectSetId ?? (_backupsList.SelectedItems.Count > 0 && _backupsList.SelectedItems[0].Tag is BackupSetInfo s ? s.Id : _currentCatalog.Sets.OrderByDescending(x => x.CreatedUtc).First().Id);
        var setInfo = _currentCatalog.Sets.FirstOrDefault(x => x.Id == selectedSet);
        if (setInfo == null) return;

        if (options.Mode == RestoreMode.OriginalLocations)
        {
            var answer = MessageBox.Show(this,
                $"Восстановить копию от {UiText.FormatDateTime(setInfo.CreatedUtc)} в исходные папки?\n\n" +
                "Существующие файлы с теми же именами будут перезаписаны. Файлы, созданные после выбранной копии, останутся на месте. Это действие нельзя отменить.",
                "Восстановление в исходные папки", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }

        var outcome = await RunBusyAsync("restore", job.Name, (ct, progress) =>
        {
            progress.Report(new BackupProgress { Phase = "Подготовка к восстановлению", Percent = null });
            return _restoreEngine.RestoreAsync(job, selectedSet, options, progress, ct);
        });
        if (_exitRequested) return;

        if (outcome.Success && outcome.Result != null)
        {
            var r = outcome.Result;
            SetStatus("Готово", $"Восстановлено файлов: {r.FilesRestored}, папок: {r.DirectoriesRestored}; цель: {UiText.ShortenPath(r.TargetSummary, 80)}.");
            var targetText = options.Mode == RestoreMode.AlternateFolder ? r.TargetSummary : "исходные папки";
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Восстановление завершено", $"Восстановлено файлов: {r.FilesRestored:N0}, папок: {r.DirectoriesRestored:N0}.", ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(this,
                    $"Восстановление завершено.\n\n" +
                    $"Восстановлено файлов: {r.FilesRestored:N0}\n" +
                    $"Папок обработано: {r.DirectoriesRestored:N0}\n" +
                    $"Объём: {FileSystemUtil.FormatBytes(r.BytesRestored)}\n" +
                    $"Наборов в цепочке: {r.ChainLength}\n" +
                    $"Куда: {targetText}\n\n" +
                    "Файлы, отсутствующие в копии, в целевой папке не удалялись — восстановление только перезаписывает и добавляет данные.",
                    "Восстановление завершено", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        else if (outcome.Error != null)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Ошибка восстановления", $"Задание «{job.Name}»: {outcome.Error.Message}", ToolTipIcon.Error);
            }
            else
            {
                MessageBox.Show(this,
                    "Восстановление не выполнено:\n\n" + outcome.Error.Message +
                    (outcome.Error.Message.Contains("контрольная сумма", StringComparison.OrdinalIgnoreCase) || outcome.Error.Message.Contains("поврежд", StringComparison.OrdinalIgnoreCase)
                        ? "\n\nУже восстановленные файлы могли остаться в целевой папке."
                        : string.Empty),
                    "Ошибка восстановления", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private async Task OpenBackupBrowserAsync(string? preselectSetId)
    {
        if (_busy || _modalOpen) return;
        var entry = SelectedEntry;
        if (entry == null) return;
        var job = entry.Job;
        if (_currentCatalog == null || _currentCatalog.Sets.Count == 0 || _currentCatalogError != null)
        {
            MessageBox.Show(this, "У этого задания пока нет доступных резервных копий для просмотра.", "Содержимое копии", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var setId = preselectSetId;
        if (setId == null && _backupsList.SelectedItems.Count > 0 && _backupsList.SelectedItems[0].Tag is BackupSetInfo selectedSet)
            setId = selectedSet.Id;
        var setInfo = _currentCatalog.Sets.FirstOrDefault(s => string.Equals(s.Id, setId, StringComparison.OrdinalIgnoreCase))
                      ?? _currentCatalog.Sets.OrderByDescending(s => s.CreatedUtc).First();

        BackupContentListing listing;
        try
        {
            Cursor = Cursors.WaitCursor;
            SetStatus("Подготовка каталога копии…", $"Чтение содержимого набора от {UiText.FormatDateTime(setInfo.CreatedUtc)}…");
            listing = await Task.Run(() => _restoreEngine.GetContents(job, setInfo.Id));
        }
        catch (JobBusyException)
        {
            SetStatus("Занято", "Задание уже выполняется.");
            if (!_exitRequested)
                MessageBox.Show(this, "Сейчас по заданию выполняется операция. Дождитесь её завершения и откройте содержимое копии снова.", "Содержимое копии", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        catch (Exception ex)
        {
            SetStatus("Ошибка", ex.Message);
            if (!_exitRequested)
                MessageBox.Show(this, "Не удалось открыть содержимое резервной копии:\n\n" + ex.Message, "Содержимое копии", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
        if (_exitRequested) return;

        SetStatus("Готово", $"Содержимое копии от {UiText.FormatDateTime(setInfo.CreatedUtc)} загружено: {listing.TotalFiles:N0} {UiText.FilesWord(listing.TotalFiles)}, {listing.TotalDirectories:N0} {UiText.Plural(listing.TotalDirectories, "папка", "папки", "папок")}.");

        SelectiveRestoreRequest? request;
        _modalOpen = true;
        try
        {
            using var dialog = new BackupBrowserForm(job, listing);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            request = dialog.ResultRequest;
        }
        finally
        {
            _modalOpen = false;
        }
        if (request == null) return;

        var selectedSummary = $"{request.SelectedFiles} {UiText.FilesWord(request.SelectedFiles)}, {request.SelectedDirectories} {UiText.Plural(request.SelectedDirectories, "папка", "папки", "папок")}";
        if (request.Options.Mode == RestoreMode.OriginalLocations)
        {
            var answer = MessageBox.Show(this,
                $"Восстановить выбранные элементы ({selectedSummary}) в исходные папки?\n\n" +
                "Существующие файлы с теми же именами будут перезаписаны. Остальные файлы и папки не затрагиваются. Это действие нельзя отменить.",
                "Выборочное восстановление", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }

        _logger.Info($"Задание «{job.Name}»: запущено выборочное восстановление набора {request.SetId} ({selectedSummary}, {FileSystemUtil.FormatBytes(request.SelectedBytes)}).");
        var outcome = await RunBusyAsync("restore", job.Name, (ct, progress) =>
        {
            progress.Report(new BackupProgress { Phase = "Подготовка к восстановлению", Percent = null });
            return _restoreEngine.RestoreAsync(job, request.SetId, request.Options, progress, ct);
        });
        if (_exitRequested) return;

        if (outcome.Success && outcome.Result != null)
        {
            var r = outcome.Result;
            var targetText = request.Options.Mode == RestoreMode.AlternateFolder ? r.TargetSummary : "исходные папки";
            SetStatus("Готово", $"Выборочно восстановлено: файлов {r.FilesRestored:N0}, папок {r.DirectoriesRestored:N0}; цель: {UiText.ShortenPath(targetText, 80)}.");
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Выборочное восстановление завершено", $"Файлов: {r.FilesRestored:N0}, папок: {r.DirectoriesRestored:N0}.", ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(this,
                    $"Выборочное восстановление завершено.\n\n" +
                    $"Отмечено при выборе: {selectedSummary}\n" +
                    $"Восстановлено файлов: {r.FilesRestored:N0}\n" +
                    $"Папок обработано: {r.DirectoriesRestored:N0}\n" +
                    $"Объём: {FileSystemUtil.FormatBytes(r.BytesRestored)}\n" +
                    $"Наборов в цепочке: {r.ChainLength}\n" +
                    $"Куда: {targetText}\n\n" +
                    "Остальные файлы и папки не затрагивались.",
                    "Выборочное восстановление завершено", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        else if (outcome.Error != null)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                if (_config.Settings.NotifyOnCompletion)
                    ShowBalloon("Ошибка выборочного восстановления", $"Задание «{job.Name}»: {outcome.Error.Message}", ToolTipIcon.Error);
            }
            else
            {
                MessageBox.Show(this,
                    "Выборочное восстановление не выполнено:\n\n" + outcome.Error.Message +
                    (outcome.Error.Message.Contains("контрольная сумма", StringComparison.OrdinalIgnoreCase) || outcome.Error.Message.Contains("поврежд", StringComparison.OrdinalIgnoreCase)
                        ? "\n\nУже восстановленные файлы могли остаться в целевой папке."
                        : string.Empty),
                    "Ошибка выборочного восстановления", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        // Крестик и Alt+F4 сворачивают окно в трей; копирование и другие операции продолжаются в фоне.
        if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            MinimizeToTray(showHint: true);
            return;
        }

        // Реальный выход: пункт трея «Выход из программы», завершение Windows или перезапуск с правами администратора.
        try { _autoRefreshTimer.Stop(); _autoRefreshTimer.Dispose(); } catch { }
        try { _statusTimer.Stop(); _statusTimer.Dispose(); } catch { }
        if (_showWaitRegistration != null)
        {
            try { _showWaitRegistration.Unregister(null); } catch { }
            _showWaitRegistration = null;
        }
        try
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
        }
        catch { }
        try { _trayIconImage?.Dispose(); } catch { }
    }
}
