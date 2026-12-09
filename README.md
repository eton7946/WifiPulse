# WifiPulse

> 輕量級 Windows Wi-Fi 訊號脈搏、頻段掃描、多網卡 IP 顯示與連線履歷 (CSV Log) 系統匣監測工具。  
> *Lightweight Windows system-tray monitor for Wi-Fi signal quality, band/frequency scanning, IP display, and CSV history logging.*

![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6)
![Framework](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4)
![Zero Dependencies](https://img.shields.io/badge/Dependencies-Zero%20Third--Party-22C55E)

---

## 專案特色 (Features)

- **自訂測試週期與 Wi-Fi 頻率篩選**
  - **測試週期**：支援 `每 1 秒`、`2 秒`、`5 秒`、`10 秒`、`30 秒`、`60 秒` 定時偵測，或切換 `手動測試`。
  - **測試頻率（頻段）**：可選擇 `全部頻段`、`2.4 GHz`、`5 GHz`、`6 GHz`，即時檢視指定頻段的連線訊號或周邊最強基地台訊號（`%`、`RSSI dBm`、中心頻率 `MHz` 與 `Channel`）。
- **原生 Win32 低耗能偵測（零黑窗、不受系統語系影響）**
  - 直接透過 Windows 原生 `wlanapi.dll` 與 `NetworkInterface` 記憶體介面讀取，不呼叫外部 `cmd / netsh` 子行程，背景常駐 CPU 使用率趨近 `0%`。
- **完整測試履歷自動寫入 (CSV History Logger)**
  - 每次測試自動寫入 `logs/wifipulse_log_YYYY-MM-DD.csv`（按日自動分檔）。
  - 採用 **UTF-8 with BOM** 編碼，直接以 Microsoft Excel 開啟繁體中文不亂碼，並具備檔案共享讀寫與鎖定備援保護。
  - 每筆完整記錄 20 項指標：時間、觸發方式、連線狀態、SSID、BSSID、訊號 `%`、RSSI `dBm`、品質評級、頻段、頻道、中心頻率 `MHz`、篩選頻段、上下傳速率 `Mbps`、閘道 Ping 延遲 `ms`、Wi-Fi IPv4、預設閘道、有線網路 IPv4、無線協定與安全性。
- **IP 顯示與一鍵複製**
  - 自動識別並優先呈現 **Wi-Fi IPv4** 與 **有線網路 IPv4**，支援一鍵複製、外網公網 IP 查詢，以及本機完整網卡清單（雙擊清單列即可複製該介面 IP）。
- **簡單 / 詳細雙模式切換**
  - **簡單模式**：精巧深色卡片（支援視窗置頂），專注呈現即時訊號柱、百分比、`dBm` 與核心 IP。
  - **詳細模式**：展開最近 36 次訊號趨勢圖、連線參數，以及「測試履歷追蹤」、「各頻段 Wi-Fi 訊號掃描」、「本機網路介面與詳細 IP」三大分頁。
- **系統匣 (System Tray) 動態圖示常駐**
  - 系統匣圖示隨即時 Wi-Fi 訊號強弱動態變換格數與顏色（綠 / 藍 / 黃 / 紅 / 未連線）。
  - 滑鼠移上即時預覽 `SSID`、`訊號%`、`頻段` 與 `IP`；右鍵選單可直接切換模式、調整測試週期與頻率、開關 Log 或開啟今日 CSV 履歷。

---

## 專案結構 (Project Structure)

```text
WifiPulse/
├── App.xaml / App.xaml.cs               # 應用程式入口、單一實例鎖定與全域深色樣式
├── MainWindow.xaml / MainWindow.xaml.cs # 簡單/詳細雙模式主視窗與系統匣互動控制
├── Models/
│   └── NetworkModels.cs                 # Wi-Fi 狀態、周邊頻段基地台與網卡 IP 資料模型
├── Services/
│   ├── NetworkScannerService.cs         # Win32 wlanapi.dll P/Invoke、IP 與閘道 Ping 偵測
│   ├── TestLoggerService.cs             # 按日分檔 CSV 測試履歷寫入服務 (UTF-8 BOM)
│   └── TrayIconHelper.cs                # 動態系統匣訊號柱圖示繪製與 GDI 資源管理
└── WifiPulse.csproj                     # .NET 9 Windows WPF 專案設定檔
```

---

## 快速開始與建置 (Getting Started)

### 環境需求
- Windows 10 / Windows 11 (x64)
- [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)（開發編譯時需要）

### 開發執行
```powershell
dotnet run -c Release
```

### 打包為單一執行檔 (`WifiPulse.exe`)
```powershell
# 依賴系統已安裝之 .NET Desktop Runtime（體積輕巧）
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\publish

# 或打包為免安裝 Runtime 的獨立單一執行檔（適合發佈至 GitHub Releases）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o .\publish-standalone
```

---

## CSV 履歷欄位說明 (Log Schema)

程式執行後會自動於執行目錄建立 `logs\wifipulse_log_YYYY-MM-DD.csv`，包含以下欄位：

| 欄位名稱 | 說明 | 範例值 |
| :--- | :--- | :--- |
| `紀錄時間` | 測試時間戳記 | `2026-12-09 11:04:00` |
| `觸發方式` | `啟動` / `自動` / `手動` | `自動` |
| `連線狀態` | `已連線` / `未連線` / `無Wi-Fi網卡` | `已連線` |
| `SSID` / `BSSID` | 連線基地台名稱與實體位址 | `Office_WiFi` / `AE:8B:A9:10:8A:47` |
| `訊號強度(%)` / `RSSI(dBm)` | 訊號品質百分比與真實接收功率 | `82` / `-59` |
| `頻段` / `頻道` / `中心頻率(MHz)` | 無線頻段與中心頻率 | `5 GHz` / `157` / `5785` |
| `下載速率(Mbps)` / `上傳速率(Mbps)` | 目前協商連線速率 | `459` / `574` |
| `閘道Ping延遲(ms)` | 預設閘道 ICMP 往返延遲 | `2` |
| `Wi-Fi_IPv4` / `有線網路_IPv4` | 本機主要網路位址 | `192.168.22.120` / `10.136.126.163` |
