using ShadowBackup.Core.Models;

namespace ShadowBackup.App.Ui;

/// <summary>Общие настройки программы: уведомления, подсказка при сворачивании, запуск в трее.</summary>
internal sealed class SettingsForm : Form
{
    private readonly CheckBox _chkNotify;
    private readonly CheckBox _chkMinimizeHint;
    private readonly CheckBox _chkStartMinimized;

    public AppSettings? ResultSettings { get; private set; }

    public SettingsForm(AppSettings current)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Text = "Настройки программы — ShadowBackup";
        ClientSize = new Size(640, 488);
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
            AutoSize = true, Location = new Point(24, 42), Text = "Работа в трее, подсказки и уведомления",
            Font = UiTheme.Font(9f), ForeColor = Color.FromArgb(148, 163, 184), BackColor = UiTheme.Sidebar
        };
        header.Controls.Add(title);
        header.Controls.Add(subtitle);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Padding = new Padding(24, 18, 24, 10), Size = new Size(640, 352) };
        var content = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Page, Size = new Size(592, 324) };
        body.Controls.Add(content);

        content.Controls.Add(new Label
        {
            AutoSize = true, Location = new Point(0, 0), Text = "Поведение и уведомления",
            Font = UiTheme.Font(10.5f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = UiTheme.Page
        });

        _chkNotify = MakeCheckBox("Показывать уведомления о завершении копирования и ошибках", 38, current.NotifyOnCompletion);
        _chkMinimizeHint = MakeCheckBox("Показывать подсказку при сворачивании окна в трей", 74, current.MinimizeHint);
        _chkStartMinimized = MakeCheckBox("Запускать программу свёрнутой в трей", 110, current.StartMinimized);
        content.Controls.Add(_chkNotify);
        content.Controls.Add(_chkMinimizeHint);
        content.Controls.Add(_chkStartMinimized);

        content.Controls.Add(new Label
        {
            Location = new Point(24, 136), Size = new Size(568, 20),
            Text = "При следующем запуске окно сразу скроется, а значок останется в области уведомлений.",
            Font = UiTheme.Font(8.5f), ForeColor = UiTheme.TextMuted, BackColor = UiTheme.Page
        });

        var info = new CardPanel { Location = new Point(0, 176), Size = new Size(592, 142) };
        var infoTitle = new Label
        {
            AutoSize = true, Location = new Point(16, 13), Text = "Работа в трее",
            Font = UiTheme.Font(9.75f, FontStyle.Bold), ForeColor = UiTheme.Text, BackColor = Color.White
        };
        var infoBody = new Label
        {
            Location = new Point(16, 40), Size = new Size(560, 94),
            Font = UiTheme.Font(8.75f), ForeColor = UiTheme.TextSecondary, BackColor = Color.White,
            Text = "•  Кнопка закрытия окна и Alt+F4 сворачивают ShadowBackup в область уведомлений — копирование продолжается.\r\n" +
                   "•  Двойной щелчок по значку в трее или «Развернуть программу» в меню значка открывает окно.\r\n" +
                   "•  «Настройки программы» в меню значка открывает этот диалог.\r\n" +
                   "•  Полный выход — «Выход из программы»; при выполняющейся операции программа попросит подтверждение."
        };
        info.Controls.Add(infoTitle);
        info.Controls.Add(infoBody);
        content.Controls.Add(info);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Color.White, Size = new Size(640, 62) };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var btnSave = new RoundedButton(ButtonKind.Primary, "Сохранить", 140, 36)
        {
            Location = new Point(640 - 24 - 140, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var btnCancel = new RoundedButton(ButtonKind.Secondary, "Отмена", 108, 36)
        {
            Location = new Point(640 - 24 - 140 - 10 - 108, 13), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            DialogResult = DialogResult.Cancel
        };
        btnSave.Click += (_, _) => Save();
        footer.Controls.Add(btnCancel);
        footer.Controls.Add(btnSave);
        CancelButton = btnCancel;

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);
    }

    private static CheckBox MakeCheckBox(string text, int y, bool isChecked) => new()
    {
        AutoSize = true, Location = new Point(0, y), Text = text, Checked = isChecked,
        Font = UiTheme.Font(9.5f), ForeColor = UiTheme.Text, BackColor = UiTheme.Page, UseVisualStyleBackColor = false
    };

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
