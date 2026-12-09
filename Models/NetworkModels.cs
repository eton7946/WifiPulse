namespace WifiPulse.Models;

/// <summary>
/// Wi-Fi 頻段篩選選項
/// </summary>
public enum WifiBandFilter
{
    All,
    Band24GHz,
    Band5GHz,
    Band6GHz
}

/// <summary>
/// 目前 Wi-Fi 連線與訊號狀態
/// </summary>
public class WifiStatusInfo
{
    public bool HasWifiAdapter { get; set; }
    public bool IsConnected { get; set; }
    public string AdapterName { get; set; } = "未偵測到 Wi-Fi 介面卡";
    public string AdapterDescription { get; set; } = "-";
    public string Ssid { get; set; } = "未連線";
    public string Bssid { get; set; } = "-";
    public int SignalPercent { get; set; }
    public int RssiDbm { get; set; } = -100;
    public string Band { get; set; } = "-";           // 例如 "5 GHz"
    public WifiBandFilter BandCategory { get; set; } = WifiBandFilter.All;
    public int Channel { get; set; }
    public int FrequencyMhz { get; set; }             // 例如 5785
    public string PhyType { get; set; } = "-";        // 例如 "Wi-Fi 6 (802.11ax)"
    public double RxRateMbps { get; set; }
    public double TxRateMbps { get; set; }
    public string Security { get; set; } = "-";
    public long? GatewayPingMs { get; set; }

    public string SignalQualityLabel => !IsConnected ? "未連線"
        : SignalPercent >= 80 ? "極佳"
        : SignalPercent >= 60 ? "良好"
        : SignalPercent >= 40 ? "普通"
        : "微弱";

    public string FrequencyDisplay => FrequencyMhz > 0
        ? $"{Band} ({FrequencyMhz} MHz, CH {Channel})"
        : Channel > 0 ? $"{Band} (CH {Channel})" : Band;
}

/// <summary>
/// 周邊 Wi-Fi 基地台 (BSS) 頻段與訊號項目
/// </summary>
public class NearbyWifiEntry
{
    public string Ssid { get; set; } = "";
    public string Bssid { get; set; } = "";
    public int SignalPercent { get; set; }
    public int RssiDbm { get; set; }
    public int FrequencyMhz { get; set; }
    public int Channel { get; set; }
    public string Band { get; set; } = "";
    public WifiBandFilter BandCategory { get; set; }
    public string PhyType { get; set; } = "";
    public bool IsCurrentConnected { get; set; }

    public string StatusTag => IsCurrentConnected ? "★ 連線" : "";
    public string ChannelDisplay => FrequencyMhz > 0 ? $"CH {Channel} ({FrequencyMhz} MHz)" : $"CH {Channel}";
    public string SignalDisplay => $"{SignalPercent}% ({RssiDbm} dBm)";
}

/// <summary>
/// 單一網路介面 IP 資訊
/// </summary>
public class NetworkAdapterIpInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string InterfaceType { get; set; } = "";
    public bool IsWifi { get; set; }
    public string IpV4 { get; set; } = "-";
    public string SubnetMask { get; set; } = "-";
    public string IpV6 { get; set; } = "-";
    public string Gateway { get; set; } = "-";
    public string DnsServers { get; set; } = "-";
    public string MacAddress { get; set; } = "-";
    public double SpeedMbps { get; set; }
}

/// <summary>
/// 單次完整掃描快照
/// </summary>
public class NetworkSnapshot
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public WifiStatusInfo Wifi { get; set; } = new();
    public string PrimaryWifiIp { get; set; } = "-";
    public string PrimaryLanIp { get; set; } = "-";
    public string DisplayPrimaryIp { get; set; } = "-";
    public string PublicIp { get; set; } = "點擊查詢";
    public List<NetworkAdapterIpInfo> ActiveAdapters { get; set; } = new();
    public List<NearbyWifiEntry> NearbyNetworks { get; set; } = new();
}
