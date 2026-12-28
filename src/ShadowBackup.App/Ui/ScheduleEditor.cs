using System.Globalization;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

/// <summary>Редактор расписания: ежедневно, по дням недели или ежемесячно + время и предпросмотр ближайших запусков.</summary>
internal sealed class ScheduleEditor : UserControl
{
    private static readonly DayOfWeek[] WeekOrder =
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    };

    private readonly CheckBox _checkEnabled;
    private readonly Label _lblFrequency;
    private readonly ComboBox _cmbFrequency;
    private readonly Label _lblTime;
    private readonly DateTimePicker _dtpTime;
    private readonly Label _lblDaily;
    private readonly Label _lblWeekdays;
    private readonly CheckBox[] _dayChecks;
    private readonly Label _lblDay;
    private readonly NumericUpDown _numDay;
    private readonly Label _lblDayHint;
    private readonly Label _lblPreview;
    private bool _loading;

    public event EventHandler? ScheduleChanged;

    public string EnabledText
    {
        get => _checkEnabled.Text;
        set => _checkEnabled.Text = value;
    }

    public ScheduleEditor()
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        BackColor = UiTheme.Page;
        Size = new Size(832, 170);
        Font = UiTheme.Font(9.5f);

        _checkEnabled = new CheckBox
        {
            AutoSize = true,
            Location = new Point(0, 0),
            Text = "Выполнять по расписанию",
            Font = UiTheme.Font(9.75f, FontStyle.Bold),
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Page,
            UseVisualStyleBackColor = false
        };

        _lblFrequency = MakeLabel("Периодичность", 0, 36);
        _cmbFrequency = new ComboBox
        {
            Location = new Point(0, 56),
            Size = new Size(226, 28),
            Font = UiTheme.Font(9.75f)
        };
        _cmbFrequency.Items.AddRange(new object[] { "Ежедневно", "По дням недели", "Ежемесячно" });
        UiTheme.StyleComboBox(_cmbFrequency);

        _lblTime = MakeLabel("Время запуска", 250, 36);
        _dtpTime = new DateTimePicker
        {
            Location = new Point(250, 55),
            Size = new Size(96, 28),
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "HH:mm",
            ShowUpDown = true,
            Font = UiTheme.Font(9.75f),
            Value = DateTime.Today.AddHours(3)
        };

        _lblDaily = new Label
        {
            AutoSize = true,
            Location = new Point(366, 61),
            Text = "каждый день",
            Font = UiTheme.Font(9.25f),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Page
        };

        _lblWeekdays = new Label
        {
            AutoSize = true,
            Location = new Point(0, 93),
            Text = "Дни недели:",
            Font = UiTheme.Font(9.25f),
            ForeColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Page
        };
        _dayChecks = new CheckBox[7];
        for (var i = 0; i < 7; i++)
        {
            _dayChecks[i] = new CheckBox
            {
                AutoSize = true,
                Location = new Point(96 + i * 46, 91),
                Text = UiText.WeekdayShort(WeekOrder[i]),
                Font = UiTheme.Font(9.25f),
                ForeColor = UiTheme.Text,
                BackColor = UiTheme.Page,
                UseVisualStyleBackColor = false,
                Tag = WeekOrder[i]
            };
            _dayChecks[i].CheckedChanged += OnAnyChanged;
        }

        _lblDay = new Label
        {
            AutoSize = true,
            Location = new Point(0, 94),
            Text = "День месяца:",
            Font = UiTheme.Font(9.25f),
            ForeColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Page
        };
        _numDay = new NumericUpDown
        {
            Location = new Point(112, 90),
            Size = new Size(70, 28),
            Minimum = 1,
            Maximum = 28,
            Value = 1,
            Font = UiTheme.Font(9.75f)
        };
        _lblDayHint = new Label
        {
            AutoSize = true,
            Location = new Point(192, 94),
            Text = "с 1 по 28 число (есть в любом месяце)",
            Font = UiTheme.Font(8.75f),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Page
        };

        _lblPreview = new Label
        {
            Location = new Point(0, 132),
            Size = new Size(832, 36),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
            Font = UiTheme.Font(8.75f),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Page
        };

        Controls.AddRange(new Control[]
        {
            _checkEnabled, _lblFrequency, _cmbFrequency, _lblTime, _dtpTime, _lblDaily,
            _lblWeekdays, _lblDay, _numDay, _lblDayHint, _lblPreview
        });
        Controls.AddRange(_dayChecks);

        _checkEnabled.CheckedChanged += OnAnyChanged;
        _cmbFrequency.SelectedIndexChanged += OnAnyChanged;
        _dtpTime.ValueChanged += OnAnyChanged;
        _numDay.ValueChanged += OnAnyChanged;

        _loading = true;
        SetSchedule(new ScheduleConfig { Enabled = true, Frequency = ScheduleFrequency.Daily, Time = "03:00" });
        _loading = false;
        // SetSchedule вызывает обработчики, пока _loading = true; после снятия флага обновим состояние.
        UpdateDynamicRow();
        UpdatePreview();
    }

    private static Label MakeLabel(string text, int x, int y) => new()
    {
        AutoSize = true,
        Location = new Point(x, y),
        Text = text,
        Font = UiTheme.Font(8.75f),
        ForeColor = UiTheme.TextMuted,
        BackColor = UiTheme.Page
    };

    public void SetSchedule(ScheduleConfig schedule)
    {
        var previous = _loading;
        _loading = true;
        try
        {
            _checkEnabled.Checked = schedule.Enabled;
            _cmbFrequency.SelectedIndex = schedule.Frequency switch
            {
                ScheduleFrequency.Weekly => 1,
                ScheduleFrequency.Monthly => 2,
                _ => 0
            };

            var time = ScheduleCalculator.TryParseTime(schedule.Time, out var ts) ? ts : TimeSpan.FromHours(3);
            _dtpTime.Value = DateTime.Today.AddHours(time.Hours).AddMinutes(time.Minutes);

            var days = schedule.DaysOfWeek?.ToHashSet() ?? new HashSet<DayOfWeek>();
            foreach (var check in _dayChecks)
                check.Checked = days.Contains((DayOfWeek)check.Tag!);

            _numDay.Value = Math.Clamp(schedule.DayOfMonth, 1, 28);
        }
        finally
        {
            _loading = previous;
        }
        UpdateDynamicRow();
        UpdatePreview();
    }

    public ScheduleConfig GetSchedule()
    {
        return new ScheduleConfig
        {
            Enabled = _checkEnabled.Checked,
            Frequency = _cmbFrequency.SelectedIndex switch
            {
                1 => ScheduleFrequency.Weekly,
                2 => ScheduleFrequency.Monthly,
                _ => ScheduleFrequency.Daily
            },
            Time = _dtpTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture),
            DaysOfWeek = _dayChecks.Where(c => c.Checked).Select(c => (DayOfWeek)c.Tag!).ToList(),
            DayOfMonth = (int)_numDay.Value
        };
    }

    private void OnAnyChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        UpdateDynamicRow();
        UpdatePreview();
        ScheduleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateDynamicRow()
    {
        var frequency = _cmbFrequency.SelectedIndex;
        var enabled = _checkEnabled.Checked;

        _lblFrequency.Enabled = enabled;
        _cmbFrequency.Enabled = enabled;
        _lblTime.Enabled = enabled;
        _dtpTime.Enabled = enabled;
        _lblDaily.Enabled = enabled;
        _lblWeekdays.Enabled = enabled;
        _lblDay.Enabled = enabled;
        _numDay.Enabled = enabled;
        _lblDayHint.Enabled = enabled;
        foreach (var day in _dayChecks) day.Enabled = enabled;

        _lblDaily.Visible = frequency == 0;
        _lblWeekdays.Visible = frequency == 1;
        _lblDay.Visible = frequency == 2;
        _numDay.Visible = frequency == 2;
        _lblDayHint.Visible = frequency == 2;
        foreach (var day in _dayChecks) day.Visible = frequency == 1;
    }

    private void UpdatePreview()
    {
        if (_loading) return;
        var schedule = GetSchedule();
        _lblPreview.Text = UiText.SchedulePreview(schedule);
        _lblPreview.ForeColor = schedule.Enabled ? UiTheme.TextSecondary : UiTheme.TextMuted;
    }
}
