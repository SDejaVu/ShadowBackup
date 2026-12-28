using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

internal sealed class SelectiveRestoreRequest
{
    public string SetId { get; init; } = string.Empty;
    public RestoreOptions Options { get; init; } = null!;
    public int SelectedFiles { get; init; }
    public int SelectedDirectories { get; init; }
    public long SelectedBytes { get; init; }
}

/// <summary>
/// Обозреватель готовой резервной копии: переход по папкам, отметка файлов и папок
/// и выборочное восстановление отмеченного в исходные или отдельную папку.
/// </summary>
internal sealed class BackupBrowserForm : Form
{
    private sealed class SourceRowInfo
    {
        public ManifestSource Source { get; init; } = null!;
        public List<BackupContentItem> Items { get; init; } = new();
        public int Files { get; init; }
        public int Directories { get; init; }
        public long Bytes { get; init; }
    }

    private sealed class SourceRowTag
    {
        public SourceRowInfo Info { get; init; } = null!;
    }

    private sealed class ItemRowTag
    {
        public BackupContentItem Item { get; init; } = null!;
    }

    private readonly BackupJob _job;
    private readonly BackupContentListing _listing;
    private readonly string _setId;
    private readonly ToolTip _tip = new();
    private readonly Dictionary<string, List<BackupContentItem>> _itemsBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SourceRowInfo> _sourceRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _checkedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 260 };

    private string? _currentSourceId;
    private string _currentRelative = string.Empty;
    private bool _updatingChecks;
    private bool _suppressSearch;
    private int _selectedFiles;
    private int _selectedDirectories;
    private long _selectedBytes;

    private Label _lblBreadcrumb = null!;
    private RoundedButton _btnUp = null!;
    private TextBox _txtSearch = null!;
    private RoundedButton _btnSelectAll = null!;
    private RoundedButton _btnClearSelection = null!;
    private ListView _list = null!;
    private Label _lblEmptyFolder = null!;
    private Label _lblDetailName = null!;
    private Label _lblDetailKind = null!;
    private Label _lblDetailModified = null!;
    private Label _lblDetailPath = null!;
    private Label _lblSummary = null!;
    private RadioButton _rbOriginal = null!;
    private RadioButton _rbAlternate = null!;
    private TextBox _txtTarget = null!;
    private RoundedButton _btnBrowse = null!;
    private Label _lblDestInfo = null!;
    private RoundedButton _btnRestore = null!;

    public SelectiveRestoreRequest? ResultRequest { get; private set; }

    public BackupBrowserForm(BackupJob job, BackupContentListing listing)
    {
        _job = job;
        _setId = listing.SetId;
        _listing = listing;

        foreach (var source in listing.Sources)
        {
            var items = listing.Items.Where(i => string.Equals(i.SourceId, source.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            _itemsBySource[source.Id] = items;
            var files = items.Where(i => !i.IsDirectory).ToList();
            _sourceRows[source.Id] = new SourceRowInfo
            {
                Source = source,
                Items = items,
                Files = files.Count,
                Directories = items.Count - files.Count,
                Bytes = files.Sum(i => Math.Max(0, i.Length))
            };
        }

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "Содержимое резервной копии — ShadowBackup";
        ClientSize = new Size(1080, 720);
        MinimumSize = new Size(940, 600);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiTheme.Page;
        Font = UiTheme.Font(9.5f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi();

        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RebuildList();
        };

        if (_listing.Sources.Count == 1)
        {
            _currentSourceId = _listing.Sources[0].Id;
            _currentRelative = string.Empty;
        }
        RebuildList();
        UpdateDestinationUi();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var work = Screen.FromControl(this).WorkingArea;
        if (Height > work.Height) Height = Math.Max(500, work.Height - 16);
        if (Width > work.Width) Width = Math.Max(820, work.Width - 16);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { _searchTimer.Dispose(); } catch { }
        _tip.Dispose();
        base.OnFormClosed(e);
    }

    private void BuildUi()
    {
        // Заголовок
        var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = UiTheme.Sidebar };
        var title = new Label
        {
            AutoSize = true, Location = new Point(24, 13), Text = "Содержимое резервной копии",
            Font = UiTheme.Font(14f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        var subtitle = new Label
        {
            Location = new Point(24, 42), Size = new Size(1030, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true, Font = UiTheme.Font(9f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar,
            Text = $"{_job.Name} · {UiText.TypeName(_listing.Type)} · {UiText.FormatDateTime(_listing.CompletedUtc)} · " +
                   $"{_listing.TotalFiles:N0} {UiText.FilesWord(_listing.TotalFiles)}, {_listing.TotalDirectories:N0} {FoldersWord(_listing.TotalDirectories)}, " +
                   $"{FileSystemUtil.FormatBytes(_listing.TotalBytes)} · цепочка: {_listing.ChainLength}"
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        // Тело
        var body = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(20, 14, 20, 10), Size = new Size(1080, 584) };

        var toolbar = new Panel { Dock = DockStyle.Top, Height = 86, BackColor = UiTheme.Page, Size = new Size(1040, 86) };
        _btnUp = new RoundedButton(ButtonKind.Secondary, "Наверх", 96, 34) { Location = new Point(0, 2), Font = UiTheme.Font(9.25f, FontStyle.Bold) };
        _btnUp.Click += (_, _) => GoUp();
        _lblBreadcrumb = new Label
        {
            Location = new Point(106, 2), Size = new Size(700, 34), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true, Font = UiTheme.Font(9.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _txtSearch = new TextBox
        {
            Location = new Point(1040 - 214, 5), Size = new Size(214, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Font = UiTheme.Font(9.25f), BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, ForeColor = UiTheme.Text,
            PlaceholderText = "Поиск в текущей папке…"
        };
        _txtSearch.TextChanged += (_, _) =>
        {
            if (_suppressSearch) return;
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _btnSelectAll = new RoundedButton(ButtonKind.Secondary, "Выбрать всё в папке", 190, 34) { Location = new Point(0, 44) };
        _btnClearSelection = new RoundedButton(ButtonKind.Secondary, "Снять выбор в папке", 190, 34) { Location = new Point(198, 44) };
        _btnSelectAll.Click += (_, _) => SelectAllInCurrentFolder();
        _btnClearSelection.Click += (_, _) => ClearSelectionInCurrentFolder();
        var toolbarHint = new Label
        {
            AutoSize = true, Location = new Point(404, 51), Text = "Отмечайте флажками нужные файлы и папки, затем нажмите «Восстановить выбранное»",
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
        };
        toolbar.Controls.AddRange(new Control[]
        {
            _btnUp, _lblBreadcrumb, _txtSearch, _btnSelectAll, _btnClearSelection, toolbarHint
        });

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = UiTheme.Page, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), Padding = new Padding(0),
            Size = new Size(1040, 474)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 304f));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Левая часть: список файлов и папок
        var listCard = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(8, 8, 8, 8), CornerRadius = 12 };
        _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None,
            BackColor = Color.White, ForeColor = UiTheme.Text, Font = UiTheme.Font(9.25f), ShowItemToolTips = true, OwnerDraw = false
        };
        _list.Columns.Add("Имя", 260, HorizontalAlignment.Left);
        _list.Columns.Add("Размер", 86, HorizontalAlignment.Right);
        _list.Columns.Add("Изменён", 122, HorizontalAlignment.Left);
        _list.Columns.Add("Тип", 68, HorizontalAlignment.Left);
        _list.Resize += (_, _) => AdjustListColumns();
        _list.SelectedIndexChanged += (_, _) => UpdateDetails();
        _list.ItemChecked += OnItemChecked;
        _list.DoubleClick += (_, _) => EnterSelectedFolder();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                EnterSelectedFolder();
                e.Handled = true;
            }
        };
        _lblEmptyFolder = new Label
        {
            Dock = DockStyle.Fill, BackColor = Color.White, TextAlign = ContentAlignment.MiddleCenter,
            Font = UiTheme.Font(9.25f), ForeColor = UiTheme.TextMuted, Visible = false, Text = "В этой папке нет элементов"
        };
        listCard.Controls.Add(_list);
        listCard.Controls.Add(_lblEmptyFolder);
        _lblEmptyFolder.BringToFront();
        content.Controls.Add(listCard, 0, 0);

        // Правая часть: сведения, выбранное, назначение
        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = UiTheme.Page, ColumnCount = 1, RowCount = 3, Margin = new Padding(0), Padding = new Padding(0)
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 148f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 80f));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        right.Controls.Add(BuildDetailsCard(), 0, 0);
        right.Controls.Add(BuildSelectionCard(), 0, 1);
        right.Controls.Add(BuildDestinationCard(), 0, 2);
        content.Controls.Add(right, 1, 0);

        body.Controls.Add(content);
        body.Controls.Add(toolbar);

        // Нижняя панель
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Color.White, Size = new Size(1080, 62) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        _btnRestore = new RoundedButton(ButtonKind.Primary, "Восстановить выбранное", 212, 36)
        {
            Location = new Point(1080 - 24 - 212, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right, Enabled = false
        };
        var btnCancel = new RoundedButton(ButtonKind.Secondary, "Отмена", 108, 36)
        {
            Location = new Point(1080 - 24 - 212 - 10 - 108, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            DialogResult = DialogResult.Cancel
        };
        _btnRestore.Click += (_, _) => ConfirmSelection();
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(_btnRestore);
        CancelButton = btnCancel;

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);
    }

    private CardPanel BuildDetailsCard()
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        var title = new Label
        {
            AutoSize = true, Location = new Point(14, 8), Text = "Сведения", Font = UiTheme.Font(10f, FontStyle.Bold),
            ForeColor = UiTheme.Text, BackColor = Color.White
        };
        _lblDetailName = new Label
        {
            Location = new Point(14, 28), Size = new Size(276, 30), AutoEllipsis = true,
            Font = UiTheme.Font(9.25f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White, Text = "Строка не выбрана"
        };
        _lblDetailKind = new Label
        {
            Location = new Point(14, 59), Size = new Size(276, 18), AutoEllipsis = true,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White, Text = "Выберите строку в списке"
        };
        _lblDetailModified = new Label
        {
            Location = new Point(14, 79), Size = new Size(276, 18), AutoEllipsis = true,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White, Text = string.Empty
        };
        _lblDetailPath = new Label
        {
            Location = new Point(14, 98), Size = new Size(276, 34), AutoEllipsis = true,
            Font = UiTheme.Font(8.25f), ForeColor = UiTheme.TextMuted, BackColor = Color.White, Text = string.Empty
        };
        card.Controls.AddRange(new Control[] { title, _lblDetailName, _lblDetailKind, _lblDetailModified, _lblDetailPath });
        return card;
    }

    private CardPanel BuildSelectionCard()
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        var title = new Label
        {
            AutoSize = true, Location = new Point(14, 7), Text = "Выбрано для восстановления", Font = UiTheme.Font(9.25f, FontStyle.Bold),
            ForeColor = UiTheme.Text, BackColor = Color.White
        };
        _lblSummary = new Label
        {
            Location = new Point(14, 26), Size = new Size(276, 20), AutoEllipsis = true,
            Font = UiTheme.Font(9f, FontStyle.Bold), ForeColor = UiTheme.TextMuted, BackColor = Color.White, Text = "Ничего не выбрано"
        };
        var hint = new Label
        {
            Location = new Point(14, 48), Size = new Size(276, 18), AutoEllipsis = true,
            Font = UiTheme.Font(8.25f), ForeColor = UiTheme.TextMuted, BackColor = Color.White, Text = "Отметки сохраняются при переходе по папкам."
        };
        card.Controls.AddRange(new Control[] { title, _lblSummary, hint });
        return card;
    }

    private CardPanel BuildDestinationCard()
    {
        var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        var title = new Label
        {
            AutoSize = true, Location = new Point(14, 7), Text = "Куда восстановить", Font = UiTheme.Font(10f, FontStyle.Bold),
            ForeColor = UiTheme.Text, BackColor = Color.White
        };
        _rbOriginal = new RadioButton
        {
            AutoSize = true, Location = new Point(14, 26), Text = "В исходные папки", Checked = true,
            Font = UiTheme.Font(9.25f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White, UseVisualStyleBackColor = false
        };
        _rbAlternate = new RadioButton
        {
            AutoSize = true, Location = new Point(14, 50), Text = "В указанную папку", Font = UiTheme.Font(9.25f, FontStyle.Bold),
            ForeColor = UiTheme.Text, BackColor = Color.White, UseVisualStyleBackColor = false
        };
        _txtTarget = new TextBox
        {
            Location = new Point(30, 76), Size = new Size(160, 28), Font = UiTheme.Font(9.25f), BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White, ForeColor = UiTheme.Text, Enabled = false
        };
        _btnBrowse = new RoundedButton(ButtonKind.Secondary, "Обзор…", 84, 34) { Location = new Point(192, 73), Enabled = false, Font = UiTheme.Font(9f, FontStyle.Bold) };
        _lblDestInfo = new Label
        {
            Location = new Point(14, 108), Size = new Size(276, 80), AutoEllipsis = true,
            Font = UiTheme.Font(8.25f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White
        };
        _rbOriginal.CheckedChanged += (_, _) => UpdateDestinationUi();
        _txtTarget.TextChanged += (_, _) => UpdateRestoreEnabled();
        _btnBrowse.Click += (_, _) => BrowseTarget();
        card.Controls.AddRange(new Control[] { title, _rbOriginal, _rbAlternate, _txtTarget, _btnBrowse, _lblDestInfo });
        return card;
    }

    // ============================== Навигация и построение списка ==============================

    private static string FoldersWord(int count) => UiText.Plural(count, "папка", "папки", "папок");
    private static string ParentRelative(string relativePath)
    {
        var index = relativePath.LastIndexOf('\\');
        return index < 0 ? string.Empty : relativePath[..index];
    }
    private static string LeafName(string relativePath)
    {
        var index = relativePath.LastIndexOf('\\');
        return index < 0 ? relativePath : relativePath[(index + 1)..];
    }
    private static string CombineVirtual(string root, string relativePath)
    {
        if (relativePath.Length == 0) return root;
        return root.TrimEnd('\\', '/') + "\\" + relativePath;
    }
    private static bool IsInSubtree(BackupContentItem item, string sourceId, string relativePath)
    {
        if (!string.Equals(item.SourceId, sourceId, StringComparison.OrdinalIgnoreCase)) return false;
        if (relativePath.Length == 0) return true;
        return string.Equals(item.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase) ||
               item.RelativePath.StartsWith(relativePath + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private void GoUp()
    {
        if (_currentSourceId == null) return;
        if (_currentRelative.Length == 0)
        {
            NavigateTo(null, string.Empty);
            return;
        }
        NavigateTo(_currentSourceId, ParentRelative(_currentRelative));
    }

    private void NavigateTo(string? sourceId, string relativePath)
    {
        _currentSourceId = sourceId;
        _currentRelative = sourceId == null ? string.Empty : relativePath;
        _suppressSearch = true;
        _txtSearch.Text = string.Empty;
        _suppressSearch = false;
        _searchTimer.Stop();
        RebuildList();
    }

    private void EnterSelectedFolder()
    {
        if (_list.SelectedItems.Count == 0) return;
        var tag = _list.SelectedItems[0].Tag;
        if (tag is SourceRowTag sourceTag)
        {
            NavigateTo(sourceTag.Info.Source.Id, string.Empty);
        }
        else if (tag is ItemRowTag { Item: { IsDirectory: true } item })
        {
            NavigateTo(item.SourceId, item.RelativePath);
        }
    }

    private bool IsSourceFullySelected(SourceRowInfo info) =>
        info.Items.Count > 0 && info.Items.All(i => _checkedKeys.Contains(i.Key));

    private void RebuildList()
    {
        var query = _txtSearch.Text.Trim();
        var previousSelectedKey = _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is ItemRowTag prev ? prev.Item.Key : null;

        _updatingChecks = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();

            if (_currentSourceId == null)
            {
                foreach (var source in _listing.Sources)
                {
                    var info = _sourceRows[source.Id];
                    if (query.Length > 0 && !source.Root.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    var item = new ListViewItem(source.Root) { Tag = new SourceRowTag { Info = info }, ToolTipText = source.Root };
                    item.SubItems.Add(FileSystemUtil.FormatBytes(info.Bytes));
                    item.SubItems.Add("—");
                    item.SubItems.Add("Источник");
                    item.Checked = IsSourceFullySelected(info);
                    _list.Items.Add(item);
                }
            }
            else if (_itemsBySource.TryGetValue(_currentSourceId, out var sourceItems))
            {
                var children = sourceItems
                    .Where(i => string.Equals(ParentRelative(i.RelativePath), _currentRelative, StringComparison.OrdinalIgnoreCase))
                    .Where(i =>
                    {
                        if (query.Length == 0) return true;
                        var name = LeafName(i.RelativePath);
                        return name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               i.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderByDescending(i => i.IsDirectory)
                    .ThenBy(i => LeafName(i.RelativePath), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var child in children)
                {
                    var name = LeafName(child.RelativePath);
                    var fullPath = CombineVirtual(child.SourceRoot, child.RelativePath);
                    var item = new ListViewItem(name)
                    {
                        Tag = new ItemRowTag { Item = child },
                        ToolTipText = fullPath,
                        Checked = _checkedKeys.Contains(child.Key)
                    };
                    item.SubItems.Add(child.IsDirectory ? "—" : FileSystemUtil.FormatBytes(child.Length));
                    item.SubItems.Add(child.LastWriteUtc.HasValue ? UiText.FormatDateTime(child.LastWriteUtc.Value) : "—");
                    item.SubItems.Add(child.IsDirectory ? "Папка" : "Файл");
                    _list.Items.Add(item);
                }
            }
        }
        finally
        {
            _list.EndUpdate();
            _updatingChecks = false;
        }

        _lblEmptyFolder.Text = query.Length > 0 ? "Ничего не найдено по запросу «" + query + "»" : "В этой папке нет элементов";
        _lblEmptyFolder.Visible = _list.Items.Count == 0;
        if (_lblEmptyFolder.Visible) _lblEmptyFolder.BringToFront();

        if (previousSelectedKey != null)
        {
            foreach (ListViewItem item in _list.Items)
            {
                if (item.Tag is ItemRowTag { Item: var it } && string.Equals(it.Key, previousSelectedKey, StringComparison.OrdinalIgnoreCase))
                {
                    item.Selected = true;
                    item.EnsureVisible();
                    break;
                }
            }
        }

        AdjustListColumns();
        UpdateBreadcrumb();
        _btnUp.Enabled = _currentSourceId != null;
        UpdateDetails();
        UpdateSelectionSummary();
    }

    private void AdjustListColumns()
    {
        if (_list == null || _list.Columns.Count < 4) return;
        var fixedWidth = _list.Columns[1].Width + _list.Columns[2].Width + _list.Columns[3].Width;
        _list.Columns[0].Width = Math.Max(150, _list.ClientSize.Width - fixedWidth - 28);
    }

    private void UpdateBreadcrumb()
    {
        string text;
        if (_currentSourceId == null)
        {
            text = "Все источники";
        }
        else
        {
            var root = _sourceRows.TryGetValue(_currentSourceId, out var info) ? info.Source.Root : _currentSourceId;
            text = _currentRelative.Length == 0 ? root : root + " \\ " + _currentRelative;
        }
        _lblBreadcrumb.Text = text;
        _tip.SetToolTip(_lblBreadcrumb, text);
    }

    // ============================== Отметка файлов и папок ==============================

    private void OnItemChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_updatingChecks) return;
        switch (e.Item.Tag)
        {
            case SourceRowTag sourceTag:
                if (e.Item.Checked) AddSourceSelection(sourceTag.Info);
                else RemoveSourceSelection(sourceTag.Info);
                break;
            case ItemRowTag { Item: var item }:
                if (e.Item.Checked) AddItemSelection(item);
                else RemoveItemSelection(item);
                break;
            default:
                return;
        }
        UpdateSelectionSummary();
    }

    private void AddSourceSelection(SourceRowInfo info)
    {
        foreach (var item in info.Items) _checkedKeys.Add(item.Key);
    }

    private void RemoveSourceSelection(SourceRowInfo info)
    {
        foreach (var item in info.Items) _checkedKeys.Remove(item.Key);
    }

    private void AddItemSelection(BackupContentItem item)
    {
        if (!item.IsDirectory)
        {
            _checkedKeys.Add(item.Key);
            return;
        }
        if (_itemsBySource.TryGetValue(item.SourceId, out var items))
        {
            foreach (var child in items)
            {
                if (IsInSubtree(child, item.SourceId, item.RelativePath)) _checkedKeys.Add(child.Key);
            }
        }
    }

    private void RemoveItemSelection(BackupContentItem item)
    {
        if (item.IsDirectory && _itemsBySource.TryGetValue(item.SourceId, out var items))
        {
            foreach (var child in items)
            {
                if (IsInSubtree(child, item.SourceId, item.RelativePath)) _checkedKeys.Remove(child.Key);
            }
        }
        else
        {
            _checkedKeys.Remove(item.Key);
        }
        RemoveAncestorDirectoryKeys(item.SourceId, item.RelativePath);
    }

    private void RemoveAncestorDirectoryKeys(string sourceId, string relativePath)
    {
        var parent = ParentRelative(relativePath);
        while (parent.Length > 0)
        {
            _checkedKeys.Remove(ChainHelper.MakeKey(sourceId, parent));
            parent = ParentRelative(parent);
        }
    }

    private void SelectAllInCurrentFolder()
    {
        if (_currentSourceId == null)
        {
            foreach (var info in _sourceRows.Values) AddSourceSelection(info);
        }
        else if (_itemsBySource.TryGetValue(_currentSourceId, out var items))
        {
            foreach (var item in items)
            {
                if (IsInSubtree(item, _currentSourceId, _currentRelative)) _checkedKeys.Add(item.Key);
            }
        }
        SyncVisibleChecks();
        UpdateSelectionSummary();
    }

    private void ClearSelectionInCurrentFolder()
    {
        if (_currentSourceId == null)
        {
            _checkedKeys.Clear();
        }
        else if (_itemsBySource.TryGetValue(_currentSourceId, out var items))
        {
            foreach (var item in items)
            {
                if (IsInSubtree(item, _currentSourceId, _currentRelative)) _checkedKeys.Remove(item.Key);
            }
            RemoveAncestorDirectoryKeys(_currentSourceId, _currentRelative);
        }
        SyncVisibleChecks();
        UpdateSelectionSummary();
    }

    private void SyncVisibleChecks()
    {
        _updatingChecks = true;
        try
        {
            foreach (ListViewItem row in _list.Items)
            {
                row.Checked = row.Tag switch
                {
                    SourceRowTag sourceTag => IsSourceFullySelected(sourceTag.Info),
                    ItemRowTag { Item: var item } => _checkedKeys.Contains(item.Key),
                    _ => false
                };
            }
        }
        finally
        {
            _updatingChecks = false;
        }
    }

    private void UpdateSelectionSummary()
    {
        var files = 0;
        var directories = 0;
        long bytes = 0;
        foreach (var item in _listing.Items)
        {
            if (!_checkedKeys.Contains(item.Key)) continue;
            if (item.IsDirectory) directories++;
            else
            {
                files++;
                bytes += Math.Max(0, item.Length);
            }
        }

        _selectedFiles = files;
        _selectedDirectories = directories;
        _selectedBytes = bytes;

        if (files + directories == 0)
        {
            _lblSummary.Text = "Ничего не выбрано";
            _lblSummary.ForeColor = UiTheme.TextMuted;
            _tip.SetToolTip(_lblSummary, "Отметьте флажками файлы или папки в списке слева.");
        }
        else
        {
            _lblSummary.Text = $"Файлов: {files:N0} · папок: {directories:N0} · {FileSystemUtil.FormatBytes(bytes)}";
            _lblSummary.ForeColor = UiTheme.Accent;
            _tip.SetToolTip(_lblSummary, $"{files} {UiText.FilesWord(files)}, {directories} {FoldersWord(directories)}, объём {FileSystemUtil.FormatBytes(bytes)}");
        }
        UpdateRestoreEnabled();
    }

    // ============================== Сведения и назначение ==============================

    private (int Files, int Directories, long Bytes) GetFolderAggregate(BackupContentItem folder)
    {
        var files = 0;
        var directories = 0;
        long bytes = 0;
        if (_itemsBySource.TryGetValue(folder.SourceId, out var items))
        {
            foreach (var item in items)
            {
                if (!IsInSubtree(item, folder.SourceId, folder.RelativePath)) continue;
                if (string.Equals(item.RelativePath, folder.RelativePath, StringComparison.OrdinalIgnoreCase)) continue;
                if (item.IsDirectory) directories++;
                else
                {
                    files++;
                    bytes += Math.Max(0, item.Length);
                }
            }
        }
        return (files, directories, bytes);
    }

    private void UpdateDetails()
    {
        if (_list.SelectedItems.Count == 0)
        {
            _lblDetailName.Text = "Строка не выбрана";
            _lblDetailKind.Text = "Выберите строку в списке";
            _lblDetailModified.Text = string.Empty;
            _lblDetailPath.Text = string.Empty;
            _tip.SetToolTip(_lblDetailName, string.Empty);
            _tip.SetToolTip(_lblDetailPath, string.Empty);
            return;
        }

        var tag = _list.SelectedItems[0].Tag;
        if (tag is SourceRowTag sourceTag)
        {
            var info = sourceTag.Info;
            var fullPath = info.Source.Root;
            _lblDetailName.Text = fullPath;
            _lblDetailKind.Text = $"Источник · {info.Files:N0} {UiText.FilesWord(info.Files)}, {info.Directories:N0} {FoldersWord(info.Directories)} · {FileSystemUtil.FormatBytes(info.Bytes)}";
            _lblDetailModified.Text = string.Empty;
            _lblDetailPath.Text = "Дважды щёлкните, чтобы открыть содержимое источника.";
            _tip.SetToolTip(_lblDetailName, fullPath);
            _tip.SetToolTip(_lblDetailPath, fullPath);
        }
        else if (tag is ItemRowTag { Item: var item })
        {
            var fullPath = CombineVirtual(item.SourceRoot, item.RelativePath);
            _lblDetailName.Text = LeafName(item.RelativePath);
            if (item.IsDirectory)
            {
                var agg = GetFolderAggregate(item);
                _lblDetailKind.Text = $"Папка · {agg.Files:N0} {UiText.FilesWord(agg.Files)}, {agg.Directories:N0} {FoldersWord(agg.Directories)} · {FileSystemUtil.FormatBytes(agg.Bytes)}";
            }
            else
            {
                _lblDetailKind.Text = $"Файл · {FileSystemUtil.FormatBytes(item.Length)}";
            }
            _lblDetailModified.Text = item.LastWriteUtc.HasValue ? "Изменён: " + UiText.FormatDateTime(item.LastWriteUtc.Value) : string.Empty;
            _lblDetailPath.Text = fullPath;
            _tip.SetToolTip(_lblDetailName, fullPath);
            _tip.SetToolTip(_lblDetailPath, fullPath);
        }
    }

    private void UpdateDestinationUi()
    {
        var alternate = _rbAlternate.Checked;
        _txtTarget.Enabled = alternate;
        _btnBrowse.Enabled = alternate;
        _lblDestInfo.ForeColor = alternate ? UiTheme.TextSecondary : UiTheme.Warning;
        _lblDestInfo.Text = alternate
            ? "Отмеченные файлы и папки будут развёрнуты в отдельную папку с сохранением структуры источников. Посторонние файлы в целевой папке не удаляются."
            : "Будут восстановлены только отмеченные элементы. В исходных папках они перезапишут файлы с теми же именами; остальные файлы не затрагиваются.";
        UpdateRestoreEnabled();
    }

    private void UpdateRestoreEnabled()
    {
        if (_btnRestore == null) return;
        var hasSelection = _selectedFiles + _selectedDirectories > 0;
        var targetOk = _rbOriginal.Checked || !string.IsNullOrWhiteSpace(_txtTarget.Text);
        _btnRestore.Enabled = hasSelection && targetOk;
    }

    private void BrowseTarget()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку для выборочного восстановления",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (Directory.Exists(PathUtil.Ext(_txtTarget.Text.Trim()))) dialog.InitialDirectory = _txtTarget.Text.Trim();
        if (dialog.ShowDialog(this) == DialogResult.OK) _txtTarget.Text = dialog.SelectedPath;
    }

    private void ConfirmSelection()
    {
        if (_selectedFiles + _selectedDirectories == 0 || _checkedKeys.Count == 0)
        {
            MessageBox.Show(this, "Отметьте флажками хотя бы один файл или папку для восстановления.", "Выборочное восстановление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        RestoreOptions options;
        if (_rbAlternate.Checked)
        {
            var target = _txtTarget.Text.Trim();
            if (target.Length == 0)
            {
                MessageBox.Show(this, "Укажите папку для восстановления.", "Выборочное восстановление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                target = PathUtil.NormalizePath(target);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Некорректный путь: " + ex.Message, "Выборочное восстановление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            options = new RestoreOptions
            {
                Mode = RestoreMode.AlternateFolder,
                TargetFolder = target,
                SelectedKeys = _checkedKeys.ToList()
            };
        }
        else
        {
            options = new RestoreOptions
            {
                Mode = RestoreMode.OriginalLocations,
                SelectedKeys = _checkedKeys.ToList()
            };
        }

        ResultRequest = new SelectiveRestoreRequest
        {
            SetId = _setId,
            Options = options,
            SelectedFiles = _selectedFiles,
            SelectedDirectories = _selectedDirectories,
            SelectedBytes = _selectedBytes
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}
