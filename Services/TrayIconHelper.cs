using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace WifiPulse.Services;

public static class TrayIconHelper
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>
    /// 根據訊號強度動態繪製 32x32 系統匣圖示（記得由呼叫端釋放舊 Icon）
    /// </summary>
    public static Icon CreateSignalIcon(bool isConnected, int signalPercent)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            Color activeColor;
            int activeBars;

            if (!isConnected)
            {
                activeColor = Color.FromArgb(148, 163, 184);
                activeBars = 0;
            }
            else if (signalPercent >= 75)
            {
                activeColor = Color.FromArgb(34, 197, 94);   // 綠
                activeBars = 4;
            }
            else if (signalPercent >= 50)
            {
                activeColor = Color.FromArgb(56, 189, 248);  // 亮藍
                activeBars = 3;
            }
            else if (signalPercent >= 25)
            {
                activeColor = Color.FromArgb(250, 204, 21);  // 黃
                activeBars = 2;
            }
            else
            {
                activeColor = Color.FromArgb(248, 113, 113); // 紅
                activeBars = 1;
            }

            using var activeBrush = new SolidBrush(activeColor);
            using var inactiveBrush = new SolidBrush(Color.FromArgb(90, 148, 163, 184));

            // 繪製 4 根圓角訊號柱
            int[] heights = { 8, 14, 20, 26 };
            int barWidth = 5;
            int gap = 2;
            int startX = 3;
            int bottomY = 29;

            for (int i = 0; i < 4; i++)
            {
                int h = heights[i];
                int x = startX + i * (barWidth + gap);
                int y = bottomY - h;
                var rect = new Rectangle(x, y, barWidth, h);
                FillRoundedRect(g, i < activeBars ? activeBrush : inactiveBrush, rect, 2);
            }

            if (!isConnected)
            {
                using var crossPen = new Pen(Color.FromArgb(248, 113, 113), 2.5f);
                g.DrawLine(crossPen, 4, 6, 14, 16);
                g.DrawLine(crossPen, 14, 6, 4, 16);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static void FillRoundedRect(Graphics g, Brush brush, Rectangle rect, int radius)
    {
        using var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
    }
}
