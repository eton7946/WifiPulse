using System.IO;
using System.Text.Json;
using System.Threading;
using WifiPulse.Models;
using WifiPulse.Services;

namespace WifiPulse;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        // 支援 --self-test 快速診斷模式（驗證偵測模組與 CSV 履歷寫入）
        if (e.Args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var scanner = new NetworkScannerService();
            var logger = new TestLoggerService();
            var snap = await scanner.CaptureSnapshotAsync(includePing: true);
            logger.WriteLog(snap, WifiBandFilter.All, "自我測試");
            string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true });
            string outPath = Path.Combine(AppContext.BaseDirectory, "self-test-result.json");
            await File.WriteAllTextAsync(outPath, json);
            Shutdown(0);
            return;
        }

        _singleInstanceMutex = new Mutex(true, "WifiPulse_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "WifiPulse 已經在執行中（請檢查右下角系統匣）。",
                "WifiPulse",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        if (_singleInstanceMutex != null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
