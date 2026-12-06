using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RagBot.Core;

namespace RagBot.Core
{
    /// <summary>
    /// เชื่อมต่อกับ Process จริง (ไม่มีข้อมูลจำลอง)
    /// 1. ข้อมูล OS: ชื่อโปรเซส, ชื่อหน้าต่าง, หน่วยความจำ
    /// 2. Pixel Vision: อ่าน HP%/SP% จากภาพจอ (แถบสี bar)
    /// 3. จับภาพหน้าจอ (PrintWindow, ถ้าดำสลับ CopyFromScreen อัตโนมัติ)
    /// </summary>
    public class RealProcessAdapter : IGamePort
    {
        private readonly int _pid;
        private readonly Process _process;

        // ----- Pixel Vision (อ่านจากภาพจอ) -----
        private BarAnchor _hpBar, _spBar;             // bar ใต้ตัวละคร (fallback)
        private PanelStat _panelHp, _panelSp;         // bar ในกรอบข้อมูลพื้นฐาน (หลัก)
        private DateTime _nextVision = DateTime.MinValue;
        private int _lastHpPct = -1, _lastSpPct = -1;
        public bool VisionEnabled => (_panelHp != null && _panelHp.W > 0) || (_hpBar != null && _hpBar.FullWidth > 0);

        // ----- ส่ง input เข้าเกมจริง -----
        private GameInput _input;
        public GameInput Input => _input ??= new GameInput(() => SafeGet(() => _process.MainWindowHandle));

        public RealProcessAdapter(int pid)
        {
            _pid = pid;
            _process = Process.GetProcessById(pid);
            _process.Refresh();
        }

        public string ProcessName => SafeGet(() => _process.ProcessName) ?? "?";

        public void SetVisionAnchors(BarAnchor hp, BarAnchor sp)
        {
            _hpBar = hp; _spBar = sp;
        }

        /// <summary>ตั้งข้อมูล bar HP/SP ในกรอบข้อมูลพื้นฐาน (ตำแหน่งคงที่ - ใช้เป็นหลัก)</summary>
        public void SetPanelStats(PanelStat hp, PanelStat sp)
        {
            _panelHp = hp; _panelSp = sp;
        }

        // ==================== Observe ====================
        public async Task<GameSnapshot> ObserveAsync(CancellationToken ct)
        {
            try
            {
                _process.Refresh();
                if (_process.HasExited)
                    return new GameSnapshot { ProcessId = 0, LastUpdate = DateTime.Now };

                var snapshot = new GameSnapshot
                {
                    ProcessId = _pid,
                    ProcessName = ProcessName,
                    WindowTitle = SafeGet(() => _process.MainWindowTitle) ?? "",
                    MemoryMB = SafeGet(() => (int)(_process.WorkingSet64 / 1024 / 1024)),
                    LastUpdate = DateTime.Now
                };

                // HP/SP จากภาพจอ (ทำทุก ~1 วินาที ไม่ใช่ทุก tick เพื่อไม่ให้ CPU หนัก)
                if (VisionEnabled)
                {
                    if (DateTime.Now >= _nextVision)
                    {
                        UpdateVision();
                        _nextVision = DateTime.Now.AddSeconds(1);
                    }
                    snapshot.HP = _lastHpPct;   // ค่าเป็น % (0-100) จากภาพจอ
                    snapshot.SP = _lastSpPct;
                }
                else
                {
                    snapshot.HP = -1;  // -1 = vision ยังไม่คาลิเบรต
                    snapshot.SP = -1;
                }

                await Task.Delay(10, ct);
                return snapshot;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ อ่านข้อมูล Process ไม่ได้: {ex.Message}");
                return new GameSnapshot { ProcessId = 0, LastUpdate = DateTime.Now };
            }
        }

        private void UpdateVision()
        {
            try
            {
                using Bitmap bmp = CaptureBitmap();
                if (bmp == null) return;

                bool hpDone = false, spDone = false;

                // ---- หลัก: bar ในกรอบข้อมูลพื้นฐาน (ตำแหน่งคงที่ นับ pixel สีเติม) ----
                if (_panelHp != null && _panelHp.W > 0 && _panelHp.FullCount > 0)
                {
                    int cnt = ScreenVision.CountColor(bmp, _panelHp.X, _panelHp.Y, _panelHp.W,
                        (_panelHp.FillR, _panelHp.FillG, _panelHp.FillB), 30);
                    _lastHpPct = Math.Max(0, Math.Min(100, cnt * 100 / _panelHp.FullCount));
                    hpDone = true;
                }
                if (_panelSp != null && _panelSp.W > 0 && _panelSp.FullCount > 0)
                {
                    int cnt = ScreenVision.CountColor(bmp, _panelSp.X, _panelSp.Y, _panelSp.W,
                        (_panelSp.FillR, _panelSp.FillG, _panelSp.FillB), 30);
                    _lastSpPct = Math.Max(0, Math.Min(100, cnt * 100 / _panelSp.FullCount));
                    spDone = true;
                }

                // ---- Fallback: bar ใต้ตัวละคร (ต้องตามหาทุกเฟรม เพราะแนว bar ขยับตามตัวละคร) ----
                if (!hpDone || !spDone)
                {
                    var bars = ScreenVision.FindPlayerBars(bmp);
                    if (!hpDone && bars.HpFound && _hpBar != null && _hpBar.FullWidth > 0)
                        _lastHpPct = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * bars.HpLen / _hpBar.FullWidth)));
                    if (!spDone && bars.SpFound && _spBar != null && _spBar.FullWidth > 0)
                        _lastSpPct = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * bars.SpLen / _spBar.FullWidth)));
                }
            }
            catch
            {
                // จับภาพไม่ได้รอบนี้ - คงค่าเดิมไว้
            }
        }

        // ==================== Screen Capture ====================
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        private const uint PW_CLIENTONLY = 0x1;
        private const uint PW_RENDERFULLCONTENT = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>จับภาพหน้าต่างเกมเป็น Bitmap (คืน null ถ้าจับไม่ได้)</summary>
        public Bitmap CaptureBitmap()
        {
            IntPtr hwnd = SafeGet(() => _process.MainWindowHandle);
            if (hwnd == IntPtr.Zero) return null;

            Bitmap bmp = CaptureViaPrintWindow(hwnd);
            if (bmp == null || IsMostlyBlack(bmp))
            {
                bmp?.Dispose();
                bmp = CaptureViaScreen(hwnd);
            }
            return bmp;
        }

        /// <summary>จับภาพแล้วเซฟเป็นไฟล์ PNG ในโฟลเดอร์ - คืน path หรือ null</summary>
        public string CaptureScreen(string folderPath)
        {
            try
            {
                Bitmap bmp = CaptureBitmap();
                if (bmp == null)
                {
                    Console.WriteLine("⚠️ จับภาพไม่ได้ (ไม่พบหน้าต่างเกม / หน้าต่างถูกย่อ)");
                    return null;
                }

                Directory.CreateDirectory(folderPath);
                string path = Path.Combine(folderPath, $"game_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                bmp.Save(path, ImageFormat.Png);
                bmp.Dispose();
                return path;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ จับภาพไม่สำเร็จ: {ex.Message}");
                return null;
            }
        }

        private Bitmap CaptureViaPrintWindow(IntPtr hwnd)
        {
            try
            {
                if (!GetWindowRect(hwnd, out RECT rect)) return null;
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return null;

                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(hwnd, hdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT);
                    g.ReleaseHdc(hdc);
                    if (!ok) { bmp.Dispose(); return null; }
                }
                return bmp;
            }
            catch { return null; }
        }

        private Bitmap CaptureViaScreen(IntPtr hwnd)
        {
            try
            {
                if (!GetWindowRect(hwnd, out RECT rect)) return null;
                if (rect.Left <= -20000) return null; // ถูกย่อ

                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return null;

                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(rect.Left, rect.Top, 0, 0, bmp.Size);
                return bmp;
            }
            catch { return null; }
        }

        private static bool IsMostlyBlack(Bitmap bmp)
        {
            int dark = 0, total = 0;
            for (int x = 10; x < bmp.Width - 10; x += bmp.Width / 5)
                for (int y = 10; y < bmp.Height - 10; y += bmp.Height / 5)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R + c.G + c.B < 30) dark++;
                    total++;
                }
            return total > 0 && (double)dark / total > 0.95;
        }

        // ==================== Execute (ยัง dry-run จนต่อ policy) ====================
        public Task<ActionResult> ExecuteAsync(BotAction action, CancellationToken ct)
            => Task.FromResult(ActionResult.Success);

        private static T SafeGet<T>(Func<T> getter)
        {
            try { return getter(); }
            catch { return default; }
        }
    }
}
