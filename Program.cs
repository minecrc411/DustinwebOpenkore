using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RagBot.Core;

namespace RagBot
{
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            GameInput.MakeDpiAware();   // กัน DPI scaling เพี้ยน (จอ 125%/150%)
            Console.WriteLine("=== RagBot Starting (Real Process + Pixel Vision Mode) ===");

            // สั่งเจาะจง: dotnet run -- dustin → กรองเฉพาะโปรเซสที่ชื่อมีคำนั้น
            string processFilter = args.Length > 0 ? args[0] : "";

            // ----- 1) โหลด Config -----
            var config = BotConfig.Load("config.json");
            int selectedPid = config.SelectedGamePid;

            if (selectedPid > 0)
            {
                Console.WriteLine($"\n📂 PID ที่บันทึกไว้ล่าสุด: {selectedPid}");
                Console.Write("ใช้ต่อหรือไม่? (Enter = ใช้ต่อ, พิมพ์ s = เลือกใหม่): ");
                string ans = Console.ReadLine();
                if (!string.IsNullOrEmpty(ans) && ans.Trim().Equals("s", StringComparison.OrdinalIgnoreCase))
                    selectedPid = 0;
            }

            if (selectedPid <= 0)
            {
                selectedPid = ProcessScanner.ScanAndSelectProcess(processFilter);
                if (selectedPid <= 0)
                {
                    Console.WriteLine("ยกเลิก - ปิดโปรแกรม");
                    return;
                }
                config.SelectedGamePid = selectedPid;
                config.Save();
                Console.WriteLine($"💾 บันทึก PID {selectedPid} ลง config.json แล้ว");
            }

            // ----- 2) เชื่อมต่อ Process จริง -----
            RealProcessAdapter gamePort = TryConnect(selectedPid);
            while (gamePort == null)
            {
                Console.WriteLine("\nเชื่อมต่อไม่สำเร็จ - เลือก Process ใหม่");
                selectedPid = ProcessScanner.ScanAndSelectProcess(processFilter);
                if (selectedPid <= 0) return;
                config.SelectedGamePid = selectedPid;
                config.Save();
                gamePort = TryConnect(selectedPid);
            }

            Console.WriteLine($"\n✅ เชื่อมต่อ Process จริง: PID {selectedPid}");

            // ----- 3) Pixel Vision: Panel (หลัก) + bar ใต้ตัวละคร (fallback) -----
            PanelStat pHp = null, pSp = null;
            if (config.HpPanelW > 0)
            {
                pHp = new PanelStat { X = config.HpPanelX, Y = config.HpPanelY, W = config.HpPanelW, FillR = config.HpPanelR, FillG = config.HpPanelG, FillB = config.HpPanelB, FullCount = config.HpPanelFullCount };
                if (config.SpPanelW > 0)
                    pSp = new PanelStat { X = config.SpPanelX, Y = config.SpPanelY, W = config.SpPanelW, FillR = config.SpPanelR, FillG = config.SpPanelG, FillB = config.SpPanelB, FullCount = config.SpPanelFullCount };
                gamePort.SetPanelStats(pHp, pSp);
                Console.WriteLine($"✅ Pixel Vision (Panel) พร้อม: HP bar w={pHp.W} fill=({pHp.FillR},{pHp.FillG},{pHp.FillB}) full={pHp.FullCount}" +
                    (pSp != null ? $" | SP bar w={pSp.W} full={pSp.FullCount}" : ""));
            }
            if (config.HpBarFullWidth > 0)
            {
                gamePort.SetVisionAnchors(
                    new BarAnchor { X = config.HpBarX, Y = config.HpBarY, FullWidth = config.HpBarFullWidth },
                    new BarAnchor { X = config.SpBarX, Y = config.SpBarY, FullWidth = config.SpBarFullWidth });
                Console.WriteLine($"✅ (Fallback) bar ใต้ตัวละคร: HP เต็ม = {config.HpBarFullWidth}px, SP เต็ม = {config.SpBarFullWidth}px");
            }
            if (pHp == null && config.HpBarFullWidth == 0)
            {
                Console.WriteLine("\n⚠️ ยังไม่ได้คาลิเบรต - กด M (คาลิเบรต bar ในกรอบข้อมูลพื้นฐาน, HP/SP เต็มก่อน)");
                Console.WriteLine("   หรือกด K คาลิเบรต bar ใต้ตัวละครแบบอัตโนมัติ");
            }

            Console.WriteLine("\nคำสั่ง: Q = ออก | M = คาลิเบรต bar กรอบข้อมูลพื้นฐาน (HP/SP เต็มก่อน) | G = เก็บภาพ Panel | C = จับภาพจอ");
            Console.WriteLine("🚫 ส่ง key/mouse ถูกปิดถาวร (Gepard ตรวจจับได้) - โหมดนี้ = ตาอ่าน + แนะนำ");
            Console.WriteLine("แสดงผลเฉพาะเมื่อค่าเปลี่ยน\n");

            string lastTitle = "";
            int lastMem = -1, lastHp = int.MinValue, lastSp = int.MinValue;
            bool visionHintShown = false;
            DateTime nextCapture = DateTime.Now.AddSeconds(10);
            int capturedCount = 0;

            try
            {
                while (true)
                {
                    if (Console.KeyAvailable)
                    {
                        ConsoleKey key = Console.ReadKey(true).Key;
                        if (key == ConsoleKey.Q)
                        {
                            Console.WriteLine("\n🛑 ออกจากการตรวจสอบ (Q)");
                            break;
                        }
                        if (key == ConsoleKey.K) CalibrateVision(config, gamePort);
                        if (key == ConsoleKey.M) ManualCalibrate(config, gamePort);
                        if (key == ConsoleKey.G) GrabPanel(gamePort);
                        if (key == ConsoleKey.T)
                        {
                            // ❌ ปิดการใช้งาน: Gepard ตรวจจับ SendInput ได้ (โดน "Suspicious Program" เตะออกแล้ว)
                            // การตรวจจับถูกบันทึกเข้า server - ห้ามลองส่ง key/mouse อีก
                            Console.WriteLine("🚫 ปิดใช้งานการส่ง key (Gepard ตรวจจับได้และเตะออกแล้วเมื่อก่อนหน้า)");
                            Console.WriteLine("   โหมดที่ปลอดภัยต่อไป = Advisor: บอทอ่านจากจอ แล้ว 'แนะนำ' ว่าควรกดอะไร คุณกดเอง");
                        }
                        if (key == ConsoleKey.C) nextCapture = DateTime.Now;
                    }

                    var snapshot = await gamePort.ObserveAsync(CancellationToken.None);
                    if (snapshot.ProcessId == 0)
                    {
                        Console.WriteLine("\n🛑 Process ถูกปิดไปแล้ว - หยุดทำงาน");
                        break;
                    }

                    if ((snapshot.HP != lastHp || snapshot.SP != lastSp) && snapshot.HP >= 0)
                    {
                        Console.WriteLine($"[{snapshot.LastUpdate:HH:mm:ss}] HP: {snapshot.HP}% | SP: {snapshot.SP}%   (จากภาพจอ)");
                        lastHp = snapshot.HP; lastSp = snapshot.SP;
                    }
                    else if (snapshot.HP < 0 && !visionHintShown)
                    {
                        visionHintShown = true;
                        Console.WriteLine("⏳ ตอนนี้อ่านได้แค่ข้อมูล OS - กด K ตอน HP/SP เต็มเพื่อเริ่มอ่านแถบบ้างขอค่า HP/SP ได้");
                    }

                    if (snapshot.WindowTitle != lastTitle || snapshot.MemoryMB != lastMem)
                    {
                        Console.WriteLine($"   (OS) Mem: {snapshot.MemoryMB} MB | Title: '{snapshot.WindowTitle}'");
                        lastTitle = snapshot.WindowTitle; lastMem = snapshot.MemoryMB;
                    }

                    if (DateTime.Now >= nextCapture)
                    {
                        nextCapture = DateTime.Now.AddSeconds(10);
                        string path = gamePort.CaptureScreen("captures");
                        if (path != null) { capturedCount++; Console.WriteLine($"   📸 {path}"); }
                    }

                    await Task.Delay(500);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n⚠️ เกิดข้อผิดพลาด: {ex.Message}");
            }

            Console.WriteLine($"รวมภาพที่จับได้: {capturedCount} ภาพ");
            Console.WriteLine("=== RagBot Terminated ===");
        }

        // ==================== คาลิเบรตอัตโนมัติ (ไม่มี manual) ====================
        static void CalibrateVision(BotConfig config, RealProcessAdapter gamePort)
        {
            Console.WriteLine("\n--- คาลิเบรตแถบ HP/SP อัตโนมัติ ---");
            Console.WriteLine("จับภาพจอ... ตัวละคร HP/SP ต้องเต็ม และยืนนิ่งๆ ให้ bar ชัด");

            using Bitmap bmp = gamePort.CaptureBitmap();
            if (bmp == null)
            {
                Console.WriteLine("❌ จับภาพไม่ได้ - เช็คว่าหน้าต่างเกมไม่ถูกย่อ แล้วกด K ใหม่");
                return;
            }

            // bar อยู่ใต้ตัวละคร (กลางจอ) - กรองกลางจอเท่านั้น เพื่อไม่จับ minimap/UI มุมจอ
            var bars = ScreenVision.FindPlayerBars(bmp);

            if (!bars.HpFound && !bars.SpFound)
            {
                Console.WriteLine($"❌ หาแถบใต้ตัวละครไม่เจอ (ภาพ {bmp.Width}x{bmp.Height})");
                string dbg = SaveDebug(bmp, null, null);
                Console.WriteLine($"   ภาพเซฟไว้เช็คสี: {dbg} - ส่งมาให้ผมดูได้");
                return;
            }

            int hpW = bars.HpFound ? bars.HpLen : 0;
            int spW = bars.SpFound ? bars.SpLen : 0;

            if (bars.HpFound) { config.HpBarX = bars.HpX; config.HpBarY = bars.HpY; config.HpBarFullWidth = bars.HpLen; Console.WriteLine($"🟢 HP bar: ({bars.HpX},{bars.HpY}) ความยาวเต็ม {bars.HpLen}px"); }
            if (bars.SpFound) { config.SpBarX = bars.SpX; config.SpBarY = bars.SpY; config.SpBarFullWidth = bars.SpLen; Console.WriteLine($"🔵 SP bar: ({bars.SpX},{bars.SpY}) ความยาวเต็ม {bars.SpLen}px"); }

            string marked = SaveDebug(bmp,
                bars.HpFound ? (bars.HpX, bars.HpY, bars.HpLen) : ((int x, int y, int w)?)null,
                bars.SpFound ? (bars.SpX, bars.SpY, bars.SpLen) : ((int x, int y, int w)?)null);

            config.Save();
            gamePort.SetVisionAnchors(
                bars.HpFound ? new BarAnchor { X = bars.HpX, Y = bars.HpY, FullWidth = bars.HpLen } : null,
                bars.SpFound ? new BarAnchor { X = bars.SpX, Y = bars.SpY, FullWidth = bars.SpLen } : null);

            Console.WriteLine($"💾 บันทึกแล้ว - จากนี้โชว์ HP%/SP% ตอนค่าเปลี่ยน (ภาพตรวจกรอบ: {marked})");
            if (hpW == 0) Console.WriteLine("⚠️ HP bar หาไม่เจอ - ลองให้ตัวละครยืนกลางจอแล้วกด K ใหม่");
            if (spW == 0) Console.WriteLine("⚠️ SP bar หรือไม่เห็นสีน้ำเงินใกล้ HP - ตรวจสอบภาพ marked");
        }

        // ==================== คาลิเบรตด้วยเมาส์: bar ในกรอบข้อมูลพื้นฐาน (แม่นสุด - ใช้เป็นหลัก) ====================
        static void ManualCalibrate(BotConfig config, RealProcessAdapter gamePort)
        {
            Console.WriteLine("\n--- คาลิเบรต bar HP/SP ในกรอบข้อมูลพื้นฐาน (มุมซ้ายบน) ---");
            Console.WriteLine("ให้ HP/SP เต็มก่อน แล้วชี้เมาส์ตามขั้นตอน - ระบบนับ 3 วิ แล้วจับพิกัดเอง ไม่ต้องพิมพ์");
            Console.WriteLine("ทำได้เริ่มจาก: กด m แล้วคุณสลับไปหน้าเกมได้เลย (คลิกหน้าเกมจริง ให้เมาส์พร้อมชี้)\n");

            try
            {
                using Bitmap bmp = gamePort.CaptureBitmap();
                if (bmp == null) { Console.WriteLine("❌ จับภาพไม่ได้"); return; }

                var off = gamePort.Input.GetImageOffset();
                Console.WriteLine($"(ภาพจับ {bmp.Width}x{bmp.Height} | offset ภาพ-เมาส์ = {off})");
                Console.WriteLine("สำคัญ: เมาส์ต้องอยู่บนหน้าต่างเกมมีแวบหน้าต่างที่ point ขั้นพิกัด (ระบบจะเช็คและนับใหม่ให้)\n");

                // ----- HP bar -----
                var p1 = AskPoint(gamePort, off, bmp.Width, bmp.Height, "ชี้เมาส์ที่ 'ขอบซ้ายสุด' ของแถบ HP (ในกรอบข้อมูลพื้นฐาน)");
                var p2 = AskPoint(gamePort, off, bmp.Width, bmp.Height, "ชี้เมาส์ที่ 'ขอบขวาสุด' ของแถบ HP จุดเดียวกัน");
                int hpW = Math.Abs(p2.X - p1.X);
                if (hpW < 10 || hpW > 500) { Console.WriteLine($"❌ ความยาว HP = {hpW}px ผิดปกติ - กด M ใหม่"); return; }

                var hpFill = ScreenVision.ModeColor(bmp, Math.Min(p1.X, p2.X), p1.Y, hpW);
                int hpFull = ScreenVision.CountColor(bmp, Math.Min(p1.X, p2.X), p1.Y, hpW, hpFill, 30);
                Console.WriteLine($"🟢 HP bar: แถว y={p1.Y} ยาว {hpW}px | สีเติม RGB=({hpFill.r},{hpFill.g},{hpFill.b}) | pixel-ตอนเต็ม={hpFull}");
                if (hpFull < hpW / 3)
                {
                    Console.WriteLine("❌ จำนวน pixel สีเติมน้อยเกินไป - แถบที่ชี้ไปอาจไม่ใช่ bar หรือ bar ยังไม่เต็ม (HP ต้องเต็ม 100%)");
                    return;
                }

                // ----- SP bar -----
                var p3 = AskPoint(gamePort, off, bmp.Width, bmp.Height, "ชี้เมาส์ที่ 'ขอบซ้ายสุด' ของแถบ SP");
                var p4 = AskPoint(gamePort, off, bmp.Width, bmp.Height, "ชี้เมาส์ที่ 'ขอบขวาสุด' ของแถบ SP");
                int spW = Math.Abs(p4.X - p3.X);
                if (spW < 10 || spW > 500) { Console.WriteLine($"❌ ความยาว SP = {spW}px ผิดปกติ - กด M ใหม่"); return; }

                var spFill = ScreenVision.ModeColor(bmp, Math.Min(p3.X, p4.X), p3.Y, spW);
                int spFull = ScreenVision.CountColor(bmp, Math.Min(p3.X, p4.X), p3.Y, spW, spFill, 30);
                Console.WriteLine($"🔵 SP bar: แถว y={p3.Y} ยาว {spW}px | สีเติม RGB=({spFill.r},{spFill.g},{spFill.b}) | pixel-ตอนเต็ม={spFull}");
                if (spFull < spW / 3)
                {
                    Console.WriteLine("❌ จำนวน pixel SP น้อยเกินไป - ตรวจว่า SP เต็ม 100% แล้วกด M ใหม่");
                    return;
                }

                // ----- บันทึก -----
                config.HpPanelX = Math.Min(p1.X, p2.X); config.HpPanelY = p1.Y; config.HpPanelW = hpW;
                config.HpPanelR = hpFill.r; config.HpPanelG = hpFill.g; config.HpPanelB = hpFill.b;
                config.HpPanelFullCount = hpFull;
                config.SpPanelX = Math.Min(p3.X, p4.X); config.SpPanelY = p3.Y; config.SpPanelW = spW;
                config.SpPanelR = spFill.r; config.SpPanelG = spFill.g; config.SpPanelB = spFill.b;
                config.SpPanelFullCount = spFull;
                config.Save();

                gamePort.SetPanelStats(
                    new PanelStat { X = config.HpPanelX, Y = config.HpPanelY, W = hpW, FillR = hpFill.r, FillG = hpFill.g, FillB = hpFill.b, FullCount = hpFull },
                    new PanelStat { X = config.SpPanelX, Y = config.SpPanelY, W = spW, FillR = spFill.r, FillG = spFill.g, FillB = spFill.b, FullCount = spFull });

                Console.WriteLine($"💾 บันทึกแล้ว - จากนี้ระบบจะอ่าน % จาก bar ในกรอบข้อมูลพื้นฐาน (ตำแหน่งคงที่ ไม่ต้องคาลิเบรตซ้ำ)");
                Console.WriteLine("   ทดสอบ: กินยา/ใช้ skill ให้ค่าเปลี่ยน แล้วดู % ที่โชว์");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ คาลิเบรตไม่สำเร็จ: {ex.Message}");
            }
        }

        /// <summary>
        /// ถามพิกัดแบบไม่ต้องพิมพ์: นับถอยหลัง 3 วินาที ให้ผู้ใช้ชี้เมาส์บนหน้าต่างเกม แล้วจับเอง
        /// ถ้าเมาส์ไม่อยู่บนหน้าต่างเกมจะนับใหม่อัตโนมัติจนกว่าจะชี้ถูก
        /// </summary>
        static Point AskPoint(RealProcessAdapter gamePort, Point off, int imgW, int imgH, string msg)
        {
            while (true)
            {
                Console.Write($"\n👉 {msg} (ชี้ค้างไว้ - จับใน ");
                // นับถอยหลัง 3-2-1 (ผู้ใช้ไม่ต้องกด/พิมพ์อะไรเลย เมาส์อยู่บนเกมได้อิสระ)
                for (int s = 3; s >= 1; s--)
                {
                    Console.Write($"{s} ");
                    Thread.Sleep(700);
                }
                Console.Write("0)  ");
                var img = ToImage(gamePort, off);
                if (img.X >= 0 && img.X < imgW && img.Y >= 0 && img.Y < imgH) return img;

                Console.WriteLine($"   ❌ เมาส์ไม่ได้อยู่บนหน้าต่างเกม (อยู่นอกภาพ: {img.X},{img.Y}) - จะนับใหม่ให้ชี้ที่ถูก");
            }
        }
        // ==================== แปลงเมาส์ → พิกัดภาพ ====================
        static Point ToImage(RealProcessAdapter gamePort, Point off)
        {
            var p = gamePort.Input.GetMouseGamePos();
            var img = new Point(p.X + off.X, p.Y + off.Y);
            Console.WriteLine($"   ✅ เมาส์ client=({p.X},{p.Y}) → ภาพ=({img.X},{img.Y})");
            return img;
        }

        // ==================== เก็บภาพ Panel มุมซ้ายบน (ข้อมูลพื้นฐาน + ตัวเลข HP/SP) ====================
        static void GrabPanel(RealProcessAdapter gamePort)
        {
            Console.WriteLine("\n📷 เก็บภาพ Panel มุมซ้ายบน (ชื่อตัวละคร + ตัวเลข HP/SP)...");
            using Bitmap bmp = gamePort.CaptureBitmap();
            if (bmp == null) { Console.WriteLine("❌ จับภาพไม่ได้"); return; }

            // crop โซนมุมซ้ายบน + ขยาย 3 เท่า ให้เห็นเลขชัด (ไว้ให้ผมออกแบบตัวอ่านเลขจอมนุ้ย)
            int cw = Math.Min(480, bmp.Width), ch = Math.Min(240, bmp.Height);
            var rect = new Rectangle(0, 0, cw, ch);
            using var crop = bmp.Clone(rect, bmp.PixelFormat);
            using var big = new Bitmap(cw * 3, ch * 3);
            using (Graphics g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor; // เป็นเหลี่ยมชัดๆ เหมือนต้นฉบับ
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(crop, new Rectangle(0, 0, cw * 3, ch * 3));
            }

            Directory.CreateDirectory("captures");
            string path = Path.Combine("captures", $"panel_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            big.Save(path, ImageFormat.Png);
            Console.WriteLine($"🖼 เซฟภาพแล้ว: {path} (ขนาดจริง {cw}x{ch} → ขยาย 3x)");
            Console.WriteLine("   ผมจะเปิดไฟล์นี้ดูเพื่อออกแบบตัวอ่านตัวเลข HP/SP จาก Panel ของจอโดยตรงต่อไป");
        }

        // ==================== วาดกรอบบน bar ที่จับได้ (debug) ====================
        static string SaveDebug(Bitmap bmp, (int x, int y, int w)? hp, (int x, int y, int w)? sp)
        {
            try
            {
                using var clone = (Bitmap)bmp.Clone();
                using var g = Graphics.FromImage(clone);
                if (hp.HasValue)
                {
                    var r = hp.Value;
                    g.DrawRectangle(Pens.Lime, r.x - 2, r.y - 3, r.w + 4, 8);
                }
                if (sp.HasValue)
                {
                    var s = sp.Value;
                    g.DrawRectangle(Pens.Blue, s.x - 2, s.y - 3, s.w + 4, 8);
                }
                Directory.CreateDirectory("captures");
                string path = Path.Combine("captures", $"calib_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                clone.Save(path, ImageFormat.Png);
                return path;
            }
            catch { return "(เซฟภาพ debug ไม่ได้)"; }
        }

        static RealProcessAdapter TryConnect(int pid)
        {
            try { return new RealProcessAdapter(pid); }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ เชื่อมต่อ PID {pid} ไม่ได้: {ex.Message}");
                return null;
            }
        }
    }
}
