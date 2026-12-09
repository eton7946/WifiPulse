using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using WifiPulse.Models;

namespace WifiPulse.Services;

public class NetworkScannerService
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private string _cachedPublicIp = "點擊查詢";

    public async Task<NetworkSnapshot> CaptureSnapshotAsync(bool includePing = true)
    {
        return await Task.Run(async () =>
        {
            var snapshot = new NetworkSnapshot
            {
                Timestamp = DateTime.Now,
                PublicIp = _cachedPublicIp
            };

            // 1. 收集網路介面與 IP 資訊
            CollectAdapterIps(snapshot);

            // 2. 收集原生 Wi-Fi 訊號與周邊頻段資訊
            CollectWifiStatus(snapshot);

            // 3. 決定主要顯示 IP (優先顯示 Wi-Fi IPv4，若未連 Wi-Fi 則顯示有線網路 IPv4)
            if (IsValidRoutableIp(snapshot.PrimaryWifiIp))
            {
                snapshot.DisplayPrimaryIp = snapshot.PrimaryWifiIp;
            }
            else if (IsValidRoutableIp(snapshot.PrimaryLanIp))
            {
                snapshot.DisplayPrimaryIp = snapshot.PrimaryLanIp;
            }
            else if (snapshot.PrimaryWifiIp != "-")
            {
                snapshot.DisplayPrimaryIp = snapshot.PrimaryWifiIp;
            }
            else
            {
                snapshot.DisplayPrimaryIp = "無有效 IP";
            }

            // 4. Ping 預設閘道測試延遲
            if (includePing)
            {
                var wifiAdapter = snapshot.ActiveAdapters.FirstOrDefault(a => a.IsWifi && a.Gateway != "-");
                var targetGateway = wifiAdapter?.Gateway
                    ?? snapshot.ActiveAdapters.FirstOrDefault(a => a.Gateway != "-")?.Gateway;

                if (!string.IsNullOrWhiteSpace(targetGateway) && targetGateway != "-")
                {
                    var firstGw = targetGateway.Split(',')[0].Trim();
                    snapshot.Wifi.GatewayPingMs = await PingHostAsync(firstGw);
                }
            }

            return snapshot;
        });
    }

    public async Task<string> RefreshPublicIpAsync()
    {
        try
        {
            var ip = (await SharedHttpClient.GetStringAsync("https://api.ipify.org")).Trim();
            if (!string.IsNullOrEmpty(ip))
            {
                _cachedPublicIp = ip;
            }
        }
        catch
        {
            _cachedPublicIp = "無法連線外網";
        }
        return _cachedPublicIp;
    }

    /// <summary>
    /// 觸發 Wi-Fi 網卡重新掃描周邊各頻段 (2.4G / 5G / 6G) 訊號
    /// </summary>
    public void TriggerWifiRescan()
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr ifaceListPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0)
                return;

            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out ifaceListPtr) != 0 || ifaceListPtr == IntPtr.Zero)
                return;

            int count = Marshal.ReadInt32(ifaceListPtr, 0);
            IntPtr currentPtr = IntPtr.Add(ifaceListPtr, 8);
            int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(currentPtr);
                Guid guid = info.InterfaceGuid;
                WlanScan(clientHandle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                currentPtr = IntPtr.Add(currentPtr, infoSize);
            }
        }
        catch
        {
            // 忽略硬體掃描權限或忙碌例外
        }
        finally
        {
            if (ifaceListPtr != IntPtr.Zero) WlanFreeMemory(ifaceListPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private static async Task<long?> PingHostAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 1000);
            if (reply.Status == IPStatus.Success)
            {
                return reply.RoundtripTime;
            }
        }
        catch
        {
            // 忽略 ICMP 封鎖
        }
        return null;
    }

    private static bool IsValidRoutableIp(string ip)
    {
        return !string.IsNullOrWhiteSpace(ip)
               && ip != "-"
               && !ip.StartsWith("169.254.");
    }

    private static void CollectAdapterIps(NetworkSnapshot snapshot)
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                          && ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(ni => ni.OperationalStatus == OperationalStatus.Up)
                .ThenByDescending(ni => ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);

            foreach (var ni in interfaces)
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                var ipProps = ni.GetIPProperties();
                var ipv4List = new List<string>();
                var maskList = new List<string>();
                var ipv6List = new List<string>();

                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string ipStr = unicast.Address.ToString();
                        // 優先把非 169.254 排前面
                        if (ipStr.StartsWith("169.254."))
                        {
                            ipv4List.Add(ipStr);
                            maskList.Add(unicast.IPv4Mask?.ToString() ?? "-");
                        }
                        else
                        {
                            ipv4List.Insert(0, ipStr);
                            maskList.Insert(0, unicast.IPv4Mask?.ToString() ?? "-");
                        }
                    }
                    else if (unicast.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        string v6 = unicast.Address.ToString();
                        int pctIdx = v6.IndexOf('%');
                        if (pctIdx > 0) v6 = v6[..pctIdx];
                        ipv6List.Add(v6);
                    }
                }

                if (ipv4List.Count == 0 && ipv6List.Count == 0)
                    continue;

                bool isWifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                string primaryV4 = ipv4List.FirstOrDefault() ?? "-";

                var gateways = ipProps.GatewayAddresses
                    .Where(g => g.Address.AddressFamily == AddressFamily.InterNetwork && g.Address.ToString() != "0.0.0.0")
                    .Select(g => g.Address.ToString())
                    .ToList();

                var dnsList = ipProps.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                    .Select(d => d.ToString())
                    .ToList();

                var macBytes = ni.GetPhysicalAddress().GetAddressBytes();
                string mac = macBytes.Length > 0
                    ? string.Join(":", macBytes.Select(b => b.ToString("X2")))
                    : "-";

                var adapterInfo = new NetworkAdapterIpInfo
                {
                    Name = ni.Name,
                    Description = ni.Description,
                    InterfaceType = isWifi ? "Wi-Fi" : "乙太網路 / 其他",
                    IsWifi = isWifi,
                    IpV4 = ipv4List.Count > 0 ? string.Join(", ", ipv4List) : "-",
                    SubnetMask = maskList.FirstOrDefault() ?? "-",
                    IpV6 = ipv6List.FirstOrDefault() ?? "-",
                    Gateway = gateways.Count > 0 ? string.Join(", ", gateways) : "-",
                    DnsServers = dnsList.Count > 0 ? string.Join(", ", dnsList) : "-",
                    MacAddress = mac,
                    SpeedMbps = ni.Speed > 0 ? Math.Round(ni.Speed / 1_000_000.0, 1) : 0
                };

                snapshot.ActiveAdapters.Add(adapterInfo);

                if (isWifi && snapshot.PrimaryWifiIp == "-" && primaryV4 != "-")
                {
                    snapshot.PrimaryWifiIp = primaryV4;
                }
                else if (!isWifi && !ni.Name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase)
                         && IsValidRoutableIp(primaryV4) && snapshot.PrimaryLanIp == "-")
                {
                    snapshot.PrimaryLanIp = primaryV4;
                }
            }
        }
        catch
        {
            // 防呆保護
        }
    }

    private static void CollectWifiStatus(NetworkSnapshot snapshot)
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr ifaceListPtr = IntPtr.Zero;

        try
        {
            uint result = WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle);
            if (result != 0 || clientHandle == IntPtr.Zero)
                return;

            result = WlanEnumInterfaces(clientHandle, IntPtr.Zero, out ifaceListPtr);
            if (result != 0 || ifaceListPtr == IntPtr.Zero)
                return;

            int count = Marshal.ReadInt32(ifaceListPtr, 0);
            if (count <= 0)
                return;

            snapshot.Wifi.HasWifiAdapter = true;
            IntPtr currentPtr = IntPtr.Add(ifaceListPtr, 8);
            int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            // 尋找已連線的介面，否則取第一張 Wi-Fi 網卡
            WLAN_INTERFACE_INFO selectedInfo = default;
            bool found = false;

            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(currentPtr);
                if (!found || info.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected)
                {
                    selectedInfo = info;
                    found = true;
                    if (info.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected)
                        break;
                }
                currentPtr = IntPtr.Add(currentPtr, infoSize);
            }

            if (!found)
                return;

            snapshot.Wifi.AdapterDescription = selectedInfo.strInterfaceDescription ?? "-";
            var matchedNic = snapshot.ActiveAdapters.FirstOrDefault(a => a.IsWifi);
            snapshot.Wifi.AdapterName = matchedNic?.Name ?? "Wi-Fi";

            Guid ifaceGuid = selectedInfo.InterfaceGuid;

            // 先讀取周邊 BSS 清單 (可同時用來補齊目前連線 AP 的精確中心頻率 MHz 與 RSSI dBm)
            var bssEntries = QueryBssList(clientHandle, ifaceGuid);

            if (selectedInfo.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected)
            {
                QueryCurrentConnection(clientHandle, ifaceGuid, snapshot.Wifi);

                // 比對目前連線 BSSID 以取得精確中心頻率 (MHz) 與真實 RSSI
                foreach (var entry in bssEntries)
                {
                    if (string.Equals(entry.Bssid, snapshot.Wifi.Bssid, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.IsCurrentConnected = true;
                        if (entry.FrequencyMhz > 0)
                        {
                            snapshot.Wifi.FrequencyMhz = entry.FrequencyMhz;
                            if (snapshot.Wifi.Channel <= 0)
                                snapshot.Wifi.Channel = entry.Channel;
                        }
                        if (snapshot.Wifi.RssiDbm == -100 && entry.RssiDbm < 0)
                        {
                            snapshot.Wifi.RssiDbm = entry.RssiDbm;
                        }
                    }
                }

                // 根據 FrequencyMhz 或 Channel 判定 2.4 GHz / 5 GHz / 6 GHz
                DetermineBand(snapshot.Wifi);
            }

            // 整理周邊網路清單（依訊號強度排序）
            snapshot.NearbyNetworks = bssEntries
                .OrderByDescending(b => b.IsCurrentConnected)
                .ThenByDescending(b => b.SignalPercent)
                .ThenByDescending(b => b.RssiDbm)
                .ToList();
        }
        catch
        {
            // 防呆保護
        }
        finally
        {
            if (ifaceListPtr != IntPtr.Zero) WlanFreeMemory(ifaceListPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private static void QueryCurrentConnection(IntPtr clientHandle, Guid ifaceGuid, WifiStatusInfo wifi)
    {
        IntPtr connPtr = IntPtr.Zero;
        try
        {
            uint res = WlanQueryInterface(
                clientHandle,
                ref ifaceGuid,
                WLAN_INTF_OPCODE.wlan_intf_opcode_current_connection,
                IntPtr.Zero,
                out uint dataSize,
                out connPtr,
                IntPtr.Zero);

            if (res == 0 && connPtr != IntPtr.Zero && dataSize >= Marshal.SizeOf<WLAN_CONNECTION_ATTRIBUTES>())
            {
                var conn = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(connPtr);
                wifi.IsConnected = conn.isState == WLAN_INTERFACE_STATE.wlan_interface_state_connected;

                var assoc = conn.wlanAssociationAttributes;
                int ssidLen = (int)Math.Min(assoc.dot11Ssid.uSSIDLength, 32);
                wifi.Ssid = ssidLen > 0
                    ? Encoding.UTF8.GetString(assoc.dot11Ssid.ucSSID, 0, ssidLen)
                    : "(隱藏的網路)";

                wifi.Bssid = string.Join(":", assoc.dot11Bssid.Select(b => b.ToString("X2")));
                wifi.SignalPercent = (int)Math.Clamp(assoc.wlanSignalQuality, 0, 100);
                wifi.RxRateMbps = Math.Round(assoc.ulRxRate / 1000.0, 1);
                wifi.TxRateMbps = Math.Round(assoc.ulTxRate / 1000.0, 1);
                wifi.PhyType = FormatPhyType(assoc.dot11PhyType);

                var sec = conn.wlanSecurityAttributes;
                wifi.Security = sec.bSecurityEnabled != 0
                    ? $"{FormatAuth(sec.dot11AuthAlgorithm)} / {FormatCipher(sec.dot11CipherAlgorithm)}"
                    : "開放式 (無加密)";
            }
        }
        finally
        {
            if (connPtr != IntPtr.Zero) WlanFreeMemory(connPtr);
        }

        // 查詢 Channel
        IntPtr chPtr = IntPtr.Zero;
        try
        {
            if (WlanQueryInterface(clientHandle, ref ifaceGuid, WLAN_INTF_OPCODE.wlan_intf_opcode_channel_number,
                IntPtr.Zero, out uint chSize, out chPtr, IntPtr.Zero) == 0 && chPtr != IntPtr.Zero && chSize >= 4)
            {
                wifi.Channel = Marshal.ReadInt32(chPtr);
            }
        }
        finally
        {
            if (chPtr != IntPtr.Zero) WlanFreeMemory(chPtr);
        }

        // 查詢真實 RSSI (dBm)
        IntPtr rssiPtr = IntPtr.Zero;
        try
        {
            if (WlanQueryInterface(clientHandle, ref ifaceGuid, WLAN_INTF_OPCODE.wlan_intf_opcode_rssi,
                IntPtr.Zero, out uint rssiSize, out rssiPtr, IntPtr.Zero) == 0 && rssiPtr != IntPtr.Zero && rssiSize >= 4)
            {
                wifi.RssiDbm = Marshal.ReadInt32(rssiPtr);
            }
            else if (wifi.IsConnected)
            {
                // 標準近似換算: 0% -> -100 dBm, 100% -> -50 dBm
                wifi.RssiDbm = -100 + (wifi.SignalPercent / 2);
            }
        }
        finally
        {
            if (rssiPtr != IntPtr.Zero) WlanFreeMemory(rssiPtr);
        }
    }

    private static List<NearbyWifiEntry> QueryBssList(IntPtr clientHandle, Guid ifaceGuid)
    {
        var list = new List<NearbyWifiEntry>();
        IntPtr bssListPtr = IntPtr.Zero;

        try
        {
            uint res = WlanGetNetworkBssList(
                clientHandle,
                ref ifaceGuid,
                IntPtr.Zero,
                3, // dot11_bss_type_any
                false,
                IntPtr.Zero,
                out bssListPtr);

            if (res != 0 || bssListPtr == IntPtr.Zero)
                return list;

            uint totalSize = (uint)Marshal.ReadInt32(bssListPtr, 0);
            int numItems = Marshal.ReadInt32(bssListPtr, 4);
            if (numItems <= 0 || totalSize < 8)
                return list;

            // WLAN_BSS_ENTRY 固定大小為 360 bytes (Windows SDK wlanapi.h 標準佈局)
            const int entrySize = 360;
            IntPtr entryPtr = IntPtr.Add(bssListPtr, 8);

            for (int i = 0; i < numItems; i++)
            {
                if (8 + (i + 1) * entrySize > totalSize)
                    break;

                int ssidLen = Math.Clamp(Marshal.ReadInt32(entryPtr, 0), 0, 32);
                byte[] ssidBytes = new byte[ssidLen];
                if (ssidLen > 0)
                {
                    Marshal.Copy(IntPtr.Add(entryPtr, 4), ssidBytes, 0, ssidLen);
                }
                string ssid = ssidLen > 0 ? Encoding.UTF8.GetString(ssidBytes) : "(隱藏 SSID)";

                byte[] bssidBytes = new byte[6];
                Marshal.Copy(IntPtr.Add(entryPtr, 40), bssidBytes, 0, 6);
                string bssid = string.Join(":", bssidBytes.Select(b => b.ToString("X2")));

                uint phyType = (uint)Marshal.ReadInt32(entryPtr, 52);
                int rssi = Marshal.ReadInt32(entryPtr, 56);
                int linkQuality = Math.Clamp(Marshal.ReadInt32(entryPtr, 60), 0, 100);
                uint freqKhz = (uint)Marshal.ReadInt32(entryPtr, 92);
                int freqMhz = (int)(freqKhz / 1000);

                var (bandStr, bandCat, ch) = ParseFrequencyMhz(freqMhz);

                list.Add(new NearbyWifiEntry
                {
                    Ssid = ssid,
                    Bssid = bssid,
                    RssiDbm = rssi,
                    SignalPercent = linkQuality,
                    FrequencyMhz = freqMhz,
                    Channel = ch,
                    Band = bandStr,
                    BandCategory = bandCat,
                    PhyType = FormatPhyType(phyType)
                });

                entryPtr = IntPtr.Add(entryPtr, entrySize);
            }
        }
        catch
        {
            // 防呆保護
        }
        finally
        {
            if (bssListPtr != IntPtr.Zero) WlanFreeMemory(bssListPtr);
        }

        return list;
    }

    private static void DetermineBand(WifiStatusInfo wifi)
    {
        if (wifi.FrequencyMhz > 0)
        {
            var (bandStr, bandCat, ch) = ParseFrequencyMhz(wifi.FrequencyMhz);
            wifi.Band = bandStr;
            wifi.BandCategory = bandCat;
            if (wifi.Channel <= 0) wifi.Channel = ch;
            return;
        }

        if (wifi.Channel >= 1 && wifi.Channel <= 14)
        {
            wifi.Band = "2.4 GHz";
            wifi.BandCategory = WifiBandFilter.Band24GHz;
            wifi.FrequencyMhz = wifi.Channel == 14 ? 2484 : 2407 + wifi.Channel * 5;
        }
        else if (wifi.Channel >= 32 && wifi.Channel <= 177)
        {
            wifi.Band = "5 GHz";
            wifi.BandCategory = WifiBandFilter.Band5GHz;
            wifi.FrequencyMhz = 5000 + wifi.Channel * 5;
        }
        else if (wifi.Channel > 0)
        {
            wifi.Band = "6 GHz";
            wifi.BandCategory = WifiBandFilter.Band6GHz;
        }
        else
        {
            wifi.Band = "未知頻段";
            wifi.BandCategory = WifiBandFilter.All;
        }
    }

    private static (string BandStr, WifiBandFilter Category, int Channel) ParseFrequencyMhz(int mhz)
    {
        if (mhz >= 2412 && mhz <= 2484)
        {
            int ch = mhz == 2484 ? 14 : (mhz - 2407) / 5;
            return ("2.4 GHz", WifiBandFilter.Band24GHz, ch);
        }
        if (mhz >= 5150 && mhz <= 5895)
        {
            int ch = (mhz - 5000) / 5;
            return ("5 GHz", WifiBandFilter.Band5GHz, ch);
        }
        if (mhz >= 5925 && mhz <= 7125)
        {
            int ch = (mhz - 5950) / 5;
            if (ch <= 0) ch = 1;
            return ("6 GHz", WifiBandFilter.Band6GHz, ch);
        }
        return ("其他", WifiBandFilter.All, 0);
    }

    private static string FormatPhyType(uint phy) => phy switch
    {
        1 or 2 or 5 => "802.11b",
        4 => "802.11a",
        6 => "802.11g",
        7 => "802.11n (Wi-Fi 4)",
        8 => "802.11ac (Wi-Fi 5)",
        9 => "802.11ad",
        10 => "802.11ax (Wi-Fi 6/6E)",
        11 => "802.11be (Wi-Fi 7)",
        _ => $"802.11 ({phy})"
    };

    private static string FormatAuth(uint auth) => auth switch
    {
        1 => "Open",
        2 => "WEP",
        3 => "WPA-Enterprise",
        4 => "WPA-Personal",
        5 => "WPA-None",
        6 => "WPA2-Enterprise",
        7 => "WPA2-Personal",
        8 => "WPA3-Enterprise (192-bit)",
        9 => "WPA3-Personal (SAE)",
        10 => "Enhanced Open (OWE)",
        11 => "WPA3-Enterprise",
        _ => $"Auth({auth})"
    };

    private static string FormatCipher(uint cipher) => cipher switch
    {
        0 => "None",
        1 or 5 => "WEP",
        2 => "TKIP",
        4 => "AES-CCMP",
        8 or 9 => "AES-GCMP",
        _ => $"Cipher({cipher})"
    };

    #region Win32 Native Wi-Fi (wlanapi.dll) P/Invoke

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanOpenHandle(
        uint dwClientVersion,
        IntPtr pReserved,
        out uint pdwNegotiatedVersion,
        out IntPtr phClientHandle);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanCloseHandle(
        IntPtr hClientHandle,
        IntPtr pReserved);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanEnumInterfaces(
        IntPtr hClientHandle,
        IntPtr pReserved,
        out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanQueryInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        WLAN_INTF_OPCODE OpCode,
        IntPtr pReserved,
        out uint pdwDataSize,
        out IntPtr ppData,
        IntPtr pWlanOpcodeValueType);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanGetNetworkBssList(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        IntPtr pDot11Ssid,
        uint dot11BssType,
        [MarshalAs(UnmanagedType.Bool)] bool bSecurityEnabled,
        IntPtr pReserved,
        out IntPtr ppWlanBssList);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern uint WlanScan(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        IntPtr pDot11Ssid,
        IntPtr pIeData,
        IntPtr pReserved);

    [DllImport("wlanapi.dll", SetLastError = true)]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    private enum WLAN_INTERFACE_STATE
    {
        wlan_interface_state_not_ready = 0,
        wlan_interface_state_connected = 1,
        wlan_interface_state_ad_hoc_network_formed = 2,
        wlan_interface_state_disconnecting = 3,
        wlan_interface_state_disconnected = 4,
        wlan_interface_state_associating = 5,
        wlan_interface_state_discovering = 6,
        wlan_interface_state_authenticating = 7
    }

    private enum WLAN_INTF_OPCODE
    {
        wlan_intf_opcode_current_connection = 7,
        wlan_intf_opcode_channel_number = 8,
        wlan_intf_opcode_rssi = 0x10000102
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public WLAN_INTERFACE_STATE isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOT11_SSID
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] ucSSID;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID dot11Ssid;
        public uint dot11BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] dot11Bssid;
        public uint dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_SECURITY_ATTRIBUTES
    {
        public int bSecurityEnabled;
        public int bOneXEnabled;
        public uint dot11AuthAlgorithm;
        public uint dot11CipherAlgorithm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_ATTRIBUTES
    {
        public WLAN_INTERFACE_STATE isState;
        public uint wlanConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strProfileName;
        public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
        public WLAN_SECURITY_ATTRIBUTES wlanSecurityAttributes;
    }

    #endregion
}
