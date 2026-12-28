using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

internal sealed class RestoreForm : Form
{
    private sealed class BackupChoice
    {
        public BackupSetInfo Set { get; init; } = null!;
        public string Display { get; init; } = string.Empty;
        public override string ToString() => Display;
    }

    private readonly BackupJob _job;
    private readonly BackupCatalog _catalog;
    private readonly string _root;
    private readonly CatalogStore _store = new();

    private ComboBox _cmbBackups = null!;
    private Label _lblChain = null!;
    private RadioButton _rbOriginal = null!;
    private RadioButton _rbAlternate = null!;
    private Label _lblOriginalRoots = null!;
    private TextBox _txtTarget = null!;
    private RoundedButton _btnBrowse = null!;
    private Label _lblInfo = null!;
    private RoundedButton _btnRestore = null!;
    private bool _chainValid;

    public RestoreOptions? ResultOptions { get; private set; }

    public RestoreForm(BackupJob job, BackupCatalog catalog, string root, string? preselectSetId)
    {
        _job = job;
        _catalog = catalog;
        _root = root;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "Восстановление — ShadowBackup";
        ClientSize = new Size(684, 566);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiTheme.Page;
        Font = UiTheme.Font(9.5f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        BuildUi();

        var ordered = ChainHelper.OrderAscending(catalog.Sets).AsEnumerable().Reverse().ToList();
        foreach (var set in ordered)
        {
            _cmbBackups.Items.Add(new BackupChoice
            {
                Set = set,
                Display = $"{UiText.FormatDateTime(set.CreatedUtc)}  ·  {UiText.TypeName(set.Type)}  ·  {set.TotalFiles} {UiText.FilesWord(set.TotalFiles)}"
            });
        }

        if (!string.IsNullOrEmpty(preselectSetId))
        {
            for (var i = 0; i < _cmbBackups.Items.Count; i++)
            {
                if (_cmbBackups.Items[i] is BackupChoice c && string.Equals(c.Set.Id, preselectSetId, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbBackups.SelectedIndex = i;
                    break;
                }
            }
        }
        if (_cmbBackups.SelectedIndex < 0 && _cmbBackups.Items.Count > 0) _cmbBackups.SelectedIndex = 0;

        _cmbBackups.SelectedIndexChanged += (_, _) => RefreshSelected();
        _rbOriginal.CheckedChanged += (_, _) => UpdateModeUi();
        _txtTarget.TextChanged += (_, _) => UpdateRestoreEnabled();
        RefreshSelected();
        UpdateModeUi();
    }

    private void BuildUi()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = UiTheme.Sidebar };
        var title = new Label
        {
            AutoSize = true, Location = new Point(24, 13), Text = "Восстановление из резервной копии",
            Font = UiTheme.Font(14f, FontStyle.Bold), ForeColor = Color.White, BackColor = UiTheme.Sidebar
        };
        var subtitle = new Label
        {
            AutoSize = true, Location = new Point(24, 42), Text = "Задание «" + _job.Name + "»",
            Font = UiTheme.Font(9f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar,
            AutoEllipsis = true, Size = new Size(640, 20)
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 16, 24, 10), Size = new Size(684, 430) };
        var content = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(636, 404) };
        body.Controls.Add(content);

        content.Controls.Add(new Label { AutoSize = true, Location = new Point(0, 0), Text = "Резервная копия", Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page });
        _cmbBackups = new ComboBox
        {
            Location = new Point(0, 20), Size = new Size(636, 28),
            Font = UiTheme.Font(9.75f),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        UiTheme.StyleComboBox(_cmbBackups);
        content.Controls.Add(_cmbBackups);

        _lblChain = new Label
        {
            Location = new Point(0, 54), Size = new Size(636, 34), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = UiTheme.Page
        };
        content.Controls.Add(_lblChain);

        content.Controls.Add(new Label { AutoSize = true, Location = new Point(0, 98), Text = "Куда восстанавливать", Font = UiTheme.Font(10.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page });

        _rbOriginal = new RadioButton
        {
            AutoSize = true, Location = new Point(0, 124), Text = "В исходные папки", Checked = true,
            Font = UiTheme.Font(9.75f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        content.Controls.Add(_rbOriginal);

        _lblOriginalRoots = new Label
        {
            Location = new Point(22, 149), Size = new Size(614, 36), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page, AutoEllipsis = true
        };
        content.Controls.Add(_lblOriginalRoots);

        _rbAlternate = new RadioButton
        {
            AutoSize = true, Location = new Point(0, 192), Text = "В указанную папку (не изменяя исходные файлы)",
            Font = UiTheme.Font(9.75f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
        };
        content.Controls.Add(_rbAlternate);

        _txtTarget = new TextBox
        {
            Location = new Point(22, 217), Size = new Size(506, 28), Font = UiTheme.Font(9.75f), BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White, ForeColor = UiTheme.Text, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Enabled = false
        };
        content.Controls.Add(_txtTarget);
        _btnBrowse = new RoundedButton(ButtonKind.Secondary, "Обзор…", 96, 34)
        {
            Location = new Point(540, 214), Anchor = AnchorStyles.Top | AnchorStyles.Right, Enabled = false
        };
        _btnBrowse.Click += (_, _) => BrowseTarget();
        content.Controls.Add(_btnBrowse);

        var info = new CardPanel { Location = new Point(0, 264), Size = new Size(636, 98), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        _lblInfo = new Label
        {
            Location = new Point(16, 13), Size = new Size(604, 72), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White
        };
        info.Controls.Add(_lblInfo);
        content.Controls.Add(info);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Color.White, Size = new Size(684, 62) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        _btnRestore = new RoundedButton(ButtonKind.Primary, "Восстановить", 148, 36)
        {
            Location = new Point(684 - 24 - 148, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnCancel = new RoundedButton(ButtonKind.Secondary, "Отмена", 108, 36)
        {
            Location = new Point(684 - 24 - 148 - 10 - 108, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            DialogResult = DialogResult.Cancel
        };
        _btnRestore.Click += (_, _) => Confirm();
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(_btnRestore);
        CancelButton = btnCancel;

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);
    }

    private BackupSetInfo? SelectedSet => (_cmbBackups.SelectedItem as BackupChoice)?.Set;

    private void RefreshSelected()
    {
        var set = SelectedSet;
        _lblOriginalRoots.Text = string.Empty;
        if (set == null)
        {
            _chainValid = false;
            _lblChain.Text = "В каталоге нет резервных копий.";
            _lblChain.ForeColor = UiTheme.TextMuted;
            UpdateRestoreEnabled();
            return;
        }

        if (!ChainHelper.TryGetChain(_catalog, _root, set.Id, out var chain, out var error))
        {
            _chainValid = false;
            _lblChain.Text = "Цепочка этой копии повреждена: " + error + " Восстановление невозможно.";
            _lblChain.ForeColor = UiTheme.Danger;
            UpdateRestoreEnabled();
            return;
        }

        try
        {
            var roots = new List<string>();
            foreach (var item in chain)
            {
                var manifest = _store.LoadManifest(_root, item.Id);
                foreach (var source in manifest.Sources)
                {
                    if (!roots.Contains(source.Root, StringComparer.OrdinalIgnoreCase)) roots.Add(source.Root);
                }
            }

            _chainValid = true;
            _lblChain.ForeColor = UiTheme.TextSecondary;
            if (chain.Count == 1)
            {
                _lblChain.Text = "Полный набор: восстанавливается независимо, дополнительные копии не нужны.";
            }
            else
            {
                var types = string.Join(" → ", chain.Select(s => s.Type == BackupType.Full ? "полный" : s.Type == BackupType.Incremental ? "инкрементальный" : "дифференциальный"));
                _lblChain.Text = $"Будет применена цепочка из {chain.Count} {UiText.SetsWord(chain.Count)}: {types}.";
            }

            _lblOriginalRoots.Text = roots.Count == 0
                ? "Исходные папки не указаны в манифесте."
                : "Исходные папки: " + string.Join("; ", roots.Take(3)) + (roots.Count > 3 ? $" и ещё {roots.Count - 3}" : string.Empty);
        }
        catch (Exception ex)
        {
            _chainValid = false;
            _lblChain.Text = "Не удалось прочитать цепочку копий: " + ex.Message;
            _lblChain.ForeColor = UiTheme.Danger;
            _lblOriginalRoots.Text = string.Empty;
        }
        UpdateRestoreEnabled();
    }

    private void UpdateModeUi()
    {
        var alternate = _rbAlternate.Checked;
        _txtTarget.Enabled = alternate;
        _btnBrowse.Enabled = alternate;
        _lblInfo.ForeColor = alternate ? UiTheme.TextSecondary : UiTheme.Warning;
        _lblInfo.Text = alternate
            ? "Копия будет развёрнута в отдельную папку с подпапками по источникам. Посторонние файлы в целевой папке не удаляются; существующие файлы с совпадающими именами будут перезаписаны."
            : "Файлы будут перезаписаны в исходных папках. Файлы, созданные после выбранной копии и отсутствующие в ней, не удаляются. Действие нельзя отменить — при необходимости сначала сохраните важные данные.";
        UpdateRestoreEnabled();
    }

    private void UpdateRestoreEnabled()
    {
        var targetOk = _rbOriginal.Checked || !string.IsNullOrWhiteSpace(_txtTarget.Text);
        _btnRestore.Enabled = _chainValid && targetOk;
    }

    private void BrowseTarget()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку для восстановления",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (Directory.Exists(PathUtil.Ext(_txtTarget.Text.Trim()))) dialog.InitialDirectory = _txtTarget.Text.Trim();
        if (dialog.ShowDialog(this) == DialogResult.OK) _txtTarget.Text = dialog.SelectedPath;
    }

    private void Confirm()
    {
        if (!_chainValid || SelectedSet == null) return;
        if (_rbAlternate.Checked)
        {
            var target = _txtTarget.Text.Trim();
            if (target.Length == 0)
            {
                MessageBox.Show(this, "Укажите папку для восстановления.", "Восстановление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                target = PathUtil.NormalizePath(target);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Некорректный путь: " + ex.Message, "Восстановление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ResultOptions = new RestoreOptions { Mode = RestoreMode.AlternateFolder, TargetFolder = target };
        }
        else
        {
            ResultOptions = new RestoreOptions { Mode = RestoreMode.OriginalLocations };
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
