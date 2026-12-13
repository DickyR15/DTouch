using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App.Windows;

internal sealed class DTouchFlowWindow : Window
{
    private readonly List<DTouchFlowStep> _steps = [];
    private readonly ListBox _list = new() { MinHeight = 120 };
    private readonly ComboBox _kind = new();
    private readonly TextBox _text = new() { MaxLength = 256 };
    private readonly TextBlock _conditionHint = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBox _seconds = new() { Text = "10", MaxLength = 3 };
    private readonly CheckBox _exact = new();
    private readonly StackPanel _regionEditor = new();
    private readonly TextBlock _regionSummary = new() { TextWrapping = TextWrapping.Wrap };
    private DTouchFlowRegion? _region;
    private CancellationTokenSource? _regionRequest;
    private readonly Func<CancellationToken, Task<BitmapSource>> _captureRegion;
    private readonly Func<CancellationToken, Task<DTouchAmountSnapshot>> _reviewAmounts;
    private readonly Func<Action<string>, CancellationToken, Task>? _applyPreferred;
    private readonly TextBox _preferredTime = new() { MaxLength = 8, MinWidth = 110 };
    private readonly DatePicker _preferredDate = new();
    private readonly TextBlock _preferredCountdown = new() { FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _preferredPanel = new();
    private readonly Button _preferredArm;
    private bool _preferredRunning;
    private bool _repeatRunning;
    private readonly Func<BitmapSource, DTouchFlowRegion, int?, TimeSpan?, int, Action<int>, CancellationToken, Task>? _repeatTap;
    private BitmapSource? _repeatSnapshot;
    private DTouchFlowRegion? _repeatRegion;
    private readonly TextBox _repeatCount = new() { Text = "3", MaxLength = 2 };
    private readonly ComboBox _repeatMode = new();
    private readonly TextBox _repeatDuration = new() { Text = "60", MaxLength = 5 };
    private readonly TextBlock _repeatCountLabel = LabelFor("RepeatCount");
    private readonly TextBlock _repeatDurationLabel = LabelFor("RepeatDuration");
    private readonly TextBox _repeatInterval = new() { Text = "1000", MaxLength = 5 };
    private readonly TextBlock _repeatTarget = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _repeatPick, _repeatStart;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _edit = new();
    private readonly ListBox _executionLog = new() { MaxHeight = 100, Visibility = Visibility.Collapsed };
    private readonly TextBlock _logTitle = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 2) };
    private readonly TextBlock _previewHint = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly Button _run, _stop, _pause, _resume, _manual, _confirmTap;
    private readonly Image _targetPreview = new() { MaxHeight = 240, Visibility = Visibility.Collapsed, Stretch = System.Windows.Media.Stretch.Uniform };
    private readonly Func<bool> _current;
    private readonly Func<DTouchFlowStep, Func<string, BitmapSource, CancellationToken, Task>, CancellationToken, Task> _confirmText;
    private readonly DispatcherTimer _deviceTimer;
    private TaskCompletionSource? _tapGate;
    private bool _deviceLost;
    private readonly Func<DTouchFlowStep, CancellationToken, Task<bool>> _readText;
    private CancellationTokenSource? _request;
    private TaskCompletionSource? _manualGate, _pauseGate;
    private bool _closed;

    private static string L(string key) => LocalizationService.Get("DTouchFlow" + key);
    private static string F(string key, params object?[] args) => LocalizationService.Format("DTouchFlow" + key, args);
    private static string KindName(DTouchFlowKind kind) => L(kind.ToString());

    internal DTouchFlowWindow(Func<DTouchFlowStep, CancellationToken, Task<bool>> readText,
        Func<bool> current,
        Func<DTouchFlowStep, Func<string, BitmapSource, CancellationToken, Task>, CancellationToken, Task> confirmText,
        Func<CancellationToken, Task<BitmapSource>> captureRegion,
        Func<CancellationToken, Task<DTouchAmountSnapshot>> reviewAmounts,
        Func<Action<string>, CancellationToken, Task>? applyPreferred = null,
        Func<BitmapSource, DTouchFlowRegion, int?, TimeSpan?, int, Action<int>, CancellationToken, Task>? repeatTap = null)
    {
        _readText = readText;
        _current = current;
        _confirmText = confirmText;
        _captureRegion = captureRegion;
        _reviewAmounts = reviewAmounts;
        _applyPreferred = applyPreferred;
        _repeatTap = repeatTap;
        var initialTime = DateTime.Now.AddMinutes(1);
        _preferredDate.SelectedDate = initialTime.Date;
        _preferredTime.Text = initialTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Title = L("Title");
        Width = 660; Height = 640; MinWidth = 440; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PreviewPanelAltBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "AppFontFamily");

        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        var header = new TextBlock { Text = L("Help"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        foreach (var value in Enum.GetValues<DTouchFlowKind>())
            _kind.Items.Add(new ComboBoxItem { Content = KindName(value), Tag = value });
        _kind.SelectedIndex = 0;
        _exact.Content = L("Exact");
        _kind.SelectionChanged += (_, _) => UpdateFields();
        _edit.Children.Add(_kind);
        _edit.Children.Add(LabelFor("Text")); _edit.Children.Add(_text);
        _conditionHint.Text = L("ConditionHint"); _edit.Children.Add(_conditionHint);
        _edit.Children.Add(LabelFor("Seconds")); _edit.Children.Add(_seconds);
        _edit.Children.Add(_exact);
        var regionButtons = new WrapPanel();
        regionButtons.Children.Add(ButtonFor("RegionSelect", () => _ = SelectRegionAsync()));
        regionButtons.Children.Add(ButtonFor("RegionClear", () => { _region = null; UpdateFields(); }));
        _regionEditor.Children.Add(regionButtons);
        _regionEditor.Children.Add(_regionSummary);
        _edit.Children.Add(_regionEditor);
        var changes = new WrapPanel();
        changes.Children.Add(ButtonFor("Add", () => EditStep(false)));
        changes.Children.Add(ButtonFor("Update", () => EditStep(true)));
        changes.Children.Add(ButtonFor("Delete", DeleteStep));
        changes.Children.Add(ButtonFor("Up", () => MoveStep(-1)));
        changes.Children.Add(ButtonFor("Down", () => MoveStep(1)));
        changes.Children.Add(ButtonFor("Import", Import));
        changes.Children.Add(ButtonFor("Export", Export));
        changes.Children.Add(ButtonFor("ReviewAmounts", () => _ = ReviewAmountsAsync()));
        changes.Children.Add(ButtonFor("StateReview", () => _ = ReviewSelectionAsync()));
        _edit.Children.Add(changes);
        var general = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_edit, Dock.Top); general.Children.Add(_edit);
        _preferredPanel.Margin = new Thickness(12);
        _preferredPanel.Children.Add(new TextBlock { Text = L("PreferredArm"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        _preferredPanel.Children.Add(LabelFor("PreferredTime"));
        var preferred = new WrapPanel { Margin = new Thickness(0, 8, 0, 12) };
        preferred.Children.Add(_preferredDate);
        preferred.Children.Add(_preferredTime);
        _preferredPanel.Children.Add(preferred);
        _preferredPanel.Children.Add(_preferredCountdown);
        _preferredArm = ButtonFor("PreferredArm", () => _ = RunPreferredAsync());
        _preferredPanel.Children.Add(_preferredArm);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = L("Title"), Content = general });
        tabs.Items.Add(new TabItem { Header = L("PreferredArm"), Content = _preferredPanel });
        var repeat = new StackPanel { Margin = new Thickness(12) };
        repeat.Children.Add(new TextBlock { Text = L("RepeatHint"), TextWrapping = TextWrapping.Wrap });
        _repeatPick = ButtonFor("RepeatPick", () => _ = PickRepeatAsync());
        repeat.Children.Add(_repeatPick);
        _repeatTarget.Text = L("RepeatNoTarget"); repeat.Children.Add(_repeatTarget);
        repeat.Children.Add(LabelFor("RepeatMode"));
        foreach (var key in new[] { "RepeatModeCount", "RepeatModeDuration", "RepeatModeContinuous" })
            _repeatMode.Items.Add(L(key));
        _repeatMode.SelectedIndex = 0;
        repeat.Children.Add(_repeatMode);
        repeat.Children.Add(_repeatCountLabel); repeat.Children.Add(_repeatCount);
        repeat.Children.Add(_repeatDurationLabel); repeat.Children.Add(_repeatDuration);
        _repeatMode.SelectionChanged += (_, _) => UpdateRepeatMode();
        UpdateRepeatMode();
        repeat.Children.Add(LabelFor("RepeatInterval")); repeat.Children.Add(_repeatInterval);
        _repeatStart = ButtonFor("RepeatStart", () => _ = RunRepeatAsync());
        repeat.Children.Add(_repeatStart);
        tabs.Items.Add(new TabItem { Header = L("RepeatTitle"), Content = repeat });
        _list.SelectionChanged += (_, _) => LoadSelection();
        var controls = new WrapPanel();
        _run = ButtonFor("Run", () => _ = RunAsync());
        _stop = ButtonFor("Stop", () => _request?.Cancel());
        _pause = ButtonFor("Pause", Pause);
        _resume = ButtonFor("Resume", Resume);
        _manual = ButtonFor("ManualDone", () => _manualGate?.TrySetResult());
        _confirmTap = ButtonFor("ConfirmTap", () =>
        {
            _tapGate?.TrySetResult();
            UpdateControls();
        });
        foreach (var button in new[] { _run, _stop, _pause, _resume, _manual, _confirmTap }) controls.Children.Add(button);
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(controls);
        footer.Children.Add(_status);
        _logTitle.Text = L("LogTitle");
        _previewHint.Text = L("PreviewHint");
        var details = new StackPanel();
        details.Children.Add(_previewHint);
        details.Children.Add(_targetPreview);
        details.Children.Add(_logTitle);
        details.Children.Add(_executionLog);
        footer.Children.Add(new ScrollViewer
        {
            Content = details, MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        general.Children.Add(_list);
        root.Children.Add(tabs);
        Content = root;
        UpdateFields(); UpdateControls();
        _deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _deviceTimer.Tick += (_, _) =>
        {
            if (_request is not null && !_current()) { _deviceLost = true; _request.Cancel(); }
        };
        Closed += (_, _) => { _closed = true; _deviceTimer.Stop(); _request?.Cancel(); _regionRequest?.Cancel(); };
    }

    private static TextBlock LabelFor(string key) => new() { Text = L(key), Margin = new Thickness(0, 6, 0, 2) };
    private static Button ButtonFor(string key, Action action)
    {
        var button = new Button { Content = L(key), Margin = new Thickness(2), Padding = new Thickness(9, 5, 9, 5), MinHeight = 30 };
        button.Click += (_, _) => action();
        return button;
    }

    private DTouchFlowKind Kind => _kind.SelectedItem is ComboBoxItem { Tag: DTouchFlowKind kind } ? kind : DTouchFlowKind.Wait;
    private void UpdateFields()
    {
        _text.IsEnabled = Kind != DTouchFlowKind.Wait;
        _exact.IsEnabled = DTouchFlow.IsTextKind(Kind);
        _conditionHint.Visibility = DTouchFlow.IsMultiText(Kind) ? Visibility.Visible : Visibility.Collapsed;
        _regionEditor.Visibility = _exact.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        _regionSummary.Text = _region is { } r ? F("RegionSummary", r.Left, r.Top, r.Right, r.Bottom) : L("RegionFull");
    }
    private async Task ReviewAmountsAsync()
    {
        if (_closed || _request is not null || _regionRequest is not null || !_current()) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _regionRequest = request; UpdateControls();
        try
        {
            var review = await _reviewAmounts(request.Token);
            if (_closed || request.IsCancellationRequested || !_current()) return;
            var rows = review.Coupons.Select((row, index) => (index + 1).ToString(CultureInfo.InvariantCulture) + ". " +
                F("StructuredRow", row.Discount, row.Maximum, row.Minimum ?? L("StructuredUnknown")));
            var summary = L("ReviewHint") + "\n\n" + L("StructuredTitle") + "\n" +
                (review.Coupons.Count == 0 ? L("StructuredEmpty") : string.Join("\n", rows)) + "\n\n" +
                F("StructuredTotal", review.Total ?? L("StructuredUnknown")) + "\n\n" +
                L("StructuredRaw") + "\n" +
                (review.RawLines.Length == 0 ? L("ReviewEmpty") : string.Join("\n", review.RawLines));
            var box = new TextBox
            {
                Text = summary,
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            var dialog = new Window
            {
                Title = L("ReviewAmounts"), Owner = this, Content = box,
                Width = 560, Height = 440, MinWidth = 300, MinHeight = 220,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            };
            dialog.SetResourceReference(FontFamilyProperty, "AppFontFamily");
            dialog.SetResourceReference(BackgroundProperty, "PreviewPanelAltBrush");
            ThemeService.Attach(dialog);
            dialog.ShowDialog(); // local, read-only; never stored in execution logs
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) _status.Text = L("RegionCaptureFailed");
        }
        finally
        {
            _regionRequest = null;
            if (!_closed) UpdateControls();
        }
    }
    private async Task ReviewSelectionAsync()
    {
        if (_closed || _request is not null || _regionRequest is not null || !_current()) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _regionRequest = request; UpdateControls();
        try
        {
            var bitmap = await _captureRegion(request.Token);
            if (_closed || request.IsCancellationRequested || !_current()) return;
            var picker = new DTouchFlowRegionWindow(bitmap, null, reviewOnly: true) { Owner = this };
            if (picker.ShowDialog() != true || picker.Selection is not { } region || _closed || !_current()) return;
            var state = DTouchSelectionReview.Classify(bitmap, region);
            var message = L("State" + state);
            // The selected rectangle is not copied into workflow steps.
            // No result is stored, exported, or used to route phone input.
            MessageBox.Show(this, message + "\n\n" + L("StateDisclaimer"), L("StateResult"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) _status.Text = L("RegionCaptureFailed");
        }
        finally
        {
            _regionRequest = null;
            if (!_closed) UpdateControls();
        }
    }
    private async Task SelectRegionAsync()
    {
        if (_closed || _request is not null || _regionRequest is not null || !_current()) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _regionRequest = request;
        UpdateControls();
        try
        {
            var bitmap = await _captureRegion(request.Token);
            if (_closed || request.IsCancellationRequested || !_current()) return;
            var dialog = new DTouchFlowRegionWindow(bitmap, _region) { Owner = this };
            if (dialog.ShowDialog() == true && !_closed && _current())
            {
                _region = dialog.Selection;
                UpdateFields();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) _status.Text = L("RegionCaptureFailed");
        }
        finally
        {
            _regionRequest = null;
            if (!_closed) UpdateControls();
        }
    }
    private void Refresh(int index)
    {
        _list.ItemsSource = _steps.Select((step, i) => F("Row", i + 1, KindName(step.Kind), step.Text, step.Seconds) +
            (step.Region is null ? "" : " · " + L("RegionLabel"))).ToArray();
        _list.SelectedIndex = index >= 0 && index < _steps.Count ? index : -1;
        UpdateControls();
    }
    private void LoadSelection()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _steps.Count || _request is not null) return;
        var step = _steps[_list.SelectedIndex];
        _kind.SelectedIndex = (int)step.Kind;
        _text.Text = step.Text;
        _seconds.Text = step.Seconds.ToString(CultureInfo.InvariantCulture);
        _exact.IsChecked = step.Exact;
        _region = step.Region;
        UpdateFields();
    }
    private DTouchFlowDocument Snapshot() => new(1, _steps.ToArray());
    private void EditStep(bool update)
    {
        if (_request is not null) return;
        var index = _list.SelectedIndex;
        if (update && index < 0) return;
        if (!int.TryParse(_seconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) { _status.Text = L("Invalid"); return; }
        var step = new DTouchFlowStep(Kind, Kind == DTouchFlowKind.Wait ? "" : _text.Text.Trim(),
            seconds, DTouchFlow.IsTextKind(Kind) && _exact.IsChecked == true,
            DTouchFlow.IsTextKind(Kind) ? _region : null);
        try
        {
            DTouchFlow.Validate(new(1, [step]));
            if (update) _steps[index] = step;
            else
            {
                if (_steps.Count >= DTouchFlow.MaxSteps) throw new InvalidOperationException();
                _steps.Add(step); index = _steps.Count - 1;
            }
            Refresh(index); _status.Text = "";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { _status.Text = L("Invalid"); }
    }
    private void DeleteStep()
    {
        var index = _list.SelectedIndex;
        if (_request is not null || index < 0) return;
        _steps.RemoveAt(index); Refresh(Math.Min(index, _steps.Count - 1));
    }
    private void MoveStep(int offset)
    {
        var index = _list.SelectedIndex; var next = index + offset;
        if (_request is not null || index < 0 || next < 0 || next >= _steps.Count) return;
        (_steps[index], _steps[next]) = (_steps[next], _steps[index]); Refresh(next);
    }
    private void Import()
    {
        if (_request is not null) return;
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var document = DTouchFlow.Read(dialog.FileName);
            _steps.Clear(); _steps.AddRange(document.Steps); Refresh(0); _status.Text = L("Imported");
        }
        catch (Exception error) when (error is not OutOfMemoryException) { _status.Text = L("Invalid"); }
    }
    private void Export()
    {
        if (_request is not null) return;
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
            FileName = "DTouch-flow.json", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        try { DTouchFlow.Write(dialog.FileName, Snapshot()); _status.Text = L("Exported"); }
        catch (Exception error) when (error is not OutOfMemoryException) { _status.Text = L("Invalid"); }
    }

    private void UpdateControls()
    {
        var running = _request is not null;
        _edit.IsEnabled = !running && _regionRequest is null; _list.IsEnabled = !running && _regionRequest is null;
        _edit.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        _run.IsEnabled = !running && _regionRequest is null && _steps.Count > 0;
        _stop.IsEnabled = running;
        _preferredArm.IsEnabled = !running && _regionRequest is null && _applyPreferred is not null;
        _preferredDate.IsEnabled = _preferredTime.IsEnabled = !running && _regionRequest is null;
        _repeatPick.IsEnabled = !running && _regionRequest is null && _repeatTap is not null;
        _repeatStart.IsEnabled = _repeatPick.IsEnabled && _repeatRegion is not null && _repeatSnapshot is not null;
        _repeatMode.IsEnabled = _repeatCount.IsEnabled = _repeatDuration.IsEnabled =
            _repeatInterval.IsEnabled = !running && _regionRequest is null;
        _pause.IsEnabled = running && !_preferredRunning && !_repeatRunning && _pauseGate is null && _tapGate is null;
        _resume.IsEnabled = running && _pauseGate is not null;
        _manual.IsEnabled = running && _manualGate is not null;
        _confirmTap.IsEnabled = running && _tapGate is { Task.IsCompleted: false } && _pauseGate is null;
    }
    private void AppendLog(string message)
    {
        if (_closed) return;
        _logTitle.Visibility = _executionLog.Visibility = Visibility.Visible;
        // Retain only this run's bounded status messages, never OCR content,
        // images, account details or captured text.
        if (_executionLog.Items.Count >= 160) _executionLog.Items.RemoveAt(0);
        var entry = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message;
        _executionLog.Items.Add(entry);
        _executionLog.ScrollIntoView(entry);
    }

    private void Pause()
    {
        if (_request is null || _preferredRunning || _repeatRunning || _pauseGate is not null || _tapGate is not null) return;
        _pauseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _status.Text = L("PausePending"); AppendLog(_status.Text); UpdateControls();
    }
    private void Resume()
    {
        _pauseGate?.TrySetResult(); _pauseGate = null; UpdateControls();
    }
    private async Task PickRepeatAsync()
    {
        if (_closed || _request is not null || _regionRequest is not null || !_current()) return;
        _repeatSnapshot = null; _repeatRegion = null; _repeatTarget.Text = L("RepeatNoTarget");
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _regionRequest = request; UpdateControls();
        try
        {
            var bitmap = await _captureRegion(request.Token);
            if (_closed || request.IsCancellationRequested || !_current()) return;
            var picker = new DTouchFlowRegionWindow(bitmap, null) { Owner = this };
            if (picker.ShowDialog() != true || picker.Selection is not { } region || _closed || !_current()) return;
            _repeatSnapshot = bitmap; _repeatRegion = region;
            var rect = region.ToPixels(bitmap.PixelWidth, bitmap.PixelHeight);
            _repeatTarget.Text = F("RepeatTarget", Math.Round(rect.X + rect.Width / 2), Math.Round(rect.Y + rect.Height / 2));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!_closed) _status.Text = L("RegionCaptureFailed"); }
        finally { _regionRequest = null; if (!_closed) UpdateControls(); }
    }

    private void UpdateRepeatMode()
    {
        _repeatCountLabel.Visibility = _repeatCount.Visibility =
            _repeatMode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        _repeatDurationLabel.Visibility = _repeatDuration.Visibility =
            _repeatMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunRepeatAsync()
    {
        if (_repeatTap is null || _closed || _request is not null || _regionRequest is not null ||
            _repeatSnapshot is not { } bitmap || _repeatRegion is not { } region || !_current()) return;
        int? count = null;
        TimeSpan? duration = null;
        if (!int.TryParse(_repeatInterval.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var interval) ||
            interval is < 1000 or > 10000)
        { _status.Text = L("RepeatInvalidMode"); return; }
        switch (_repeatMode.SelectedIndex)
        {
            case 0:
                if (!int.TryParse(_repeatCount.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 10)
                { _status.Text = L("RepeatInvalidMode"); return; }
                count = n; break;
            case 1:
                if (!int.TryParse(_repeatDuration.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 86400)
                { _status.Text = L("RepeatInvalidMode"); return; }
                duration = TimeSpan.FromSeconds(seconds); break;
            case 2: break;
            default: return;
        }
        if (MessageBox.Show(this, L("RepeatHint"), L("RepeatTitle"), MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes || _closed || !_current()) return;
        using var request = new CancellationTokenSource();
        _deviceLost = false; _repeatRunning = true; _request = request;
        string Progress(int completed) => count is { } total ? F("RepeatProgress", completed, total) : F("RepeatProgressOpen", completed);
        _executionLog.Items.Clear(); _status.Text = Progress(0); AppendLog(_status.Text);
        UpdateControls(); _deviceTimer.Start();
        try
        {
            await _repeatTap(bitmap, region, count, duration, interval, completed =>
            {
                if (_closed) return;
                _status.Text = Progress(completed); AppendLog(_status.Text);
            }, request.Token);
            if (!_closed) { _status.Text = L("Completed"); AppendLog(_status.Text); }
        }
        catch (OperationCanceledException)
        { if (!_closed) { _status.Text = L(_deviceLost ? "Device" : "Stopped"); AppendLog(_status.Text); } }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) { _status.Text = L("RepeatBlocked"); AppendLog(_status.Text); }
            DiagnosticLogger.Warning("workflow", "repeat_test_stopped", ("type", error.GetType().Name));
        }
        finally
        {
            _deviceTimer.Stop(); _request = null; _repeatRunning = false;
            _repeatSnapshot = null; _repeatRegion = null; _repeatTarget.Text = L("RepeatNoTarget");
            if (!_closed) UpdateControls();
        }
    }

    private async Task RunPreferredAsync()
    {
        if (_applyPreferred is null || _closed || _request is not null || _regionRequest is not null) return;
        if (!_current()) { _status.Text = L("Device"); return; }
        if (_preferredDate.SelectedDate is not { } date || !DTouchPreferredCoupon.TrySchedule(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + _preferredTime.Text, DateTime.Now, out var due))
        { _status.Text = L("PreferredInvalidTime"); return; }
        if (MessageBox.Show(this, F("PreferredConsent", due.ToString(DTouchPreferredCoupon.ScheduleFormat, CultureInfo.InvariantCulture)),
            L("PreferredArm"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (_closed || !_current() || due <= DateTime.Now) { _status.Text = L("PreferredInvalidTime"); return; }
        using var request = new CancellationTokenSource();
        _deviceLost = false; _preferredRunning = true; _request = request;
        _executionLog.Items.Clear(); _logTitle.Visibility = _executionLog.Visibility = Visibility.Collapsed;
        _status.Text = F("PreferredWaiting", due.ToString(DTouchPreferredCoupon.ScheduleFormat, CultureInfo.InvariantCulture));
        AppendLog(_status.Text);
        UpdateControls(); _deviceTimer.Start();
        try
        {
            while (DateTime.Now < due)
            {
                request.Token.ThrowIfCancellationRequested();
                var remaining = due - DateTime.Now;
                _preferredCountdown.Text = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(remaining.TotalSeconds))).ToString("c", CultureInfo.InvariantCulture);
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, 250)), request.Token);
            }
            request.Token.ThrowIfCancellationRequested();
            if (DateTime.Now - due > TimeSpan.FromSeconds(5)) throw new InvalidOperationException();
            _preferredCountdown.Text = "00:00:00";
            request.CancelAfter(TimeSpan.FromSeconds(30));
            await _applyPreferred(key =>
            {
                if (_closed) return;
                _status.Text = L(key); AppendLog(_status.Text);
            }, request.Token);
            if (!_closed) { _status.Text = L("PreferredDone"); AppendLog(_status.Text); }
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                _status.Text = L(_deviceLost ? "Device" : "PreferredBlocked");
                AppendLog(_status.Text);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) { _status.Text = L("PreferredBlocked"); AppendLog(_status.Text); }
            DiagnosticLogger.Warning("workflow", "preferred_failed", ("type", error.GetType().Name));
        }
        finally
        {
            _deviceTimer.Stop(); _request = null; _preferredRunning = false;
            _preferredCountdown.Text = "";
            if (!_closed) UpdateControls();
        }
    }

    private async Task RunAsync()
    {
        if (_request is not null || _regionRequest is not null || _steps.Count == 0) return;
        if (!_current()) { _status.Text = L("Device"); return; }
        _deviceLost = false;
        _executionLog.Items.Clear();
        _logTitle.Visibility = _executionLog.Visibility = Visibility.Collapsed;
        var document = Snapshot();
        using var request = new CancellationTokenSource();
        _request = request; UpdateControls(); _deviceTimer.Start();
        try
        {
            await DTouchFlow.RunAsync(document, async (index, step, token) =>
            {
                if (_pauseGate is { } pause)
                {
                    _status.Text = L("Paused");
                    await pause.Task.WaitAsync(token);
                }
                token.ThrowIfCancellationRequested();
                _list.SelectedIndex = index;
                _status.Text = F("Progress", index + 1, document.Steps.Length, KindName(step.Kind));
                AppendLog(F("LogStart", index + 1, KindName(step.Kind)));
            }, _readText, async (step, token) =>
            {
                _manualGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _status.Text = step.Text + "\n" + L("ManualHint");
                UpdateControls();
                try { await _manualGate.Task.WaitAsync(token); }
                finally { _manualGate = null; if (!_closed) UpdateControls(); }
            }, request.Token, async (step, token) =>
            {
                _status.Text = F("Finding", step.Text);
                await _confirmText(step, async (context, snapshot, ct) =>
                {
                    _tapGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _targetPreview.Source = snapshot;
                    _targetPreview.Visibility = _previewHint.Visibility = Visibility.Visible;
                    _status.Text = F("ConfirmHint", context);
                    UpdateControls();
                    try { await _tapGate.Task.WaitAsync(ct); ct.ThrowIfCancellationRequested(); }
                    finally
                    {
                        _tapGate = null;
                        _targetPreview.Source = null;
                        _targetPreview.Visibility = _previewHint.Visibility = Visibility.Collapsed;
                        if (!_closed) UpdateControls();
                    }
                }, token);
            }, after: (index, step) => AppendLog(F("LogDone", index + 1, KindName(step.Kind))));
            if (!_closed) { _status.Text = L("Completed"); AppendLog(_status.Text); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        { if (!_closed) { _status.Text = L(_deviceLost ? "Device" : "Stopped"); AppendLog(_status.Text); } }
        catch (TimeoutException)
        { if (!_closed) { _status.Text = L("Timeout"); AppendLog(_status.Text); } }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closed) _status.Text = F("Failed", error is InvalidOperationException ? error.Message : L("Invalid"));
            AppendLog(F("Failed", error is InvalidOperationException ? L("Device") : L("Invalid")));
            DiagnosticLogger.Warning("workflow", "run_failed", ("type", error.GetType().Name));
        }
        finally
        {
            _deviceTimer.Stop();
            _request = null; _pauseGate = null; _manualGate = null; _tapGate = null;
            if (!_closed) UpdateControls();
        }
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && _request is not null) { e.Handled = true; _request.Cancel(); }
    }
}
