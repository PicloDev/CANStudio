using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanStudio.Collections;
using CanStudio.Models;
using CanStudio.Services;
using Microsoft.Win32;

namespace CanStudio;

public partial class MainWindow : Window
{
    private const int UiFrameLimit = 10_000;
    private const int UiTrimSlack = 500;
    private const int SmallBatchThreshold = 64;
    private const int PendingFrameLimit = 10_000;
    private readonly RingBuffer<CanFrame> _allFrames = new(UiFrameLimit);
    private readonly BatchObservableCollection<CanFrame> _visibleFrames = new();
    private readonly List<CanFrame> _drainBuffer = new(512);
    private readonly List<CanFrame> _matchedBuffer = new(512);
    private readonly CanSessionService _session = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly Queue<CanFrame> _pendingFrames = new();
    private readonly object _pendingLock = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private long _droppedPendingFrames;
    private AiApiServer? _apiServer;
    private ScrollViewer? _framesScrollViewer;
    private DispatcherTimer? _periodicTimer;
    private CancellationTokenSource? _advancedSendCts;
    private bool _singleAdvancedSending;
    private DateTime _lastCountersUpdateUtc = DateTime.MinValue;
    private DateTime _lastDropWarningUtc = DateTime.MinValue;
    private long _lastDisplayedRxCount = -1;
    private long _lastDisplayedTxCount = -1;
    private int _lastDisplayedVisibleCount = -1;
    private string _searchFilter = string.Empty;
    private CompiledFilterRule[] _compiledAdvancedFilters = [];
    private bool _darkMode;
    private bool _advancedFilterEnabled;
    private bool _hideTxFrames;
    private bool _hideRxFrames;
    private bool _closing;
    private bool _restoreMaximized;

    private readonly record struct CompiledFilterRule(bool Extended, bool Remote, uint? Id);

    public ObservableCollection<AdvancedSendItem> AdvancedItems { get; } =
    [
        new() { Sequence = 1, Enabled = true, FrameFormat = "标准帧", FrameType = "数据帧", Id = "123", Data = "00 01 02 03 04 05 06 07", Note = "示例标准帧" },
        new() { Sequence = 2, Enabled = false, FrameFormat = "扩展帧", FrameType = "数据帧", Id = "0CFF2711", Data = "11 12 13 14 15 16 17 18", Note = "示例扩展帧" }
    ];
    public IReadOnlyList<string> FrameFormats { get; } = ["标准帧", "扩展帧"];
    public IReadOnlyList<string> FrameTypes { get; } = ["数据帧", "远程帧"];
    public ObservableCollection<AdvancedFilterItem> AdvancedFilterItems { get; } =
    [
        new() { FrameFormat = "标准帧", FrameType = "数据帧" }
    ];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        DriverCombo.SelectedIndex = 0;
        ChannelCombo.SelectedIndex = 0;
        foreach (var bitrate in new[] { 1_000_000, 800_000, 666_000, 500_000, 400_000, 250_000, 200_000, 125_000, 100_000, 80_000, 50_000, 40_000, 20_000, 10_000, 5_000 })
            BitrateCombo.Items.Add(new ComboBoxItem { Content = $"{bitrate / 1000} kbit/s", Tag = bitrate });
        BitrateCombo.SelectedIndex = 7;
        LoadApplicationSettings();

        FramesGrid.ItemsSource = _visibleFrames;
        _session.FramesReceived += Session_FramesReceived;
        _session.StatusChanged += Session_StatusChanged;
        _uiTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, UiTimer_Tick, Dispatcher);
        Loaded += MainWindow_Loaded;
        ContentRendered += MainWindow_ContentRendered;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _apiServer = new AiApiServer(_session);
            await _apiServer.StartAsync(_lifetimeCts.Token);
            SetStatus("AI API 已启动，Codex 可实时访问 CAN 数据");
            await ScanSelectedDriverAsync();
        }
        catch (Exception ex) { SetStatus($"启动提示：{ex.Message}", true); }
    }

    private void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        if (_restoreMaximized) WindowState = WindowState.Maximized;
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        _closing = true;
        SaveApplicationSettings();
        _lifetimeCts.Cancel();
        _uiTimer.Stop();
        _periodicTimer?.Stop();
        _advancedSendCts?.Cancel();
        try
        {
            if (_apiServer is not null) await _apiServer.DisposeAsync();
            await _session.DisposeAsync();
        }
        catch { }
        finally { Close(); }
    }

    private void Session_FramesReceived(object? sender, IReadOnlyList<CanFrame> frames)
    {
        if (frames.Count == 0) return;
        lock (_pendingLock)
        {
            if (frames.Count >= PendingFrameLimit)
            {
                _droppedPendingFrames += _pendingFrames.Count + (frames.Count - PendingFrameLimit);
                _pendingFrames.Clear();
                for (var i = frames.Count - PendingFrameLimit; i < frames.Count; i++)
                    _pendingFrames.Enqueue(frames[i]);
                return;
            }
            var overflow = _pendingFrames.Count + frames.Count - PendingFrameLimit;
            if (overflow > 0)
            {
                for (var i = 0; i < overflow; i++) _pendingFrames.Dequeue();
                _droppedPendingFrames += overflow;
            }
            for (var i = 0; i < frames.Count; i++)
                _pendingFrames.Enqueue(frames[i]);
        }
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        UpdateBusCounters();
        if (PauseDisplayCheck.IsChecked == true) return;

        _drainBuffer.Clear();
        long droppedFrames;
        lock (_pendingLock)
        {
            while (_pendingFrames.Count > 0) _drainBuffer.Add(_pendingFrames.Dequeue());
            droppedFrames = _droppedPendingFrames;
            _droppedPendingFrames = 0;
        }
        if (droppedFrames > 0)
        {
            var now = DateTime.UtcNow;
            if (now - _lastDropWarningUtc >= TimeSpan.FromMilliseconds(500))
            {
                _lastDropWarningUtc = now;
                SetStatus($"待显示队列已满，已丢弃 {droppedFrames:N0} 条最旧帧；CAN 接收未中断。", true);
            }
        }
        if (_drainBuffer.Count == 0) return;

        var hasFilter = HasActiveFilter;
        _matchedBuffer.Clear();
        for (var i = 0; i < _drainBuffer.Count; i++)
        {
            var frame = _drainBuffer[i];
            _allFrames.Add(frame);
            if (!hasFilter || FilterFrame(frame)) _matchedBuffer.Add(frame);
        }
        _drainBuffer.Clear();
        if (_matchedBuffer.Count == 0) return;

        var autoScroll = AutoScrollCheck.IsChecked == true;
        if (_matchedBuffer.Count <= SmallBatchThreshold &&
            _visibleFrames.Count + _matchedBuffer.Count <= UiFrameLimit + UiTrimSlack)
        {
            for (var i = 0; i < _matchedBuffer.Count; i++)
                _visibleFrames.Add(_matchedBuffer[i]);
        }
        else
        {
            var scrollViewer = autoScroll ? null : GetFramesScrollViewer();
            var savedOffset = scrollViewer?.VerticalOffset ?? 0;
            var removedCount = _visibleFrames.AppendAndTrim(_matchedBuffer, UiFrameLimit);
            if (!autoScroll && scrollViewer is not null && removedCount > 0)
            {
                var targetOffset = Math.Max(0, savedOffset - removedCount);
                Dispatcher.InvokeAsync(() => scrollViewer.ScrollToVerticalOffset(targetOffset), DispatcherPriority.Loaded);
            }
        }
        _matchedBuffer.Clear();

        UpdateVisibleCount();
        if (autoScroll && _visibleFrames.Count > 0)
            FramesGrid.ScrollIntoView(_visibleFrames[^1]);
    }

    private void Session_StatusChanged(object? sender, SessionStatus status) => Dispatcher.InvokeAsync(() => UpdateStatus(status));

    private void UpdateBusCounters(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastCountersUpdateUtc < TimeSpan.FromMilliseconds(100)) return;
        _lastCountersUpdateUtc = now;
        var status = _session.Status;
        if (status.Received != _lastDisplayedRxCount)
        {
            _lastDisplayedRxCount = status.Received;
            RxCountText.Text = status.Received.ToString("N0");
        }
        if (status.Sent != _lastDisplayedTxCount)
        {
            _lastDisplayedTxCount = status.Sent;
            TxCountText.Text = status.Sent.ToString("N0");
        }
    }

    private void UpdateStatus(SessionStatus status)
    {
        ConnectionDot.Background = status.Connected ? FindBrush("SuccessBrush") : FindBrush("TextMutedBrush");
        ConnectionSummary.Text = status.Connected ? $"{status.Driver} · 设备 {status.DeviceIndex} · CAN {status.Channel + 1} · {status.Bitrate / 1000} kbit/s" : "未连接设备";
        _lastDisplayedRxCount = status.Received;
        _lastDisplayedTxCount = status.Sent;
        RxCountText.Text = status.Received.ToString("N0");
        TxCountText.Text = status.Sent.ToString("N0");
        ConnectButton.Content = status.Connected ? "断开设备" : "连接设备";
        ConnectButton.Background = status.Connected ? FindBrush("DangerBrush") : FindBrush("AccentBrush");
        StartButton.IsEnabled = status.Connected && !status.Running;
        StopButton.IsEnabled = status.Running;
        SendButton.IsEnabled = status.Connected;
        PeriodicButton.IsEnabled = status.Connected;
        AdvancedSendButton.IsEnabled = status.Connected && _advancedSendCts is null;
        ScanButton.IsEnabled = !status.Connected;
        if (!status.Connected)
        {
            _periodicTimer?.Stop();
            _advancedSendCts?.Cancel();
        }
        if (!string.IsNullOrWhiteSpace(status.Error)) SetStatus(status.Error, true);
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e) => await ScanSelectedDriverAsync();
    private async void DriverCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await ScanSelectedDriverAsync();
    }

    private async Task ScanSelectedDriverAsync()
    {
        try
        {
            ScanButton.IsEnabled = false;
            SetStatus("正在扫描设备…");
            var devices = await _session.ScanAsync(SelectedDriver(), _lifetimeCts.Token);
            DeviceCombo.ItemsSource = devices;
            DeviceCombo.SelectedIndex = devices.Count > 0 ? 0 : -1;
            SetStatus(devices.Count > 0 ? $"找到 {devices.Count} 个设备" : "未发现设备");
        }
        catch (Exception ex)
        {
            DeviceCombo.ItemsSource = Array.Empty<CanDevice>();
            SetStatus(ex.Message, true);
        }
        finally { ScanButton.IsEnabled = true; }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ConnectButton.IsEnabled = false;
            if (_session.Status.Connected)
            {
                await _session.DisconnectAsync(_lifetimeCts.Token);
                SetStatus("设备已断开");
                return;
            }
            var deviceIndex = DeviceCombo.SelectedItem is CanDevice device ? device.Index : 0;
            var channel = Convert.ToInt32(((ComboBoxItem)ChannelCombo.SelectedItem).Tag, CultureInfo.InvariantCulture);
            var bitrate = Convert.ToInt32(((ComboBoxItem)BitrateCombo.SelectedItem).Tag, CultureInfo.InvariantCulture);
            await _session.ConnectAsync(new CanConnectionSettings(SelectedDriver(), deviceIndex, channel, bitrate, ListenOnlyCheck.IsChecked == true), _lifetimeCts.Token);
            await _session.StartAsync(_lifetimeCts.Token);
            SetStatus("设备已连接，正在接收 CAN 数据");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { ConnectButton.IsEnabled = true; }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        try { await _session.StartAsync(_lifetimeCts.Token); SetStatus("CAN 接收已开始"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        try { await _session.StopAsync(_lifetimeCts.Token); SetStatus("CAN 接收已停止"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        await _session.ClearAsync(_lifetimeCts.Token);
        _allFrames.Clear();
        _visibleFrames.Clear();
        lock (_pendingLock)
        {
            _pendingFrames.Clear();
            _droppedPendingFrames = 0;
        }
        UpdateVisibleCount();
        SetStatus("帧列表和计数器已清空");
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV 日志 (*.csv)|*.csv", FileName = $"CAN_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dialog.ShowDialog(this) != true) return;
        var snapshot = _allFrames.ToArray();
        try { await CsvLogService.SaveAsync(dialog.FileName, snapshot, _lifetimeCts.Token); SetStatus($"已保存 {snapshot.Length:N0} 帧到 {dialog.FileName}"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendCurrentFrameAsync();

    private async Task SendCurrentFrameAsync()
    {
        try
        {
            var request = ParseSendRequest();
            await _session.SendAsync(request, _lifetimeCts.Token);
            SetStatus($"已发送 {FormatId(request.Id, request.Extended)}  [{request.Data.Length}]  {string.Join(" ", request.Data.Select(x => x.ToString("X2")))}");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private void PeriodicButton_Click(object sender, RoutedEventArgs e)
    {
        if (_periodicTimer?.IsEnabled == true)
        {
            _periodicTimer.Stop();
            PeriodicButton.Content = "周期发送";
            PeriodicButton.Background = FindBrush("SurfaceAltBrush");
            SetStatus("周期发送已停止");
            return;
        }
        if (!int.TryParse(IntervalTextBox.Text, out var interval) || interval < 10)
        {
            SetStatus("周期发送间隔不能小于 10 ms。", true);
            return;
        }
        try { _ = ParseSendRequest(); }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }
        _periodicTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(interval) };
        _periodicTimer.Tick += async (_, _) => await SendCurrentFrameAsync();
        _periodicTimer.Start();
        PeriodicButton.Content = "停止周期";
        PeriodicButton.Background = FindBrush("DangerBrush");
        SetStatus($"周期发送已启动，间隔 {interval} ms");
    }

    private SendFrameRequest ParseSendRequest()
    {
        return ParseFrame(SendIdTextBox.Text, SendDataTextBox.Text, ExtendedCheck.IsChecked == true, RemoteCheck.IsChecked == true);
    }

    private static SendFrameRequest ParseFrame(string idValue, string dataValue, bool extended, bool remote)
    {
        var idText = idValue.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(idText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)) throw new FormatException("帧 ID 不是有效的十六进制数。");
        var bytes = dataValue.Split([' ', ',', '-', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => byte.Parse(value.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        if (bytes.Length > 8) throw new FormatException("经典 CAN 每帧最多包含 8 个数据字节。");
        return new SendFrameRequest(id, bytes, extended, remote);
    }

    private void AddAdvancedRow_Click(object sender, RoutedEventArgs e)
    {
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (AdvancedGrid.SelectedItem is not AdvancedSendItem selectedItem) return;
        if (AdvancedItems.Count >= 999)
        {
            SetStatus("高级发送列表最多支持 999 行。", true);
            return;
        }

        var selectedIndex = AdvancedItems.IndexOf(selectedItem);
        var copy = new AdvancedSendItem
        {
            Enabled = selectedItem.Enabled,
            FrameFormat = selectedItem.FrameFormat,
            FrameType = selectedItem.FrameType,
            Id = selectedItem.Id,
            Data = selectedItem.Data,
            Note = selectedItem.Note
        };
        AdvancedItems.Insert(selectedIndex + 1, copy);
        RenumberAdvancedItems();
        AdvancedGrid.SelectedItem = copy;
        AdvancedGrid.ScrollIntoView(copy);
    }

    private void RemoveAdvancedRow_Click(object sender, RoutedEventArgs e)
    {
        if (AdvancedGrid.SelectedItem is not AdvancedSendItem selectedItem) return;
        var selectedIndex = AdvancedItems.IndexOf(selectedItem);
        AdvancedItems.Remove(selectedItem);
        RenumberAdvancedItems();
        if (AdvancedItems.Count > 0)
        {
            var nextSelection = AdvancedItems[Math.Min(selectedIndex, AdvancedItems.Count - 1)];
            AdvancedGrid.SelectedItem = nextSelection;
            AdvancedGrid.ScrollIntoView(nextSelection);
        }
    }

    private async void AdvancedSequenceSend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AdvancedSendItem item }) return;

        AdvancedGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Row, true);
        await Dispatcher.Yield(DispatcherPriority.DataBind);

        AdvancedGrid.SelectedItem = item;

        if (!_session.Status.Connected)
        {
            SetStatus("请先连接 CAN 设备。", true);
            return;
        }
        if (_advancedSendCts is not null || _singleAdvancedSending)
        {
            SetStatus("发送正在进行，请在发送结束后重试。", true);
            return;
        }

        SendFrameRequest request;
        try
        {
            request = ParseFrame(item.Id, item.Data, item.FrameFormat == "扩展帧", item.FrameType == "远程帧");
        }
        catch (Exception ex)
        {
            SetStatus($"第 {item.Sequence} 行发送失败：{ex.Message}", true);
            return;
        }

        _singleAdvancedSending = true;
        try
        {
            await _session.SendAsync(request, _lifetimeCts.Token);
            SetStatus($"已发送第 {item.Sequence} 行：{FormatId(request.Id, request.Extended)}  [{request.Data.Length}]  {string.Join(" ", request.Data.Select(x => x.ToString("X2")))}");
        }
        catch (Exception ex)
        {
            SetStatus($"第 {item.Sequence} 行发送失败：{ex.Message}", true);
        }
        finally
        {
            _singleAdvancedSending = false;
        }
    }

    private void RenumberAdvancedItems()
    {
        for (var index = 0; index < AdvancedItems.Count; index++) AdvancedItems[index].Sequence = index + 1;
        AdvancedGrid.Items.Refresh();
    }

    private void LoadApplicationSettings()
    {
        var settings = AppSettingsService.Load();
        if (settings is null) return;

        if (double.IsFinite(settings.WindowWidth) && settings.WindowWidth >= MinWidth) Width = settings.WindowWidth;
        if (double.IsFinite(settings.WindowHeight) && settings.WindowHeight >= MinHeight) Height = settings.WindowHeight;
        AdvancedItems.Clear();
        foreach (var item in (settings.AdvancedItems ?? []).Take(999)) AdvancedItems.Add(item);
        RenumberAdvancedItems();
        if (settings.AdvancedFilterItems is not null)
        {
            AdvancedFilterItems.Clear();
            foreach (var item in settings.AdvancedFilterItems.OfType<AdvancedFilterItem>().Take(999))
            {
                AdvancedFilterItems.Add(new AdvancedFilterItem
                {
                    FrameFormat = item.FrameFormat == "扩展帧" ? "扩展帧" : "标准帧",
                    FrameType = item.FrameType == "远程帧" ? "远程帧" : "数据帧",
                    Id = item.Id ?? string.Empty
                });
            }
        }
        _advancedFilterEnabled = settings.AdvancedFilterEnabled == true && AdvancedFilterItems.Count > 0;
        CompileAdvancedFilters();
        SetToggleStyle(AdvancedFilterButton, _advancedFilterEnabled);
        OperationTabControl.SelectedIndex = settings.OperationTabIndex is 0 or 1 ? settings.OperationTabIndex : 0;
        if (settings.AdvancedRepeat is not null) AdvancedRepeatTextBox.Text = settings.AdvancedRepeat;
        if (settings.AdvancedFrameGapMs is not null) AdvancedFrameGapTextBox.Text = settings.AdvancedFrameGapMs;
        if (settings.AdvancedBatchGapMs is not null) AdvancedBatchGapTextBox.Text = settings.AdvancedBatchGapMs;
        _restoreMaximized = settings.IsMaximized;
    }

    private void SaveApplicationSettings()
    {
        try
        {
            AdvancedGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AdvancedGrid.CommitEdit(DataGridEditingUnit.Row, true);
            AdvancedFilterGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AdvancedFilterGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            AppSettingsService.Save(new AppSettings
            {
                WindowWidth = Math.Max(MinWidth, bounds.Width),
                WindowHeight = Math.Max(MinHeight, bounds.Height),
                IsMaximized = WindowState == WindowState.Maximized,
                AdvancedItems = AdvancedItems.Select(item => new AdvancedSendItem
                {
                    Sequence = item.Sequence,
                    Enabled = item.Enabled,
                    FrameFormat = item.FrameFormat,
                    FrameType = item.FrameType,
                    Id = item.Id,
                    Data = item.Data,
                    Note = item.Note
                }).ToList(),
                AdvancedFilterEnabled = _advancedFilterEnabled,
                AdvancedFilterItems = AdvancedFilterItems.Select(item => new AdvancedFilterItem
                {
                    FrameFormat = item.FrameFormat,
                    FrameType = item.FrameType,
                    Id = item.Id
                }).ToList(),
                OperationTabIndex = OperationTabControl.SelectedIndex is 0 or 1 ? OperationTabControl.SelectedIndex : 0,
                AdvancedRepeat = AdvancedRepeatTextBox.Text,
                AdvancedFrameGapMs = AdvancedFrameGapTextBox.Text,
                AdvancedBatchGapMs = AdvancedBatchGapTextBox.Text
            });
        }
        catch (Exception ex)
        {
            SetStatus($"保存窗口、发送列表和高级筛选设置失败：{ex.Message}", true);
        }
    }

    private void SelectAllAdvanced_Checked(object sender, RoutedEventArgs e) => SetAllAdvancedRows(true);
    private void SelectAllAdvanced_Unchecked(object sender, RoutedEventArgs e) => SetAllAdvancedRows(false);

    private void SetAllAdvancedRows(bool enabled)
    {
        foreach (var item in AdvancedItems) item.Enabled = enabled;
        AdvancedGrid.Items.Refresh();
    }

    private void AdvancedItemEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: AdvancedSendItem item } checkBox)
            item.Enabled = checkBox.IsChecked == true;
    }

    private async void AdvancedSendButton_Click(object sender, RoutedEventArgs e)
    {
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Row, true);
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        if (!int.TryParse(AdvancedRepeatTextBox.Text, out var repeat) || repeat is < 1 or > 100_000)
        {
            SetStatus("发送次数必须在 1 到 100000 之间。", true);
            return;
        }
        if (!int.TryParse(AdvancedFrameGapTextBox.Text, out var frameGap) || frameGap < 0 ||
            !int.TryParse(AdvancedBatchGapTextBox.Text, out var batchGap) || batchGap < 0)
        {
            SetStatus("帧间隔和批次间隔必须是大于或等于 0 的整数。", true);
            return;
        }

        SendFrameRequest[] frames;
        try
        {
            frames = AdvancedItems.Where(item => item.Enabled).Select(item =>
                ParseFrame(item.Id, item.Data, item.FrameFormat == "扩展帧", item.FrameType == "远程帧")).ToArray();
            if (frames.Length == 0) throw new InvalidOperationException("请至少启用一条发送帧。");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }

        _advancedSendCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        AdvancedSendButton.IsEnabled = false;
        AdvancedStopButton.IsEnabled = true;
        try
        {
            var sent = 0L;
            for (var batch = 0; batch < repeat; batch++)
            {
                foreach (var frame in frames)
                {
                    _advancedSendCts.Token.ThrowIfCancellationRequested();
                    await _session.SendAsync(frame, _advancedSendCts.Token);
                    sent++;
                    if (frameGap > 0) await Task.Delay(frameGap, _advancedSendCts.Token);
                }
                if (batchGap > 0 && batch + 1 < repeat) await Task.Delay(batchGap, _advancedSendCts.Token);
            }
            SetStatus($"高级列表发送完成，共发送 {sent:N0} 帧");
        }
        catch (OperationCanceledException) { SetStatus("高级列表发送已停止"); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally
        {
            _advancedSendCts.Dispose();
            _advancedSendCts = null;
            AdvancedSendButton.IsEnabled = _session.Status.Connected;
            AdvancedStopButton.IsEnabled = false;
        }
    }

    private void AdvancedStopButton_Click(object sender, RoutedEventArgs e) => _advancedSendCts?.Cancel();

    private async void ExportAdvancedList_Click(object sender, RoutedEventArgs e)
    {
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        AdvancedGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var dialog = new SaveFileDialog
        {
            Filter = "CAN 发送列表 (*.txt)|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            InitialDirectory = DefaultDataDirectory(),
            FileName = $"CAN发送列表_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await AdvancedListTextService.SaveAsync(dialog.FileName, AdvancedItems, _lifetimeCts.Token);
            SetStatus($"已导出 {AdvancedItems.Count} 条发送列表到 {dialog.FileName}");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async void ImportAdvancedList_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CAN 发送列表 (*.txt)|*.txt|所有文件 (*.*)|*.*", InitialDirectory = DefaultDataDirectory() };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var items = await AdvancedListTextService.LoadAsync(dialog.FileName, _lifetimeCts.Token);
            if (items.Count > 999) throw new InvalidDataException("高级发送列表最多支持 999 行。");
            AdvancedItems.Clear();
            foreach (var item in items) AdvancedItems.Add(item);
            RenumberAdvancedItems();
            SetStatus($"已从 {dialog.FileName} 导入 {items.Count} 条发送帧");
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private bool HasActiveFilter =>
        _hideTxFrames || _hideRxFrames || _advancedFilterEnabled || _searchFilter.Length > 0;

    private void FilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var nextFilter = FilterTextBox?.Text.Trim() ?? string.Empty;
        if (string.Equals(nextFilter, _searchFilter, StringComparison.Ordinal)) return;
        _searchFilter = nextFilter;
        RebuildVisibleFrames();
    }

    private bool FilterFrame(CanFrame frame)
    {
        if (_hideTxFrames && frame.Direction == FrameDirection.Tx) return false;
        if (_hideRxFrames && frame.Direction == FrameDirection.Rx) return false;
        if (_advancedFilterEnabled && !MatchesCompiledAdvancedFilter(frame)) return false;
        if (_searchFilter.Length == 0) return true;
        return frame.IdText.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase) ||
               frame.DataText.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase) ||
               frame.DirectionText.Contains(_searchFilter, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesCompiledAdvancedFilter(CanFrame frame)
    {
        var rules = _compiledAdvancedFilters;
        for (var i = 0; i < rules.Length; i++)
        {
            ref readonly var rule = ref rules[i];
            if (rule.Extended == frame.Extended &&
                rule.Remote == frame.Remote &&
                (rule.Id is null || rule.Id.Value == frame.Id))
            {
                return true;
            }
        }
        return false;
    }

    private void CompileAdvancedFilters()
    {
        if (AdvancedFilterItems.Count == 0)
        {
            _compiledAdvancedFilters = [];
            return;
        }
        var compiled = new List<CompiledFilterRule>(AdvancedFilterItems.Count);
        foreach (var item in AdvancedFilterItems)
        {
            var idText = item.Id.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            uint? parsedId = null;
            if (!string.IsNullOrWhiteSpace(idText))
            {
                if (!uint.TryParse(idText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
                    continue;
                parsedId = id;
            }
            compiled.Add(new CompiledFilterRule(item.FrameFormat == "扩展帧", item.FrameType == "远程帧", parsedId));
        }
        _compiledAdvancedFilters = compiled.ToArray();
    }

    private void RebuildVisibleFrames()
    {
        _allFrames.CopyMatching(HasActiveFilter ? FilterFrame : null, _matchedBuffer);
        _visibleFrames.ReplaceAll(_matchedBuffer);
        _matchedBuffer.Clear();
        UpdateVisibleCount();
        if (AutoScrollCheck.IsChecked == true && _visibleFrames.Count > 0)
            FramesGrid.ScrollIntoView(_visibleFrames[^1]);
    }

    private void AdvancedFilterButton_Click(object sender, RoutedEventArgs e) => AdvancedFilterPopup.IsOpen = !AdvancedFilterPopup.IsOpen;

    private void HideTxButton_Click(object sender, RoutedEventArgs e)
    {
        _hideTxFrames = !_hideTxFrames;
        SetToggleStyle(HideTxButton, _hideTxFrames);
        RebuildVisibleFrames();
        SetStatus(_hideTxFrames ? "已隐藏发送帧" : "已恢复显示发送帧");
    }

    private void HideRxButton_Click(object sender, RoutedEventArgs e)
    {
        _hideRxFrames = !_hideRxFrames;
        SetToggleStyle(HideRxButton, _hideRxFrames);
        RebuildVisibleFrames();
        SetStatus(_hideRxFrames ? "已隐藏接收帧" : "已恢复显示接收帧");
    }

    private void AddFilterRow_Click(object sender, RoutedEventArgs e) => AdvancedFilterItems.Add(new AdvancedFilterItem());

    private void RemoveFilterRow_Click(object sender, RoutedEventArgs e)
    {
        if (AdvancedFilterItems.Count > 0) AdvancedFilterItems.RemoveAt(AdvancedFilterItems.Count - 1);
    }

    private void ApplyAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        AdvancedFilterGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        AdvancedFilterGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _advancedFilterEnabled = AdvancedFilterItems.Count > 0;
        CompileAdvancedFilters();
        SetToggleStyle(AdvancedFilterButton, _advancedFilterEnabled);
        AdvancedFilterPopup.IsOpen = false;
        RebuildVisibleFrames();
        SetStatus(_advancedFilterEnabled ? $"高级筛选已应用，共 {AdvancedFilterItems.Count} 条条件" : "高级筛选无条件，已关闭");
    }

    private void ClearAdvancedFilter_Click(object sender, RoutedEventArgs e)
    {
        _advancedFilterEnabled = false;
        SetToggleStyle(AdvancedFilterButton, false);
        AdvancedFilterPopup.IsOpen = false;
        RebuildVisibleFrames();
        SetStatus("高级筛选已清除");
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _darkMode = !_darkMode;
        var colors = _darkMode
            ? new Dictionary<string, string> { ["WindowBrush"] = "#0C1016", ["SurfaceBrush"] = "#141A23", ["SurfaceAltBrush"] = "#202938", ["BorderBrush"] = "#354156", ["TextBrush"] = "#F2F5FA", ["TextMutedBrush"] = "#AAB5C6", ["GridRowBrush"] = "#111720", ["GridAltRowBrush"] = "#202A38", ["GridLineBrush"] = "#3A465A", ["GridHoverBrush"] = "#293A55", ["GridSelectionBrush"] = "#31518A", ["SequenceLinkBrush"] = "#6B9BFF" }
            : new Dictionary<string, string> { ["WindowBrush"] = "#F3F5F9", ["SurfaceBrush"] = "#FFFFFF", ["SurfaceAltBrush"] = "#F7F8FB", ["BorderBrush"] = "#E1E5EC", ["TextBrush"] = "#172033", ["TextMutedBrush"] = "#697386", ["GridRowBrush"] = "#FFFFFF", ["GridAltRowBrush"] = "#F0F3F8", ["GridLineBrush"] = "#D3D9E3", ["GridHoverBrush"] = "#E7EDFF", ["GridSelectionBrush"] = "#C9D7FF", ["SequenceLinkBrush"] = "#2855BD" };
        foreach (var pair in colors) Application.Current.Resources[pair.Key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value));
        Application.Current.Resources[SystemColors.WindowBrushKey] = FindBrush("SurfaceBrush");
        Application.Current.Resources[SystemColors.ControlBrushKey] = FindBrush("SurfaceAltBrush");
        Application.Current.Resources[SystemColors.ControlTextBrushKey] = FindBrush("TextBrush");
        Application.Current.Resources[SystemColors.GrayTextBrushKey] = FindBrush("TextMutedBrush");
        Application.Current.Resources[SystemColors.HighlightBrushKey] = FindBrush("GridSelectionBrush");
        Application.Current.Resources[SystemColors.HighlightTextBrushKey] = _darkMode ? Brushes.White : FindBrush("TextBrush");
        ThemeIcon.Text = _darkMode ? "☀" : "☾";
        SetToggleStyle(AdvancedFilterButton, _advancedFilterEnabled);
        SetToggleStyle(HideTxButton, _hideTxFrames);
        SetToggleStyle(HideRxButton, _hideRxFrames);
    }

    private void ApiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiServer is null) { SetStatus("AI API 尚未启动。", true); return; }
        Clipboard.SetText($"Base URL: {_apiServer.BaseUrl}\nToken: {_apiServer.Token}\n实时流: {_apiServer.BaseUrl}/api/frames/stream\nCLI: canstudio-cli watch");
        SetStatus("AI API 连接信息已复制；令牌每次启动自动更新");
    }

    private ScrollViewer? GetFramesScrollViewer()
    {
        if (_framesScrollViewer is not null) return _framesScrollViewer;
        _framesScrollViewer = FindVisualChild<ScrollViewer>(FramesGrid);
        return _framesScrollViewer;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private string SelectedDriver() => (DriverCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Ginkgo";
    private static string DefaultDataDirectory() => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    private void UpdateVisibleCount()
    {
        var count = _visibleFrames.Count;
        if (count == _lastDisplayedVisibleCount) return;
        _lastDisplayedVisibleCount = count;
        VisibleCountText.Text = $"{count:N0} 条";
    }
    private void SetToggleStyle(Button button, bool active)
    {
        button.Background = FindBrush(active ? "AccentBrush" : "SurfaceAltBrush");
        button.BorderBrush = FindBrush(active ? "AccentBrush" : "BorderBrush");
        button.Foreground = active ? Brushes.White : FindBrush("TextBrush");
    }
    private Brush FindBrush(string key) => (Brush)FindResource(key);
    private void SetStatus(string text, bool error = false) { StatusText.Text = text; StatusText.Foreground = error ? FindBrush("DangerBrush") : FindBrush("TextMutedBrush"); }
    private static string FormatId(uint id, bool extended) => extended ? $"0x{id:X8}" : $"0x{id:X3}";
}
