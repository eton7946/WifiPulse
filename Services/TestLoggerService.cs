using System.Diagnostics;
using System.IO;
using System.Text;
using WifiPulse.Models;

namespace WifiPulse.Services;

/// <summary>
/// 單筆介面顯示用的測試履歷項目
/// </summary>
public class TestLogRecord
{
    public DateTime Timestamp { get; set; }
    public string TriggerType { get; set; } = "自動";
    public string Ssid { get; set; } = "-";
    public string Bssid { get; set; } = "-";
    public string BandAndChannel { get; set; } = "-";
    public int SignalPercent { get; set; }
    public int RssiDbm { get; set; }
    public string Quality { get; set; } = "-";
    public string PingDisplay { get; set; } = "-";
    public string RateDisplay { get; set; } = "-";
    public string WifiIp { get; set; } = "-";
    public string LanIp { get; set; } = "-";

    public string TimeDisplay => Timestamp.ToString("HH:mm:ss");
    public string SignalDisplay => $"{SignalPercent}% ({RssiDbm} dBm)";
}

public class TestLoggerService
{
    private readonly object _fileLock = new();
    private readonly string _logDirectory;

    private static readonly string CsvHeader =
        "紀錄時間,觸發方式,連線狀態,SSID,BSSID,訊號強度(%),RSSI(dBm),品質評級,頻段,頻道,中心頻率(MHz),篩選測試頻段,下載速率(Mbps),上傳速率(Mbps),閘道Ping延遲(ms),Wi-Fi_IPv4,預設閘道,有線網路_IPv4,無線協定,安全性";

    public string LogDirectory => _logDirectory;
    public int SessionLogCount { get; private set; }

    public TestLoggerService()
    {
        _logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        EnsureLogDirectory();
    }

    public string GetTodayLogFilePath()
    {
        EnsureLogDirectory();
        string fileName = $"wifipulse_log_{DateTime.Now:yyyy-MM-dd}.csv";
        return Path.Combine(_logDirectory, fileName);
    }

    public TestLogRecord WriteLog(NetworkSnapshot snapshot, WifiBandFilter selectedFilter, string triggerType)
    {
        var wifi = snapshot.Wifi;
        var wifiAdapter = snapshot.ActiveAdapters.FirstOrDefault(a => a.IsWifi);
        string gateway = wifiAdapter?.Gateway ?? snapshot.ActiveAdapters.FirstOrDefault(a => a.Gateway != "-")?.Gateway ?? "-";

        string filterLabel = selectedFilter switch
        {
            WifiBandFilter.Band24GHz => "2.4 GHz",
            WifiBandFilter.Band5GHz => "5 GHz",
            WifiBandFilter.Band6GHz => "6 GHz",
            _ => "全部頻段"
        };

        string connState = wifi.IsConnected ? "已連線" : (wifi.HasWifiAdapter ? "未連線" : "無Wi-Fi網卡");
        string pingStr = wifi.GatewayPingMs.HasValue ? wifi.GatewayPingMs.Value.ToString() : "-";

        var record = new TestLogRecord
        {
            Timestamp = snapshot.Timestamp,
            TriggerType = triggerType,
            Ssid = wifi.IsConnected ? wifi.Ssid : "未連線",
            Bssid = wifi.Bssid,
            BandAndChannel = wifi.IsConnected
                ? (wifi.FrequencyMhz > 0 ? $"{wifi.Band} CH{wifi.Channel} ({wifi.FrequencyMhz}MHz)" : $"{wifi.Band} CH{wifi.Channel}")
                : "-",
            SignalPercent = wifi.IsConnected ? wifi.SignalPercent : 0,
            RssiDbm = wifi.IsConnected ? wifi.RssiDbm : -100,
            Quality = wifi.SignalQualityLabel,
            PingDisplay = wifi.GatewayPingMs.HasValue ? $"{wifi.GatewayPingMs.Value} ms" : "-",
            RateDisplay = wifi.IsConnected ? $"↓{wifi.RxRateMbps}/↑{wifi.TxRateMbps}" : "-",
            WifiIp = snapshot.PrimaryWifiIp,
            LanIp = snapshot.PrimaryLanIp
        };

        string[] fields =
        {
            snapshot.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
            triggerType,
            connState,
            wifi.IsConnected ? wifi.Ssid : "未連線",
            wifi.Bssid,
            (wifi.IsConnected ? wifi.SignalPercent : 0).ToString(),
            (wifi.IsConnected ? wifi.RssiDbm : -100).ToString(),
            wifi.SignalQualityLabel,
            wifi.Band,
            wifi.Channel.ToString(),
            wifi.FrequencyMhz.ToString(),
            filterLabel,
            wifi.RxRateMbps.ToString("0.#"),
            wifi.TxRateMbps.ToString("0.#"),
            pingStr,
            snapshot.PrimaryWifiIp,
            gateway,
            snapshot.PrimaryLanIp,
            wifi.PhyType,
            wifi.Security
        };

        string csvLine = string.Join(",", fields.Select(EscapeCsvField));
        string filePath = GetTodayLogFilePath();

        lock (_fileLock)
        {
            try
            {
                EnsureLogDirectory();
                bool fileExists = File.Exists(filePath);
                // 使用含 BOM 的 UTF-8，確保 Excel 直接開啟繁體中文不亂碼
                var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                using var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, utf8Bom);

                if (!fileExists || stream.Length == 0)
                {
                    writer.WriteLine(CsvHeader);
                }

                writer.WriteLine(csvLine);
                SessionLogCount++;
            }
            catch
            {
                // 若檔案正好被外部程式獨佔鎖定，改寫入備援檔名避免遺失該筆履歷
                try
                {
                    string fallbackPath = Path.Combine(_logDirectory, $"wifipulse_log_{DateTime.Now:yyyy-MM-dd}_unlocked.csv");
                    bool exists = File.Exists(fallbackPath);
                    var utf8Bom = new UTF8Encoding(true);
                    using var stream = new FileStream(fallbackPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var writer = new StreamWriter(stream, utf8Bom);
                    if (!exists || stream.Length == 0)
                    {
                        writer.WriteLine(CsvHeader);
                    }
                    writer.WriteLine(csvLine);
                    SessionLogCount++;
                }
                catch
                {
                    // 忽略極端磁碟寫入失敗
                }
            }
        }

        return record;
    }

    public void OpenLogFolder()
    {
        EnsureLogDirectory();
        string todayFile = GetTodayLogFilePath();
        if (File.Exists(todayFile))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{todayFile}\"",
                UseShellExecute = true
            });
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _logDirectory,
                UseShellExecute = true
            });
        }
    }

    public void OpenTodayLogFile()
    {
        string todayFile = GetTodayLogFilePath();
        if (File.Exists(todayFile))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = todayFile,
                UseShellExecute = true
            });
        }
        else
        {
            OpenLogFolder();
        }
    }

    private void EnsureLogDirectory()
    {
        if (!Directory.Exists(_logDirectory))
        {
            Directory.CreateDirectory(_logDirectory);
        }
    }

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }
}
