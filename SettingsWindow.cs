using System.Text.Json;
using UiTimer = System.Windows.Forms.Timer;

namespace NeoHaptics;

internal sealed class SettingsWindow : Form
{
    private const int SaveDelayMs = 350;
    private static readonly string[] LanguageModes = ["system", "zh", "en"];
    private readonly string _path;
    private readonly VibrationPreview _preview;
    private readonly Dictionary<Strength, int> _pending = [];
    private readonly List<StrengthRow> _rows = [];
    private readonly UiTimer _saveTimer = new() { Interval = SaveDelayMs };
    private readonly Label _connection = new() { AutoSize = true, Margin = new(0, 0, 0, 8) };
    private readonly CheckBox _testEnabled = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(0, 0, 4, 0) };
    private readonly Label _testHint = new() { AutoSize = true, Margin = new(0, 0, 0, 9), ForeColor = SystemColors.GrayText };
    private readonly TrackBar _testSlider;
    private readonly NumericUpDown _testNumber;
    private readonly Label _testUnit;
    private readonly Label _saved = new() { AutoSize = true, Margin = new(0, 9, 0, 0), ForeColor = SystemColors.GrayText };
    private readonly Label _languageLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(0, 2, 8, 0) };
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Margin = new(0, 2, 8, 0) };
    private readonly Button _restore = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right, Margin = new(0) };
    private readonly Button _about = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right, Margin = new(8, 0, 0, 0) };
    private TrayStatus _lastStatus = new(false, false, false, false, 0);
    private Notice _notice;
    private string _lastJson;
    private string? _pendingLanguage;
    private bool _updating;
    private bool _updatingPreview;
    private bool _allowClose;
    private enum Notice { Hint, Saving, Saved, Loaded, Restored, ReadError, SaveError, RestoreError }

    public SettingsWindow(string path, Settings settings, string json, VibrationPreview preview)
    {
        _path = path;
        _preview = preview;
        _lastJson = json;
        Texts = new(settings.UiLanguage);
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new(616, 484);
        BackColor = SystemColors.Window;

        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 4, Padding = new(18, 16, 18, 13)
        };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 155));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 87));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 28));
        Controls.Add(layout);
        AddFullRow(layout, _connection);
        (_testSlider, _testNumber, _testUnit) = AddValueRow(layout, _testEnabled);
        AddFullRow(layout, _testHint);
        foreach (Strength item in Enum.GetValues<Strength>())
        {
            AddStrength(layout, item);
        }
        var options = new TableLayoutPanel { AutoSize = true, ColumnCount = 5, Dock = DockStyle.Top, Margin = new(0, 7, 0, 0) };
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.ColumnStyles.Add(new(SizeType.Percent, 100));
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.ColumnStyles.Add(new(SizeType.AutoSize));
        options.Controls.Add(_languageLabel, 0, 0);
        options.Controls.Add(_language, 1, 0);
        options.Controls.Add(_restore, 3, 0);
        options.Controls.Add(_about, 4, 0);
        AddFullRow(layout, options);
        AddFullRow(layout, _saved);
        _restore.Click += (_, _) => Persist(restore: true);
        _about.Click += (_, _) => OpenAbout();
        _language.SelectedIndexChanged += (_, _) => ChangeLanguage();
        _testEnabled.CheckedChanged += (_, _) => TogglePreview();
        _testSlider.ValueChanged += (_, _) => PlayPreview(_testSlider.Value);
        _testSlider.MouseUp += (_, _) => PlayPreview(_testSlider.Value);
        _testNumber.ValueChanged += (_, _) => PlayPreview((int)_testNumber.Value);
        _saveTimer.Tick += (_, _) => SavePending();
        Apply(settings);
        TogglePreview();
    }

    internal UiText Texts { get; private set; }
    public event Action? DisplayLanguageChanged;

    public void OpenAbout()
    {
        using var about = new AboutWindow(Texts) { Icon = Icon };
        if (Visible)
        {
            StopPreview();
            about.ShowDialog(this);
        }
        else
        {
            about.StartPosition = FormStartPosition.CenterScreen;
            about.ShowDialog();
        }
    }

    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    public void StopPreview() => _testEnabled.Checked = false;

    public void ShowStatus(TrayStatus status)
    {
        _lastStatus = status;
        _connection.Text = Texts.Describe(status);
        _connection.ForeColor = status.Failure is null ? SystemColors.WindowText : Color.Firebrick;
    }

    public void RefreshSettings()
    {
        if (_pending.Count > 0 || _pendingLanguage is not null)
        {
            return;
        }
        try
        {
            string json = File.ReadAllText(_path);
            if (json != _lastJson)
            {
                Apply(Settings.Parse(json));
                _lastJson = json;
                ShowNotice(Notice.Loaded);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ShowNotice(Notice.ReadError);
        }
    }

    public bool SavePending() => Persist(restore: false);

    private bool Persist(bool restore)
    {
        _saveTimer.Stop();
        if (!restore && _pending.Count == 0 && _pendingLanguage is null)
        {
            return true;
        }
        try
        {
            string saved = StrengthSettings.Save(_path, original => restore
                ? RestoreProfile(original) : StrengthSettings.Replace(original, _pending, _pendingLanguage));
            _lastJson = saved;
            _pending.Clear();
            _pendingLanguage = null;
            Apply(Settings.Parse(saved));
            ShowNotice(restore ? Notice.Restored : Notice.Saved);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            ShowNotice(restore ? Notice.RestoreError : Notice.SaveError);
            if (_pending.Count > 0 || _pendingLanguage is not null)
            {
                _saveTimer.Interval = 1000;
                _saveTimer.Start();
            }
            return false;
        }
    }

    private string RestoreProfile(string original)
    {
        string defaults = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-tuning.json"));
        try
        {
            return StrengthSettings.RestoreTuning(original, defaults, _pendingLanguage);
        }
        catch (Exception ex) when (original != _lastJson && ex is (JsonException or InvalidDataException))
        {
            return StrengthSettings.RestoreTuning(_lastJson, defaults, _pendingLanguage);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        StopPreview();
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            SavePending();
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _saveTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private void AddStrength(TableLayoutPanel layout, Strength key)
    {
        var label = new Label { Anchor = AnchorStyles.Left, AutoSize = true, Margin = new(0, 0, 6, 0) };
        (TrackBar slider, NumericUpDown number, Label unit) = AddValueRow(layout, label);
        var row = new StrengthRow(key, label, slider, number, unit);
        _rows.Add(row);
        slider.ValueChanged += (_, _) => Changed(row, slider.Value);
        number.ValueChanged += (_, _) => Changed(row, (int)number.Value);
    }

    private static (TrackBar Slider, NumericUpDown Number, Label Unit) AddValueRow(TableLayoutPanel layout, Control label)
    {
        var slider = new TrackBar
        {
            Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, AutoSize = false, Height = 27,
            Dock = DockStyle.Fill, LargeChange = 5, Margin = new(0, 5, 8, 5)
        };
        var number = new NumericUpDown
        {
            Minimum = 0, Maximum = 100, TextAlign = HorizontalAlignment.Right,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new(0)
        };
        var unit = new Label { Text = "%", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(4, 0, 0, 0) };
        int rowIndex = layout.RowCount++;
        layout.RowStyles.Add(new(SizeType.Absolute, 38));
        layout.Controls.Add(label, 0, rowIndex);
        layout.Controls.Add(slider, 1, rowIndex);
        layout.Controls.Add(number, 2, rowIndex);
        layout.Controls.Add(unit, 3, rowIndex);
        return (slider, number, unit);
    }

    private static void AddFullRow(TableLayoutPanel layout, Control control)
    {
        int row = layout.RowCount++;
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(control, 0, row);
        layout.SetColumnSpan(control, 4);
    }

    private void Changed(StrengthRow row, int value)
    {
        if (_updating || _testEnabled.Checked)
        {
            return;
        }
        _updating = true;
        row.Slider.Value = value;
        row.Number.Value = value;
        _updating = false;
        _pending[row.Key] = value;
        ScheduleSave();
    }

    private void TogglePreview()
    {
        bool enabled = _testEnabled.Checked;
        _preview.SetEnabled(enabled);
        _updatingPreview = true;
        _testSlider.Value = 0;
        _testNumber.Value = 0;
        _updatingPreview = false;
        _testSlider.Enabled = _testNumber.Enabled = _testUnit.Enabled = enabled;
        _restore.Enabled = !enabled;
        foreach (StrengthRow row in _rows)
        {
            row.Label.Enabled = row.Slider.Enabled = row.Number.Enabled = row.Unit.Enabled = !enabled;
        }
        _testHint.Text = Texts.TestHint(enabled);
    }

    private void PlayPreview(int percent)
    {
        if (_updatingPreview || !_testEnabled.Checked)
        {
            return;
        }
        _updatingPreview = true;
        _testSlider.Value = percent;
        _testNumber.Value = percent;
        _updatingPreview = false;
        _preview.Play(percent, Environment.TickCount64);
    }

    private void ChangeLanguage()
    {
        if (_updating || _language.SelectedIndex < 0)
        {
            return;
        }
        _pendingLanguage = LanguageModes[_language.SelectedIndex];
        _updating = true;
        SetLanguage(_pendingLanguage);
        _updating = false;
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        ShowNotice(Notice.Saving);
        _saveTimer.Stop();
        _saveTimer.Interval = SaveDelayMs;
        _saveTimer.Start();
    }

    private void Apply(Settings settings)
    {
        _updating = true;
        foreach (StrengthRow row in _rows)
        {
            int percent = (int)Math.Round(StrengthSettings.Read(settings, row.Key), MidpointRounding.AwayFromZero);
            row.Slider.Value = percent;
            row.Number.Value = percent;
        }
        SetLanguage(settings.UiLanguage);
        _updating = false;
    }

    private void SetLanguage(string mode)
    {
        bool changed = Texts.Mode != mode;
        Texts = new(mode);
        Text = Texts.Title;
        _testEnabled.Text = Texts.TestVibration;
        _testSlider.AccessibleName = Texts.TestStrength;
        _testNumber.AccessibleName = Texts.TestStrength + Texts.Choose("百分比", " percentage");
        _testHint.Text = Texts.TestHint(_testEnabled.Checked);
        _languageLabel.Text = Texts.Language;
        _language.AccessibleName = Texts.Language;
        _restore.Text = Texts.Restore;
        _about.Text = Texts.About;
        _language.Items.Clear();
        _language.Items.AddRange([Texts.FollowSystem, "中文", "English"]);
        _language.SelectedIndex = Array.IndexOf(LanguageModes, mode);
        foreach (StrengthRow row in _rows)
        {
            string label = Texts.StrengthLabel(row.Key);
            row.Label.Text = label;
            row.Slider.AccessibleName = label;
            row.Number.AccessibleName = label + Texts.Choose("百分比", " percentage");
        }
        ShowStatus(_lastStatus);
        ShowNotice(_notice);
        if (changed)
        {
            DisplayLanguageChanged?.Invoke();
        }
    }

    private void ShowNotice(Notice notice)
    {
        _notice = notice;
        _saved.Text = notice switch
        {
            Notice.Saving => Texts.Saving,
            Notice.Saved => Texts.Saved,
            Notice.Loaded => Texts.Loaded,
            Notice.Restored => Texts.Restored,
            Notice.ReadError => Texts.ReadError,
            Notice.SaveError => Texts.SaveError,
            Notice.RestoreError => Texts.RestoreError,
            _ => Texts.Hint
        };
        _saved.ForeColor = notice is Notice.ReadError or Notice.SaveError or Notice.RestoreError
            ? Color.Firebrick : SystemColors.GrayText;
    }

    private sealed record StrengthRow(Strength Key, Label Label, TrackBar Slider, NumericUpDown Number, Label Unit);
}
