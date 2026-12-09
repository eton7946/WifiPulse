using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WifiPulse.Models;
using WifiPulse.Services;
using Forms = System.Windows.Forms;

namespace WifiPulse;

public partial class MainWindow : Window
{
    private readonly NetworkScannerService _scanner = new();
    private readonly TestLoggerService _logger = new();
    private readonly DispatcherTimer _pollTimer = new();
    private readonly DispatcherTimer _toastTimer = new();
    private readonly Queue<int> _signalHistory = new();
    private readonly ObservableCollection<TestLogRecord> _uiLogRecords = new();

    private const int MaxHistoryCount = 36;
    private const int MaxUiLogRows = 200;

    private Forms.NotifyIcon? _notifyIcon;
    private System.Drawing.Icon? _currentTrayDrawingIcon;
    private Forms.ToolStripMenuItem? _trayToggleModeItem;
    private Forms.ToolStripMenuItem? _trayEnableLogItem;
    private readonly List<Forms.ToolStripMenuItem> _trayIntervalItems = new();
    private readonly List<Forms.ToolStripMenuItem> _trayBandItems = new();

    private NetworkSnapshot? _latestSnapshot;
    private WifiBandFilter _selectedBandFilter = WifiBandFilter.All;
    private bool _isDetailedMode = false;
    private bool _isScanning = false;
    private bool _isExplicitExit = false;
    private bool _hasShownTrayBalloon = false;
    private bool _isInitializedUi = false;

    public MainWindow()
    {
        InitializeComponent();
        LogHistoryListView.ItemsSource = _uiLogRecords;
        UpdateLogPathUi();
        _isInitializedUi = true;

        InitializeTrayIcon();
        InitializeTimers();

        Loaded += async (_, _) =>
        {
            await RunScanAsync(recordHistory: true, triggerType: "啟動");
        };
    }

    #region 計時器與系統匣初始化

    private void InitializeTimers()
    {
        _pollTimer.Interval = TimeSpan.FromSeconds(5);
        _pollTimer.Tick += async (_, _) => await RunScanAsync(recordHistory: true, triggerType: "自動");
        _pollTimer.Start();

        _toastTimer.Interval = TimeSpan.FromSeconds(2.5);
        _toastTimer.Tick += (_, _) =>
        {
            ToastStatusText.Text = "";
            _toastTimer.Stop();
        };
    }

    private void InitializeTrayIcon()
    {
        _currentTrayDrawingIcon = TrayIconHelper.CreateSignalIcon(false, 0);
        UpdateWindowIconFromDrawingIcon(_currentTrayDrawingIcon);

        var menu = new Forms.ContextMenuStrip();

        var openItem = new Forms.ToolStripMenuItem("顯示 / 隱藏主視窗");
        openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
        openItem.Click += (_, _) => ToggleWindowVisibility();
        menu.Items.Add(openItem);

        _trayToggleModeItem = new Forms.ToolStripMenuItem("切換為：詳細資訊模式");
        _trayToggleModeItem.Click += (_, _) => Dispatcher.Invoke(ToggleViewMode);
        menu.Items.Add(_trayToggleModeItem);

        var testNowItem = new Forms.ToolStripMenuItem("立即重新測試");
        testNowItem.Click += (_, _) => Dispatcher.Invoke(async () => await RunScanAsync(recordHistory: true, triggerType: "手動"));
        menu.Items.Add(testNowItem);

        // 子選單：測試週期
        var intervalMenu = new Forms.ToolStripMenuItem("測試週期設定");
        (string Label, int Seconds, int ComboIdx)[] intervals =
        {
            ("每 1 秒", 1, 0),
            ("每 2 秒", 2, 1),
            ("每 5 秒", 5, 2),
            ("每 10 秒", 10, 3),
            ("每 30 秒", 30, 4),
            ("每 60 秒", 60, 5),
            ("手動測試", 0, 6)
        };

        foreach (var (label, _, idx) in intervals)
        {
            var subItem = new Forms.ToolStripMenuItem(label)
            {
                Tag = idx,
                Checked = idx == 2
            };
            int capturedIdx = idx;
            subItem.Click += (_, _) => Dispatcher.Invoke(() => IntervalCombo.SelectedIndex = capturedIdx);
            _trayIntervalItems.Add(subItem);
            intervalMenu.DropDownItems.Add(subItem);
        }
        menu.Items.Add(intervalMenu);

        // 子選單：測試頻率 (Wi-Fi 頻段)
        var bandMenu = new Forms.ToolStripMenuItem("測試 Wi-Fi 頻率");
        (string Label, int ComboIdx)[] bands =
        {
            ("全部頻段", 0),
            ("2.4 GHz", 1),
            ("5 GHz", 2),
            ("6 GHz", 3)
        };

        foreach (var (label, idx) in bands)
        {
            var subItem = new Forms.ToolStripMenuItem(label)
            {
                Tag = idx,
                Checked = idx == 0
            };
            int capturedIdx = idx;
            subItem.Click += (_, _) => Dispatcher.Invoke(() => BandFilterCombo.SelectedIndex = capturedIdx);
            _trayBandItems.Add(subItem);
            bandMenu.DropDownItems.Add(subItem);
        }
        menu.Items.Add(bandMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());

        // 測試履歷 (Log) 相關選單
        _trayEnableLogItem = new Forms.ToolStripMenuItem("自動寫入測試履歷 (Log)")
        {
            Checked = true
        };
        _trayEnableLogItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            EnableLogCheck.IsChecked = !(EnableLogCheck.IsChecked == true);
        });
        menu.Items.Add(_trayEnableLogItem);

        var openTodayCsvItem = new Forms.ToolStripMenuItem("開啟今日履歷 CSV 檔");
        openTodayCsvItem.Click += (_, _) => Dispatcher.Invoke(() => _logger.OpenTodayLogFile());
        menu.Items.Add(openTodayCsvItem);

        var openLogFolderItem = new Forms.ToolStripMenuItem("開啟 Log 履歷資料夾");
        openLogFolderItem.Click += (_, _) => Dispatcher.Invoke(() => _logger.OpenLogFolder());
        menu.Items.Add(openLogFolderItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        var copyIpItem = new Forms.ToolStripMenuItem("複製目前主要 IP");
        copyIpItem.Click += (_, _) => Dispatcher.Invoke(CopyPrimaryIpToClipboard);
        menu.Items.Add(copyIpItem);

        var exitItem = new Forms.ToolStripMenuItem("結束程式");
        exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApplication);
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _currentTrayDrawingIcon,
            Text = "WifiPulse — Wi-Fi 訊號與 IP 監測",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.Invoke(ToggleWindowVisibility);
            }
        };
    }

    private void UpdateWindowIconFromDrawingIcon(System.Drawing.Icon icon)
    {
        try
        {
            Icon = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        catch
        {
            // 忽略視窗圖示轉換例外
        }
    }

    #endregion

    #region 掃描、寫入履歷與畫面更新邏輯

    private async Task RunScanAsync(bool recordHistory, string triggerType)
    {
        if (_isScanning)
            return;

        _isScanning = true;
        RefreshNowBtn.IsEnabled = false;

        try
        {
            // 包含閘道 Ping 測試，讓履歷與介面都能完整追蹤訊號與延遲變化
            var snapshot = await _scanner.CaptureSnapshotAsync(includePing: true);
            _latestSnapshot = snapshot;

            if (recordHistory)
            {
                int trackedSignal = GetTrackedSignalForHistory(snapshot);
                _signalHistory.Enqueue(trackedSignal);
                while (_signalHistory.Count > MaxHistoryCount)
                {
                    _signalHistory.Dequeue();
                }

                // 寫入測試履歷 (CSV Log) 並同步至畫面清單
                if (EnableLogCheck.IsChecked == true)
                {
                    var logRecord = _logger.WriteLog(snapshot, _selectedBandFilter, triggerType);
                    _uiLogRecords.Insert(0, logRecord);
                    while (_uiLogRecords.Count > MaxUiLogRows)
                    {
                        _uiLogRecords.RemoveAt(_uiLogRecords.Count - 1);
                    }
                    UpdateLogPathUi();
                }
            }

            RenderSnapshot(snapshot);
            UpdateTrayStatus(snapshot);
        }
        finally
        {
            RefreshNowBtn.IsEnabled = true;
            _isScanning = false;
        }
    }

    private void UpdateLogPathUi()
    {
        string todayPath = _logger.GetTodayLogFilePath();
        LogCounterText.Text = EnableLogCheck.IsChecked == true
            ? $"已記錄 {_logger.SessionLogCount} 筆"
            : $"已暫停 (累計 {_logger.SessionLogCount} 筆)";
        LogCounterText.ToolTip = $"履歷儲存路徑：{todayPath}";
        LogFilePathHintText.Text = $"履歷檔案：{todayPath}";
        LogFilePathHintText.ToolTip = todayPath;
    }

    private int GetTrackedSignalForHistory(NetworkSnapshot snapshot)
    {
        if (_selectedBandFilter == WifiBandFilter.All)
        {
            return snapshot.Wifi.IsConnected ? snapshot.Wifi.SignalPercent : 0;
        }

        if (snapshot.Wifi.IsConnected && snapshot.Wifi.BandCategory == _selectedBandFilter)
        {
            return snapshot.Wifi.SignalPercent;
        }

        var bestInBand = snapshot.NearbyNetworks
            .Where(n => n.BandCategory == _selectedBandFilter)
            .OrderByDescending(n => n.SignalPercent)
            .FirstOrDefault();

        return bestInBand?.SignalPercent ?? 0;
    }

    private void RenderSnapshot(NetworkSnapshot snapshot)
    {
        var wifi = snapshot.Wifi;
        LastUpdatedText.Text = $"最後更新：{snapshot.Timestamp:HH:mm:ss}";

        // 1. 更新 Wi-Fi 主卡片
        if (wifi.IsConnected)
        {
            var signalBrush = GetSignalBrush(wifi.SignalPercent);
            StatusDot.Fill = signalBrush;
            SsidText.Text = wifi.Ssid;
            BandBadge.Visibility = Visibility.Visible;
            BandBadgeText.Text = wifi.Band;

            string pingPart = wifi.GatewayPingMs.HasValue ? $" · Ping {wifi.GatewayPingMs.Value} ms" : "";
            WifiSubSummaryText.Text = wifi.FrequencyMhz > 0
                ? $"頻道 CH {wifi.Channel} ({wifi.FrequencyMhz} MHz) · ↓{wifi.RxRateMbps} / ↑{wifi.TxRateMbps} Mbps{pingPart}"
                : $"頻道 CH {wifi.Channel} · ↓{wifi.RxRateMbps} / ↑{wifi.TxRateMbps} Mbps{pingPart}";

            SignalPercentText.Text = $"{wifi.SignalPercent}%";
            SignalPercentText.Foreground = signalBrush;
            RssiAndQualityText.Text = $"{wifi.RssiDbm} dBm · {wifi.SignalQualityLabel}";

            SignalProgressBar.Value = wifi.SignalPercent;
            SignalProgressBar.Foreground = signalBrush;
            UpdateSignalBarsVisual(true, wifi.SignalPercent, signalBrush);
        }
        else
        {
            var grayBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#64748B"));
            StatusDot.Fill = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EF4444"));
            SsidText.Text = wifi.HasWifiAdapter ? "Wi-Fi 未連線" : "未偵測到 Wi-Fi 網卡";
            BandBadge.Visibility = Visibility.Collapsed;
            WifiSubSummaryText.Text = wifi.HasWifiAdapter ? wifi.AdapterDescription : "目前僅使用有線網路或虛擬介面";
            SignalPercentText.Text = "0%";
            SignalPercentText.Foreground = grayBrush;
            RssiAndQualityText.Text = "無訊號";
            SignalProgressBar.Value = 0;
            UpdateSignalBarsVisual(false, 0, grayBrush);
        }

        // 2. 更新「指定頻率測試」橫幅
        RenderSelectedBandBanner(snapshot);

        // 3. 更新 IP 主卡片
        WifiIpText.Text = snapshot.PrimaryWifiIp != "-" ? snapshot.PrimaryWifiIp : "未取得 Wi-Fi IP";
        if (snapshot.PrimaryLanIp != "-")
        {
            LanIpRow.Visibility = Visibility.Visible;
            LanIpText.Text = snapshot.PrimaryLanIp;
        }
        else
        {
            LanIpRow.Visibility = Visibility.Collapsed;
        }

        // 4. 更新詳細資訊區
        DetailAdapterText.Text = wifi.AdapterDescription;
        DetailBssidText.Text = wifi.Bssid;
        DetailPhyText.Text = wifi.PhyType;
        DetailFreqText.Text = wifi.IsConnected ? wifi.FrequencyDisplay : "-";
        DetailRateText.Text = wifi.IsConnected ? $"下載 {wifi.RxRateMbps} Mbps / 上傳 {wifi.TxRateMbps} Mbps" : "-";
        DetailPingText.Text = wifi.GatewayPingMs.HasValue ? $"{wifi.GatewayPingMs.Value} ms" : "無回應 / 未測試";
        DetailSecurityText.Text = wifi.Security;
        PublicIpText.Text = snapshot.PublicIp;

        RenderHistoryBars();
        RenderNearbyWifiList(snapshot);
        AdaptersListView.ItemsSource = snapshot.ActiveAdapters;
    }

    private void RenderSelectedBandBanner(NetworkSnapshot snapshot)
    {
        if (_selectedBandFilter == WifiBandFilter.All)
        {
            SelectedBandTestBanner.Visibility = Visibility.Collapsed;
            return;
        }

        SelectedBandTestBanner.Visibility = Visibility.Visible;
        string targetBandName = _selectedBandFilter switch
        {
            WifiBandFilter.Band24GHz => "2.4 GHz",
            WifiBandFilter.Band5GHz => "5 GHz",
            WifiBandFilter.Band6GHz => "6 GHz",
            _ => "全部"
        };

        var matchingBss = snapshot.NearbyNetworks
            .Where(n => n.BandCategory == _selectedBandFilter)
            .OrderByDescending(n => n.IsCurrentConnected)
            .ThenByDescending(n => n.SignalPercent)
            .ToList();

        if (snapshot.Wifi.IsConnected && snapshot.Wifi.BandCategory == _selectedBandFilter)
        {
            SelectedBandTestText.Text =
                $"【{targetBandName} 頻段測試】目前連線即位於 {targetBandName}（訊號 {snapshot.Wifi.SignalPercent}% / {snapshot.Wifi.RssiDbm} dBm，CH {snapshot.Wifi.Channel}），周邊共偵測到 {matchingBss.Count} 個同頻段訊號。";
        }
        else if (matchingBss.Count > 0)
        {
            var strongest = matchingBss.OrderByDescending(n => n.SignalPercent).First();
            SelectedBandTestText.Text =
                $"【{targetBandName} 頻段測試】目前連線為 {snapshot.Wifi.Band}；周邊偵測到 {matchingBss.Count} 個 {targetBandName} 訊號，最強為「{strongest.Ssid}」{strongest.SignalPercent}% ({strongest.RssiDbm} dBm, CH {strongest.Channel})。";
        }
        else
        {
            SelectedBandTestText.Text =
                $"【{targetBandName} 頻段測試】目前周邊尚未掃描到 {targetBandName} 頻段的訊號（可點擊「立即測試」或「重新掃描周邊頻段」）。";
        }
    }

    private void RenderNearbyWifiList(NetworkSnapshot snapshot)
    {
        IEnumerable<NearbyWifiEntry> filtered = snapshot.NearbyNetworks;
        if (_selectedBandFilter != WifiBandFilter.All)
        {
            filtered = filtered.Where(n => n.BandCategory == _selectedBandFilter);
        }

        var list = filtered.ToList();
        NearbyCountText.Text = _selectedBandFilter == WifiBandFilter.All
            ? $"(共 {list.Count} 個基地台)"
            : $"(篩選後 {list.Count} 個 / 總計 {snapshot.NearbyNetworks.Count} 個)";

        NearbyWifiListView.ItemsSource = list;
    }

    private void RenderHistoryBars()
    {
        HistoryBarsGrid.Children.Clear();
        var values = _signalHistory.ToList();

        if (values.Count > 0)
        {
            int avg = (int)Math.Round(values.Average());
            int max = values.Max();
            int min = values.Min();
            HistoryStatsText.Text = $"平均 {avg}% | 最高 {max}% | 最低 {min}% (近 {values.Count} 次)";
        }

        int padCount = MaxHistoryCount - values.Count;
        for (int i = 0; i < padCount; i++)
        {
            HistoryBarsGrid.Children.Add(new Border
            {
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1E293B")),
                Height = 4,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(1, 0, 1, 0),
                VerticalAlignment = VerticalAlignment.Bottom
            });
        }

        foreach (int val in values)
        {
            double barHeight = Math.Max(4, (val / 100.0) * 38.0);
            HistoryBarsGrid.Children.Add(new Border
            {
                Background = GetSignalBrush(val),
                Height = barHeight,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(1, 0, 1, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = $"訊號強度：{val}%"
            });
        }
    }

    private void UpdateSignalBarsVisual(bool isConnected, int percent, SolidColorBrush activeBrush)
    {
        var inactive = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#334155"));
        int activeCount = !isConnected ? 0
            : percent >= 75 ? 4
            : percent >= 50 ? 3
            : percent >= 25 ? 2
            : 1;

        Bar1.Background = activeCount >= 1 ? activeBrush : inactive;
        Bar2.Background = activeCount >= 2 ? activeBrush : inactive;
        Bar3.Background = activeCount >= 3 ? activeBrush : inactive;
        Bar4.Background = activeCount >= 4 ? activeBrush : inactive;
    }

    private static SolidColorBrush GetSignalBrush(int percent)
    {
        string hex = percent >= 75 ? "#22C55E"
            : percent >= 50 ? "#38BDF8"
            : percent >= 25 ? "#FACC15"
            : "#F87171";
        return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
    }

    private void UpdateTrayStatus(NetworkSnapshot snapshot)
    {
        if (_notifyIcon == null)
            return;

        var oldIcon = _currentTrayDrawingIcon;
        _currentTrayDrawingIcon = TrayIconHelper.CreateSignalIcon(snapshot.Wifi.IsConnected, snapshot.Wifi.SignalPercent);
        _notifyIcon.Icon = _currentTrayDrawingIcon;
        oldIcon?.Dispose();

        string ssidShort = snapshot.Wifi.IsConnected ? snapshot.Wifi.Ssid : "未連線";
        if (ssidShort.Length > 16) ssidShort = ssidShort[..16] + "…";

        string tooltip = snapshot.Wifi.IsConnected
            ? $"{ssidShort} ({snapshot.Wifi.SignalPercent}% {snapshot.Wifi.Band})\nIP: {snapshot.DisplayPrimaryIp}"
            : $"Wi-Fi 未連線\nIP: {snapshot.DisplayPrimaryIp}";

        if (tooltip.Length > 62)
            tooltip = tooltip[..62];

        _notifyIcon.Text = tooltip;
    }

    #endregion

    #region 使用者互動事件

    private void ToggleModeBtn_Click(object sender, RoutedEventArgs e)
    {
        ToggleViewMode();
    }

    private void ToggleViewMode()
    {
        _isDetailedMode = !_isDetailedMode;
        if (_isDetailedMode)
        {
            DetailedPanel.Visibility = Visibility.Visible;
            Width = 780;
            ToggleModeBtn.Content = "切換簡單模式 ▴";
            if (_trayToggleModeItem != null)
                _trayToggleModeItem.Text = "切換為：簡單資訊模式";
        }
        else
        {
            DetailedPanel.Visibility = Visibility.Collapsed;
            Width = 495;
            ToggleModeBtn.Content = "展開詳細資訊 ▾";
            if (_trayToggleModeItem != null)
                _trayToggleModeItem.Text = "切換為：詳細資訊模式";
        }
    }

    private void IntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializedUi || IntervalCombo.SelectedItem is not ComboBoxItem item)
            return;

        if (int.TryParse(item.Tag?.ToString(), out int seconds))
        {
            if (seconds <= 0)
            {
                _pollTimer.Stop();
                ShowToast("已切換為手動測試模式");
            }
            else
            {
                _pollTimer.Interval = TimeSpan.FromSeconds(seconds);
                if (!_pollTimer.IsEnabled)
                    _pollTimer.Start();
                ShowToast($"測試週期已設為每 {seconds} 秒");
            }
        }

        for (int i = 0; i < _trayIntervalItems.Count; i++)
        {
            _trayIntervalItems[i].Checked = i == IntervalCombo.SelectedIndex;
        }
    }

    private void BandFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializedUi || BandFilterCombo.SelectedItem is not ComboBoxItem item)
            return;

        _selectedBandFilter = item.Tag?.ToString() switch
        {
            "2.4" => WifiBandFilter.Band24GHz,
            "5" => WifiBandFilter.Band5GHz,
            "6" => WifiBandFilter.Band6GHz,
            _ => WifiBandFilter.All
        };

        for (int i = 0; i < _trayBandItems.Count; i++)
        {
            _trayBandItems[i].Checked = i == BandFilterCombo.SelectedIndex;
        }

        if (_latestSnapshot != null)
        {
            RenderSelectedBandBanner(_latestSnapshot);
            RenderNearbyWifiList(_latestSnapshot);
        }
    }

    private void EnableLogCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitializedUi)
            return;

        bool enabled = EnableLogCheck.IsChecked == true;
        if (_trayEnableLogItem != null)
            _trayEnableLogItem.Checked = enabled;

        UpdateLogPathUi();
        ShowToast(enabled ? "已啟用測試履歷自動寫入" : "已暫停測試履歷寫入");
    }

    private void OpenTodayLogBtn_Click(object sender, RoutedEventArgs e)
    {
        _logger.OpenTodayLogFile();
    }

    private void OpenLogFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        _logger.OpenLogFolder();
    }

    private void ClearUiLogsBtn_Click(object sender, RoutedEventArgs e)
    {
        _uiLogRecords.Clear();
        ShowToast("已清空畫面上的即時列表（CSV 履歷檔仍完整保留）");
    }

    private async void RefreshNowBtn_Click(object sender, RoutedEventArgs e)
    {
        _scanner.TriggerWifiRescan();
        await RunScanAsync(recordHistory: true, triggerType: "手動");
        ShowToast(EnableLogCheck.IsChecked == true ? "已完成測試並寫入履歷" : "已完成即時測試");
    }

    private async void RescanBandsBtn_Click(object sender, RoutedEventArgs e)
    {
        RescanBandsBtn.IsEnabled = false;
        ShowToast("正在重新掃描周邊各頻段訊號...");
        _scanner.TriggerWifiRescan();
        await Task.Delay(1200);
        await RunScanAsync(recordHistory: false, triggerType: "頻段掃描");
        ShowToast("周邊頻段訊號已更新");
        RescanBandsBtn.IsEnabled = true;
    }

    private async void QueryPublicIpBtn_Click(object sender, RoutedEventArgs e)
    {
        QueryPublicIpBtn.IsEnabled = false;
        PublicIpText.Text = "查詢中...";
        string pubIp = await _scanner.RefreshPublicIpAsync();
        PublicIpText.Text = pubIp;
        if (_latestSnapshot != null)
            _latestSnapshot.PublicIp = pubIp;
        QueryPublicIpBtn.IsEnabled = true;
    }

    private void CopyWifiIpBtn_Click(object sender, RoutedEventArgs e)
    {
        string ip = _latestSnapshot?.PrimaryWifiIp ?? "-";
        if (ip != "-")
        {
            System.Windows.Clipboard.SetText(ip);
            ShowToast($"已複製 Wi-Fi IP：{ip}");
        }
        else
        {
            CopyPrimaryIpToClipboard();
        }
    }

    private void CopyLanIpBtn_Click(object sender, RoutedEventArgs e)
    {
        string ip = _latestSnapshot?.PrimaryLanIp ?? "-";
        if (ip != "-")
        {
            System.Windows.Clipboard.SetText(ip);
            ShowToast($"已複製有線 IP：{ip}");
        }
    }

    private void CopyPrimaryIpToClipboard()
    {
        string ip = _latestSnapshot?.DisplayPrimaryIp ?? "";
        if (!string.IsNullOrWhiteSpace(ip) && ip != "-" && ip != "無有效 IP")
        {
            System.Windows.Clipboard.SetText(ip);
            ShowToast($"已複製 IP：{ip}");
        }
    }

    private void AdaptersListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AdaptersListView.SelectedItem is NetworkAdapterIpInfo adapter && adapter.IpV4 != "-")
        {
            string firstIp = adapter.IpV4.Split(',')[0].Trim();
            System.Windows.Clipboard.SetText(firstIp);
            ShowToast($"已複製 {adapter.Name} IP：{firstIp}");
        }
    }

    private void TopmostCheck_Changed(object sender, RoutedEventArgs e)
    {
        Topmost = TopmostCheck.IsChecked == true;
    }

    private void HideToTrayBtn_Click(object sender, RoutedEventArgs e)
    {
        HideWindowToTray();
    }

    private void HideWindowToTray()
    {
        Hide();
        if (!_hasShownTrayBalloon && _notifyIcon != null)
        {
            _hasShownTrayBalloon = true;
            _notifyIcon.ShowBalloonTip(
                2500,
                "WifiPulse",
                "已隱藏至系統匣持續監測與記錄履歷，左鍵點擊圖示即可還原視窗。",
                Forms.ToolTipIcon.Info);
        }
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            HideWindowToTray();
        }
        else
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isExplicitExit && CloseToTrayCheck.IsChecked == true)
        {
            e.Cancel = true;
            HideWindowToTray();
        }
    }

    private void ExitAppBtn_Click(object sender, RoutedEventArgs e)
    {
        ExitApplication();
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        _pollTimer.Stop();
        _toastTimer.Stop();

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _currentTrayDrawingIcon?.Dispose();
        _currentTrayDrawingIcon = null;

        System.Windows.Application.Current.Shutdown();
    }

    private void ShowToast(string message)
    {
        ToastStatusText.Text = message;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    #endregion
}
