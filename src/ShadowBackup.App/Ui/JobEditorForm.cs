using System.Text.Json;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

internal sealed class JobEditorForm : Form
{
    private readonly BackupJob _job;
    private readonly bool _isNew;
    private readonly bool _isAdmin;
    private List<SourceItem> _sources;
    private readonly ToolTip _tip = new();

    private RoundedButton[] _tabButtons = Array.Empty<RoundedButton>();
    private Panel[] _pages = Array.Empty<Panel>();
    private Panel _pagesHost = null!;
    private int _activeTab;

    // Шаг 1
    private TextBox _txtName = null!;
    private ComboBox _cmbType = null!;
    private NumericUpDown _numFullEvery = null!;
    private Label _lblFullEvery = null!;
    private Label _lblFullSuffix = null!;
    private Label _lblFullHint = null!;
    private NumericUpDown _numCopyThreads = null!;
    private Label _lblCopyThreadsHint = null!;
    private Label _lblTypeDesc = null!;
    private ListBox _lstSources = null!;
    private RoundedButton _btnRemoveSource = null!;
    private TextBox _txtExcludes = null!;
    private TextBox _txtDestination = null!;
    private Label _lblResolved = null!;
    private CheckBox _chkVss = null!;
    private CheckBox _chkFallback = null!;

    // Шаг 2
    private CheckBox _chkActive = null!;
    private ScheduleEditor _schedBackup = null!;

    // Шаг 3
    private CheckBox _chkAge = null!;
    private NumericUpDown _numDays = null!;
    private CheckBox _chkCount = null!;
    private NumericUpDown _numCount = null!;
    private CheckBox _chkFull = null!;
    private NumericUpDown _numFull = null!;
    private Label _lblRetentionNote = null!;
    private ScheduleEditor _schedCleanup = null!;

    public BackupJob? ResultJob { get; private set; }

    public JobEditorForm(BackupJob job, bool isNew, bool isAdmin)
    {
        _job = CloneJob(job);
        _isNew = isNew;
        _isAdmin = isAdmin;
        if (isNew) _job.StorageFolder = string.Empty;
        _sources = _job.Sources.Select(s => new SourceItem { Id = s.Id, Path = s.Path }).ToList();

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = isNew ? "Новое задание — ShadowBackup" : "Редактирование задания — ShadowBackup";
        ClientSize = new Size(900, 780);
        MinimumSize = new Size(760, 560);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiTheme.Page;
        Font = UiTheme.Font(9.5f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi(isNew);
        LoadJobIntoControls();
        ShowTab(0);
    }

    private static BackupJob CloneJob(BackupJob job)
    {
        var json = JsonSerializer.Serialize(job, JsonDefaults.Config);
        return JsonSerializer.Deserialize<BackupJob>(json, JsonDefaults.Config) ?? Defaults.CreateJob();
    }

    private void BuildUi(bool isNew)
    {
        // Заголовок
        var header = new Panel { Dock = DockStyle.Top, Height = 76, BackColor = UiTheme.Sidebar };
        var title = new Label
        {
            AutoSize = true, Location = new Point(24, 14), Text = isNew ? "Новое задание" : "Редактирование задания",
            Font = UiTheme.Font(15f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        var subtitle = new Label
        {
            AutoSize = true, Location = new Point(24, 43),
            Text = "Источники, тип копирования, расписание и правила хранения",
            Font = UiTheme.Font(9f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        // Вкладки-шаги
        var tabBar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = UiTheme.Page };
        _tabButtons = new[]
        {
            new RoundedButton(ButtonKind.Primary, "1  Что копировать", 216, 36),
            new RoundedButton(ButtonKind.Ghost, "2  Расписание", 200, 36),
            new RoundedButton(ButtonKind.Ghost, "3  Хранение и очистка", 248, 36)
        };
        var tabX = 24;
        for (var i = 0; i < _tabButtons.Length; i++)
        {
            var index = i;
            _tabButtons[i].Location = new Point(tabX, 10);
            _tabButtons[i].Click += (_, _) => ShowTab(index);
            tabBar.Controls.Add(_tabButtons[i]);
            tabX += _tabButtons[i].Width + 8;
        }

        // Область страниц
        var content = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 10, 24, 10) };
        _pagesHost = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(852, 560) };
        content.Controls.Add(_pagesHost);

        _pages = new[] { BuildPage1(), BuildPage2(), BuildPage3() };
        foreach (var page in _pages)
        {
            page.Visible = false;
            _pagesHost.Controls.Add(page);
        }

        // Нижняя панель
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Color.White, Size = new Size(900, 64) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var btnSave = new RoundedButton(ButtonKind.Primary, "Сохранить", 144, 36)
        {
            Location = new Point(900 - 24 - 144, 14),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnCancel = new RoundedButton(ButtonKind.Secondary, "Отмена", 112, 36)
        {
            Location = new Point(900 - 24 - 144 - 10 - 112, 14),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnSave.Click += (_, _) => TrySave();
        btnCancel.DialogResult = DialogResult.Cancel;
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);
        CancelButton = btnCancel;

        Controls.Add(content);
        Controls.Add(footer);
        Controls.Add(tabBar);
        Controls.Add(header);
        ShowTab(0);
    }

    private static Label FieldLabel(string text, int x, int y) => new()
    {
        AutoSize = true, Location = new Point(x, y), Text = text, Font = UiTheme.Font(8.75f),
        ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page
    };

    private static Label SectionLabel(string text, int x, int y) => new()
    {
        AutoSize = true, Location = new Point(x, y), Text = text, Font = UiTheme.Font(10.5f, FontStyle.Bold),
        ForeColor = UiTheme.Text, BackColor = UiTheme.Page
    };

    private static Label HintLabel(string text, int x, int y) => new()
    {
        AutoSize = true, Location = new Point(x, y), Text = text, Font = UiTheme.Font(8.5f),
        ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
    };

    private static TextBox MakeTextBox(int x, int y, int width, int height) => new()
    {
        Location = new Point(x, y), Size = new Size(width, height), Font = UiTheme.Font(9.75f),
        BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, ForeColor = UiTheme.Text
    };

    private static NumericUpDown MakeNumeric(int x, int y, int width, decimal min, decimal max, decimal value) => new()
    {
        Location = new Point(x, y), Size = new Size(width, 28), Minimum = min, Maximum = max, Value = value,
        Font = UiTheme.Font(9.5f), BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, TextAlign = HorizontalAlignment.Right
    };

    private Panel NewPage() => new() { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(852, 560), AutoScroll = true };

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // На небольших экранах уменьшаем окно под рабочую область; страницы при этом прокручиваются.
        var work = Screen.FromControl(this).WorkingArea;
        if (Height > work.Height) Height = Math.Max(480, work.Height - 16);
        if (Width > work.Width) Width = Math.Max(720, work.Width - 16);
    }

    private Panel BuildPage1()
    {
        var page = NewPage();

        page.Controls.Add(FieldLabel("Название задания", 0, 0));
        _txtName = MakeTextBox(0, 20, 852, 28);
        _txtName.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtName.MaxLength = 100;
        _txtName.TextChanged += (_, _) => UpdateResolvedPath();
        page.Controls.Add(_txtName);

        page.Controls.Add(FieldLabel("Тип резервного копирования", 0, 60));
        _cmbType = new ComboBox
        {
            Location = new Point(0, 80), Size = new Size(264, 28),
            Font = UiTheme.Font(9.75f)
        };
        _cmbType.Items.AddRange(new object[] { "Полный", "Инкрементальный", "Дифференциальный" });
        UiTheme.StyleComboBox(_cmbType);
        _cmbType.SelectedIndexChanged += (_, _) => UpdateTypeUi();
        page.Controls.Add(_cmbType);

        _lblFullEvery = FieldLabel("Новый полный бэкап каждые", 292, 60);
        page.Controls.Add(_lblFullEvery);
        _numFullEvery = MakeNumeric(292, 79, 68, 0, 365, 7);
        page.Controls.Add(_numFullEvery);
        _lblFullSuffix = new Label { AutoSize = true, Location = new Point(366, 85), Text = "дней", Font = UiTheme.Font(9f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page };
        page.Controls.Add(_lblFullSuffix);
        _lblFullHint = HintLabel("(0 — не создавать принудительно)", 408, 85);
        page.Controls.Add(_lblFullHint);

        var lblCopyThreads = FieldLabel("Потоков копирования", 636, 60);
        page.Controls.Add(lblCopyThreads);
        _numCopyThreads = MakeNumeric(636, 79, 64, 0, 32, 0);
        _tip.SetToolTip(_numCopyThreads,
            $"Количество параллельных потоков копирования и восстановления файлов.\n0 — автоматически (до {ParallelFileWork.AutoWorkerCount} по числу ядер), 1 — последовательно.");
        _numCopyThreads.ValueChanged += (_, _) => UpdateCopyThreadsHint();
        page.Controls.Add(_numCopyThreads);
        _lblCopyThreadsHint = HintLabel($"0 — авто ({ParallelFileWork.AutoWorkerCount})", 708, 85);
        page.Controls.Add(_lblCopyThreadsHint);

        _lblTypeDesc = new Label
        {
            Location = new Point(0, 116), Size = new Size(852, 36), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page
        };
        page.Controls.Add(_lblTypeDesc);

        page.Controls.Add(SectionLabel("Источники", 0, 154));
        page.Controls.Add(HintLabel("папки и файлы, которые нужно копировать", 92, 158));

        _lstSources = new ListBox
        {
            Location = new Point(0, 180), Size = new Size(684, 120), Font = UiTheme.Font(9.5f),
            BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, ForeColor = UiTheme.Text,
            IntegralHeight = false, HorizontalScrollbar = true, SelectionMode = SelectionMode.One
        };
        _lstSources.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _lstSources.SelectedIndexChanged += (_, _) => UpdateSourceButtons();
        page.Controls.Add(_lstSources);

        var btnAddFolder = new RoundedButton(ButtonKind.Secondary, "Добавить папку…", 160, 34)
        {
            Location = new Point(692, 180), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnAddFile = new RoundedButton(ButtonKind.Secondary, "Добавить файл…", 160, 34)
        {
            Location = new Point(692, 222), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        _btnRemoveSource = new RoundedButton(ButtonKind.Danger, "Убрать из списка", 160, 34)
        {
            Location = new Point(692, 264), Anchor = AnchorStyles.Top | AnchorStyles.Right, Enabled = false
        };
        btnAddFolder.Click += (_, _) => AddFolderSource();
        btnAddFile.Click += (_, _) => AddFileSources();
        _btnRemoveSource.Click += (_, _) => RemoveSelectedSource();
        page.Controls.Add(btnAddFolder);
        page.Controls.Add(btnAddFile);
        page.Controls.Add(_btnRemoveSource);

        page.Controls.Add(SectionLabel("Исключения", 0, 310));
        page.Controls.Add(HintLabel("маски через «;» или с новой строки: *.tmp; node_modules; cache\\*", 90, 314));
        _txtExcludes = MakeTextBox(0, 332, 852, 50);
        _txtExcludes.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtExcludes.Multiline = true;
        _txtExcludes.ScrollBars = ScrollBars.Vertical;
        _txtExcludes.AcceptsReturn = true;
        _txtExcludes.Font = UiTheme.Font(9.25f);
        page.Controls.Add(_txtExcludes);

        page.Controls.Add(FieldLabel("Папка назначения", 0, 394));
        _txtDestination = MakeTextBox(0, 414, 676, 28);
        _txtDestination.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtDestination.TextChanged += (_, _) => UpdateResolvedPath();
        page.Controls.Add(_txtDestination);
        var btnBrowse = new RoundedButton(ButtonKind.Secondary, "Обзор…", 166, 34)
        {
            Location = new Point(686, 411), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnBrowse.Click += (_, _) => BrowseDestination();
        page.Controls.Add(btnBrowse);

        _lblResolved = new Label
        {
            Location = new Point(0, 448), Size = new Size(852, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true, Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
        };
        page.Controls.Add(_lblResolved);

        _chkVss = new CheckBox
        {
            AutoSize = true, Location = new Point(0, 476), Text = "Использовать теневое копирование (VSS)",
            Font = UiTheme.Font(9.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        _chkVss.CheckedChanged += (_, _) => _chkFallback.Enabled = _chkVss.Checked;
        page.Controls.Add(_chkVss);

        _chkFallback = new CheckBox
        {
            AutoSize = true, Location = new Point(326, 476), Text = "Продолжать без VSS, если она недоступна",
            Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        _tip.SetToolTip(_chkFallback, "Резервный режим: если теневую копию создать не удалось, файлы читаются напрямую. Открытые файлы могут быть скопированы несогласованно.");
        page.Controls.Add(_chkFallback);

        var vssNote = new Label
        {
            Location = new Point(0, 503), Size = new Size(852, 38), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page,
            Text = "VSS создаёт согласованный снимок открытых файлов. Нужны права администратора и том NTFS/ReFS; сетевые источники читаются напрямую.\nСимволические ссылки и точки монтирования пропускаются."
        };
        page.Controls.Add(vssNote);
        return page;
    }

    private Panel BuildPage2()
    {
        var page = NewPage();
        page.Controls.Add(SectionLabel("Когда запускать резервное копирование", 0, 0));

        _chkActive = new CheckBox
        {
            AutoSize = true, Location = new Point(0, 34), Text = "Задание активно (автозапуск включён; ручной запуск доступен всегда)",
            Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        page.Controls.Add(_chkActive);

        _schedBackup = new ScheduleEditor
        {
            Location = new Point(0, 72), Size = new Size(852, 170), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            EnabledText = "Выполнять резервное копирование по расписанию"
        };
        page.Controls.Add(_schedBackup);

        var info = new CardPanel { Location = new Point(0, 258), Size = new Size(852, 184), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        var infoTitle = new Label
        {
            AutoSize = true, Location = new Point(18, 14), Text = "Как работает автозапуск",
            Font = UiTheme.Font(10f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White
        };
        var infoBody = new Label
        {
            Location = new Point(18, 42), Size = new Size(816, 130), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White,
            Text = "•  Задания регистрируются в Планировщике Windows и выполняются от имени системы, даже если программа закрыта.\r\n" +
                   "•  Если компьютер был выключен, Windows запустит пропущенную задачу при первой возможности.\r\n" +
                   "•  Для регистрации расписания нужны права администратора; без них задание можно запускать вручную.\r\n" +
                   "•  VSS и автоматический запуск работают и после закрытия программы: задачи создаются отдельно для копирования и очистки." +
                   (_isAdmin ? string.Empty : "\r\n•  Сейчас программа запущена без прав администратора — расписание не будет зарегистрировано до перезапуска с повышением прав.")
        };
        info.Controls.Add(infoTitle);
        info.Controls.Add(infoBody);
        page.Controls.Add(info);
        return page;
    }

    private Panel BuildPage3()
    {
        var page = NewPage();
        page.Controls.Add(SectionLabel("Что удалять при очистке", 0, 0));

        _chkAge = new CheckBox
        {
            AutoSize = true, Location = new Point(0, 38), Text = "Удалять бэкапы старше",
            Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        _numDays = MakeNumeric(310, 34, 74, 1, 3650, 30);
        var lblDays = new Label { AutoSize = true, Location = new Point(392, 40), Text = "дней", Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page };
        page.Controls.AddRange(new Control[] { _chkAge, _numDays, lblDays });

        _chkCount = new CheckBox
        {
            AutoSize = true, Location = new Point(0, 74), Text = "Хранить не более",
            Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        _numCount = MakeNumeric(310, 70, 74, 1, 10000, 20);
        var lblCount = new Label { AutoSize = true, Location = new Point(392, 76), Text = "последних версий (комплектов)", Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page };
        page.Controls.AddRange(new Control[] { _chkCount, _numCount, lblCount });

        _chkFull = new CheckBox
        {
            AutoSize = true, Location = new Point(0, 110), Text = "Всегда сохранять последние",
            Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        _numFull = MakeNumeric(310, 106, 74, 1, 1000, 2);
        var lblFull = new Label { AutoSize = true, Location = new Point(392, 112), Text = "полных бэкапов", Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page };
        page.Controls.AddRange(new Control[] { _chkFull, _numFull, lblFull });

        _chkAge.CheckedChanged += (_, _) => UpdateRetentionUi();
        _chkCount.CheckedChanged += (_, _) => UpdateRetentionUi();
        _chkFull.CheckedChanged += (_, _) => UpdateRetentionUi();
        _numDays.ValueChanged += (_, _) => UpdateRetentionUi();
        _numCount.ValueChanged += (_, _) => UpdateRetentionUi();
        _numFull.ValueChanged += (_, _) => UpdateRetentionUi();

        _lblRetentionNote = new Label
        {
            Location = new Point(0, 146), Size = new Size(852, 58), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page
        };
        page.Controls.Add(_lblRetentionNote);

        page.Controls.Add(SectionLabel("Расписание очистки", 0, 214));
        _schedCleanup = new ScheduleEditor
        {
            Location = new Point(0, 246), Size = new Size(852, 170), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            EnabledText = "Выполнять очистку старых бэкапов по расписанию"
        };
        page.Controls.Add(_schedCleanup);

        var note = new Label
        {
            Location = new Point(0, 432), Size = new Size(852, 42), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page,
            Text = "Очистка запускается отдельно от копирования — по собственному расписанию или кнопкой «Очистить старые». Перед удалением программа проверяет, что оставшиеся копии не зависят от удаляемых наборов."
        };
        page.Controls.Add(note);
        return page;
    }

    private void LoadJobIntoControls()
    {
        _txtName.Text = _job.Name;
        _cmbType.SelectedIndex = (int)_job.Type;
        _numFullEvery.Value = Math.Clamp(_job.FullEveryDays, 0, 365);
        _numCopyThreads.Value = Math.Clamp(_job.CopyThreads, 0, 32);
        UpdateCopyThreadsHint();
        _lstSources.Items.Clear();
        foreach (var source in _sources) _lstSources.Items.Add(source.Path);
        _txtExcludes.Text = string.Join(Environment.NewLine, _job.ExcludePatterns);
        _txtDestination.Text = _job.Destination;
        _chkVss.Checked = _job.UseVss;
        _chkFallback.Checked = _job.FallbackToLive;
        _chkFallback.Enabled = _chkVss.Checked;

        _chkActive.Checked = _job.Enabled;
        _schedBackup.SetSchedule(_job.Schedule);
        _schedCleanup.SetSchedule(_job.CleanupSchedule);

        _chkAge.Checked = _job.Retention.LimitByAge;
        _numDays.Value = Math.Clamp(_job.Retention.KeepDays, 1, 3650);
        _chkCount.Checked = _job.Retention.LimitByCount;
        _numCount.Value = Math.Clamp(_job.Retention.KeepLastCount, 1, 10000);
        _chkFull.Checked = _job.Retention.AlwaysKeepFull;
        _numFull.Value = Math.Clamp(_job.Retention.KeepFullCount, 1, 1000);

        UpdateTypeUi();
        UpdateResolvedPath();
        UpdateSourceButtons();
        UpdateRetentionUi();
    }

    private void ShowTab(int index)
    {
        _activeTab = index;
        for (var i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
            _tabButtons[i].Kind = i == index ? ButtonKind.Primary : ButtonKind.Ghost;
        }
        if (index == 0) _pages[0].BringToFront();
        else if (index == 1) _pages[1].BringToFront();
        else _pages[2].BringToFront();
    }

    private void UpdateTypeUi()
    {
        var type = _cmbType.SelectedIndex switch
        {
            1 => BackupType.Incremental,
            2 => BackupType.Differential,
            _ => BackupType.Full
        };
        _lblTypeDesc.Text = UiText.FullTypeDescription(type);
        var showFull = type != BackupType.Full;
        _lblFullEvery.Visible = showFull;
        _numFullEvery.Visible = showFull;
        _lblFullSuffix.Visible = showFull;
        _lblFullHint.Visible = showFull;
        _numFullEvery.Enabled = showFull;
        _lblFullSuffix.Enabled = showFull;
        _lblFullHint.Enabled = showFull;
    }

    private void UpdateCopyThreadsHint()
    {
        if (_lblCopyThreadsHint == null || _numCopyThreads == null) return;
        _lblCopyThreadsHint.Text = _numCopyThreads.Value <= 0
            ? $"0 — авто ({ParallelFileWork.AutoWorkerCount})"
            : _numCopyThreads.Value == 1 ? "1 — послед." : "потоков";
    }

    private void UpdateResolvedPath()
    {
        var destination = _txtDestination.Text.Trim();
        if (destination.Length == 0)
        {
            _lblResolved.Text = "Копии будут сохраняться в: укажите папку назначения";
            _tip.SetToolTip(_lblResolved, string.Empty);
            return;
        }

        try
        {
            var root = JobStorage.PreviewRoot(_job, destination, _txtName.Text.Trim());
            if (string.IsNullOrEmpty(root))
            {
                _lblResolved.Text = "Укажите корректный полный путь к папке назначения";
                _tip.SetToolTip(_lblResolved, string.Empty);
            }
            else
            {
                _lblResolved.Text = "Копии будут сохраняться в: " + root;
                _tip.SetToolTip(_lblResolved, root);
            }
        }
        catch (Exception ex)
        {
            _lblResolved.Text = "Некорректный путь папки назначения: " + ex.Message;
            _tip.SetToolTip(_lblResolved, string.Empty);
        }
    }

    private void UpdateSourceButtons()
    {
        _btnRemoveSource.Enabled = _lstSources.SelectedIndex >= 0;
    }

    private void UpdateRetentionUi()
    {
        _numDays.Enabled = _chkAge.Checked;
        _numCount.Enabled = _chkCount.Checked;
        _numFull.Enabled = _chkFull.Checked;
        _lblRetentionNote.Text = UiText.RetentionSentences(GetRetention());
    }

    private RetentionPolicy GetRetention() => new()
    {
        LimitByAge = _chkAge.Checked,
        KeepDays = (int)_numDays.Value,
        LimitByCount = _chkCount.Checked,
        KeepLastCount = (int)_numCount.Value,
        AlwaysKeepFull = _chkFull.Checked,
        KeepFullCount = (int)_numFull.Value
    };

    private bool AddSourceChecked(string path)
    {
        string full;
        try
        {
            full = PathUtil.NormalizePath(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Некорректный путь:\n" + ex.Message, "Источник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (!File.Exists(PathUtil.Ext(full)) && !Directory.Exists(PathUtil.Ext(full)))
        {
            MessageBox.Show(this, "Источник не найден:\n" + full, "Источник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        foreach (var existing in _sources)
        {
            string other;
            try { other = PathUtil.NormalizePath(existing.Path); } catch { continue; }
            if (PathUtil.IsSameOrInside(full, other) || PathUtil.IsSameOrInside(other, full))
            {
                var message = string.Equals(full, other, StringComparison.OrdinalIgnoreCase)
                    ? "Этот источник уже добавлен."
                    : "Источники не должны совпадать или вкладываться друг в друга:\n" + other;
                MessageBox.Show(this, message, "Источник", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(_txtDestination.Text))
        {
            try
            {
                var dest = PathUtil.NormalizePath(_txtDestination.Text);
                if (PathUtil.IsSameOrInside(full, dest))
                {
                    MessageBox.Show(this, "Источник находится внутри папки назначения. Выберите другой источник или измените папку назначения.", "Источник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (PathUtil.IsSameOrInside(dest, full))
                {
                    MessageBox.Show(this, "Папка назначения находится внутри выбранного источника. Сначала измените папку назначения, иначе копии попадут в собственный бэкап.", "Источник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch
            {
                // Некорректное назначение проверится при сохранении.
            }
        }

        var source = new SourceItem { Id = Guid.NewGuid().ToString("N")[..8], Path = full };
        _sources.Add(source);
        _lstSources.Items.Add(full);
        _lstSources.SelectedIndex = _lstSources.Items.Count - 1;
        UpdateResolvedPath();
        return true;
    }

    private void AddFolderSource()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку, которую нужно включить в резервное копирование",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddSourceChecked(dialog.SelectedPath);
    }

    private void AddFileSources()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для резервного копирования",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Все файлы (*.*)|*.*",
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (var file in dialog.FileNames) AddSourceChecked(file);
    }

    private void RemoveSelectedSource()
    {
        var index = _lstSources.SelectedIndex;
        if (index < 0 || index >= _sources.Count) return;
        _sources.RemoveAt(index);
        _lstSources.Items.RemoveAt(index);
        if (_lstSources.Items.Count > 0) _lstSources.SelectedIndex = Math.Min(index, _lstSources.Items.Count - 1);
        UpdateSourceButtons();
        UpdateResolvedPath();
    }

    private void BrowseDestination()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку для хранения резервных копий",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (Directory.Exists(PathUtil.Ext(_txtDestination.Text.Trim())))
            dialog.InitialDirectory = _txtDestination.Text.Trim();
        if (dialog.ShowDialog(this) == DialogResult.OK) _txtDestination.Text = dialog.SelectedPath;
    }

    private BackupJob? BuildJob(out string error)
    {
        error = string.Empty;
        var job = CloneJob(_job);
        job.Name = _txtName.Text.Trim();
        job.Type = _cmbType.SelectedIndex switch
        {
            1 => BackupType.Incremental,
            2 => BackupType.Differential,
            _ => BackupType.Full
        };
        job.FullEveryDays = (int)_numFullEvery.Value;
        job.CopyThreads = (int)_numCopyThreads.Value;
        job.Sources = _sources.Select(s => new SourceItem { Id = s.Id, Path = s.Path }).ToList();
        job.Destination = _txtDestination.Text.Trim();
        job.ExcludePatterns = _txtExcludes.Text
            .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        job.UseVss = _chkVss.Checked;
        job.FallbackToLive = _chkVss.Checked && _chkFallback.Checked;
        job.Enabled = _chkActive.Checked;
        job.Schedule = _schedBackup.GetSchedule();
        job.CleanupSchedule = _schedCleanup.GetSchedule();
        job.Retention = GetRetention();

        if (job.Name.Length > 0 && string.IsNullOrWhiteSpace(job.StorageFolder))
            job.StorageFolder = JobStorage.MakeStorageFolder(job.Name, job.Id);

        if (!JobValidator.TryValidate(job, checkSourcesExist: true, out error))
            return null;
        return job;
    }

    private void TrySave()
    {
        var job = BuildJob(out var error);
        if (job == null)
        {
            MessageBox.Show(this, error, "Проверьте настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ResultJob = job;
        DialogResult = DialogResult.OK;
        Close();
    }
}
