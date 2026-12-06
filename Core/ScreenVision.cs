using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RagBot.Core
{
    /// <summary>
    /// ตำแหน่ง bar บนจอ (จากการคาลิเบรตครั้งแรก)
    /// X,Y = จุดเริ่มแถบ, FullWidth = ความยาวเต็ม (วัดตอนแถบเต็มเท่านั้น)
    /// </summary>
    public class BarAnchor
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int FullWidth { get; set; }
    }

    /// <summary>
    /// อ่านสถานะเกมจากภาพจอ (Pixel Vision)
    /// หลักการ: bar ของ RO มีสีคงที่ - HP = เขียว/เหลือง/แดง, SP = น้ำเงิน
    /// วัดความยาวแถบที่ถูก "เติมสี" เทียบกับความยาวเต็มที่คาลิเบรตไว้ = ได้ %
    /// </summary>
    // ==================== Panel bar (มุมซ้ายบน ตำแหน่งคงที่) ====================

    /// <summary>ข้อมูล bar ใน Panel ข้อมูลพื้นฐาน (HP/SP) - ตำแหน่งคงที่บนจอ + สีเติม + จำนวน pixel ตอนเต็ม</summary>
    public class PanelStat
    {
        public int X { get; set; }          // ขอบซ้าย bar บนภาพจับ
        public int Y { get; set; }          // แนวแถว bar บนภาพจับ
        public int W { get; set; }          // ความยาว bar
        public int FillR, FillG, FillB;     // สีเติม (สุ่มจากตอนคาลิเบรต)
        public int FullCount { get; set; }  // จำนวน pixel สีเติมที่นับได้ตอน "เต็ม" (ตอนนั้นตัวเลขทับ bar อยู่แล้ว = ค่าเดิมทุกครั้ง)
    }

    public static partial class ScreenVision
    {
        // ---------- สีตัวแทน ----------
        public static bool IsHpGreen(Color c) => c.G > 80 && c.G > c.R * 1.2 && c.G > c.B * 1.2;
        public static bool IsBlue(Color c) => c.B > 80 && c.B > c.R * 1.2 && c.B > c.G * 1.2;

        // HP ตอนน้อย: เหลือง → แดง (RO เปลี่ยนสีตามเปอร์เซ็นต์)
        public static bool IsYellow(Color c) => c.R > 130 && c.G > 110 && c.B < c.G * 0.55 && c.R < c.G * 1.4;
        public static bool IsRed(Color c) => c.R > 130 && c.G < c.R * 0.55 && c.B < c.R * 0.55;
        public static bool IsHpAny(Color c) => IsHpGreen(c) || IsYellow(c) || IsRed(c);

        // ---------- ดึง pixel ทั้งภาพเป็น byte array ----------
        static byte[] GetPixels(Bitmap bmp, out int stride)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData d = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] px = new byte[d.Stride * bmp.Height];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            stride = d.Stride;
            bmp.UnlockBits(d);
            return px;
        }

        static bool MatchAt(byte[] px, int stride, int x, int y, Func<Color, bool> match)
        {
            int i = y * stride + x * 4;
            return match(Color.FromArgb(px[i + 2], px[i + 1], px[i])); // (r, g, b)
        }

        // ---------- หาแถบยาวที่สุดในภาพ (ไว้คาลิเบรตหาตำแหน่ง bar) ----------
        /// <summary>คืน (x, y, len) ของ run สีที่ยาวที่สุด - คาลิเบรตครั้งแรกเท่านั้น</summary>
        public static (int x, int y, int len) FindLongestRun(Bitmap bmp, Func<Color, bool> match)
        {
            int best = 0, bx = 0, by = -1;
            byte[] px = GetPixels(bmp, out int stride);
            int w = bmp.Width, h = bmp.Height;

            for (int y = 0; y < h; y++)
            {
                int runStart = -1, gap = 0;
                for (int x = 0; x < w; x++)
                {
                    bool ok = MatchAt(px, stride, x, y, match);
                    if (ok)
                    {
                        if (runStart < 0) runStart = x;
                        gap = 0;
                    }
                    else if (runStart >= 0)
                    {
                        if (++gap > 4)
                        {
                            int len = x - gap - runStart;
                            if (len > best) { best = len; bx = runStart; by = y; }
                            runStart = -1; gap = 0;
                        }
                    }
                }
                if (runStart >= 0)
                {
                    int len = w - runStart;
                    if (len > best) { best = len; bx = runStart; by = y; }
                }
            }
            return (bx, by, best);
        }

        /// <summary>
        /// วัด % เติมของ bar ที่คาลิเบรตไว้ (นับจำนวน pixel ที่มีสี HP/SP ในช่วง anchor)
        /// </summary>
        public static int MeasurePercent(Bitmap bmp, BarAnchor a, Func<Color, bool> match)
        {
            if (a == null || a.FullWidth <= 0 || a.Y < 0 || a.Y >= bmp.Height) return -1;

            byte[] px = GetPixels(bmp, out int stride);
            int count = 0;
            int xEnd = Math.Min(a.X + a.FullWidth, bmp.Width);
            for (int x = a.X; x < xEnd; x++)
                if (MatchAt(px, stride, x, a.Y, match)) count++;

            int pct = (int)Math.Round(100.0 * count / a.FullWidth);
            return Math.Max(0, Math.Min(100, pct));
        }

        /// <summary>
        /// หาตำแหน่ง bar HP/SP จากภาพตอนเกมเต็ม - ใช้ครั้งแรกก่อนบอทอ่านค่าได้
        /// </summary>
        public static (BarAnchor hp, BarAnchor sp) DetectBars(Bitmap bmp)
        {
            BarAnchor hp = null, sp = null;

            var hpRun = FindLongestRun(bmp, IsHpAny);
            if (hpRun.len >= 10)
                hp = new BarAnchor { X = hpRun.x, Y = hpRun.y, FullWidth = hpRun.len };

            var spRun = FindLongestRun(bmp, IsBlue);
            if (spRun.len >= 10)
                sp = new BarAnchor { X = spRun.x, Y = spRun.y, FullWidth = spRun.len };

            return (hp, sp);
        }

        // ==================== Dynamic detection (bar อยู่ใต้ตัวละคร สถานที่ขยับตาม) ====================

        /// <summary>ผลการหา bar ตัวละครใน 1 เฟรม</summary>
        public class LiveBars
        {
            public bool HpFound, SpFound;
            public int HpX, HpY, HpLen;
            public int SpX, SpY, SpLen;
        }

        /// <summary>
        /// หา bar ใต้ตัวละครทุกเฟรม - bar ติดตัวละครเลยต้องหาใหม่ทุกครั้ง
        /// จำกัดให้ค้นเฉพาะ "กลางจอ" (ตัวละครอยู่ตรงนั้น) ไม่ให้ชน minimap/UI มุมจอ
        /// แล้ว SP จะหาเฉพาะแถบใกล้แนวเดียวกันกับ HP ใต้ตัวละคร
        /// </summary>
        public static LiveBars FindPlayerBars(Bitmap bmp)
        {
            var res = new LiveBars();
            byte[] px = GetPixels(bmp, out int stride);
            int w = bmp.Width, h = bmp.Height;

            // กลางจอ (ตำแหน่งตัวละครโดยประมาณ)
            int rx0 = (int)(w * 0.15), rx1 = (int)(w * 0.85);
            int ry0 = (int)(h * 0.20), ry1 = (int)(h * 0.88);

            var hp = FindRun(px, stride, w, h, IsHpAny, rx0, rx1, ry0, ry1);
            if (hp.len >= 8)
            {
                res.HpFound = true;
                res.HpX = hp.x; res.HpY = hp.y; res.HpLen = hp.len;

                // SP bar อยู่ในพื้นที่แถบเดียวกันใต้ตัวละคร — หาแค่ใกล้ HP เท่านั้น
                int midX = hp.x + hp.len / 2;
                var sp = FindRun(px, stride, w, h, IsBlue,
                    Math.Max(0, midX - 350), Math.Min(w, midX + 350),
                    Math.Max(0, hp.y - 15), Math.Min(h, hp.y + 15));
                if (sp.len >= 8)
                {
                    res.SpFound = true;
                    res.SpX = sp.x; res.SpY = sp.y; res.SpLen = sp.len;
                }
            }
            return res;
        }

        /// <summary>หา run สียาวที่สุดภายในบริเวณ (rx0..rx1, ry0..ry1)</summary>
        private static (int x, int y, int len) FindRun(byte[] px, int stride, int w, int h,
            Func<Color, bool> match, int rx0, int rx1, int ry0, int ry1)
        {
            int best = 0, bx = 0, by = -1;
            for (int y = ry0; y < ry1; y++)
            {
                int runStart = -1, gap = 0;
                for (int x = rx0; x < rx1; x++)
                {
                    bool ok = MatchAt(px, stride, x, y, match);
                    if (ok)
                    {
                        if (runStart < 0) runStart = x;
                        gap = 0;
                    }
                    else if (runStart >= 0)
                    {
                        if (++gap > 4)
                        {
                            int len = x - gap - runStart;
                            if (len > best) { best = len; bx = runStart; by = y; }
                            runStart = -1; gap = 0;
                        }
                    }
                }
                if (runStart >= 0)
                {
                    int len = rx1 - runStart;
                    if (len > best) { best = len; bx = runStart; by = y; }
                }
            }
            return (bx, by, best);
        }

        // ==================== Panel bar: สุ่มสี + นับ pixel ====================

        /// <summary>สุ่มสีที่พบบ่อยที่สุดในแถวแนวนอน (สีเติมของ bar) - quantize ทุก 16 เพื่อรวมพิกเซลใกล้เคียง</summary>
        public static (int r, int g, int b) ModeColor(Bitmap bmp, int x, int y, int w)
        {
            byte[] px = GetPixels(bmp, out int stride);
            var counts = new Dictionary<int, int>();
            int bestKey = 0, bestCount = 0;
            for (int xi = x; xi < Math.Min(x + w, bmp.Width); xi++)
            {
                int i = y * stride + xi * 4;
                int r = px[i + 2] & 0xF0, g = px[i + 1] & 0xF0, b = px[i] & 0xF0;
                int key = (r << 16) | (g << 8) | b;
                counts.TryGetValue(key, out int c);
                counts[key] = ++c;
                if (c > bestCount) { bestCount = c; bestKey = key; }
            }
            return ((bestKey >> 16) & 0xFF, (bestKey >> 8) & 0xFF, bestKey & 0xFF);
        }

        /// <summary>นับ pixel ตามแนวแถวที่สีตรงกับสีเติม (ภายใน tolerance)</summary>
        public static int CountColor(Bitmap bmp, int x, int y, int w, (int r, int g, int b) fill, int tol)
        {
            if (y < 0 || y >= bmp.Height) return 0;
            byte[] px = GetPixels(bmp, out int stride);
            int count = 0;
            int xEnd = Math.Min(x + w, bmp.Width);
            for (int xi = Math.Max(0, x); xi < xEnd; xi++)
            {
                int i = y * stride + xi * 4;
                if (Math.Abs(px[i + 2] - fill.r) <= tol &&
                    Math.Abs(px[i + 1] - fill.g) <= tol &&
                    Math.Abs(px[i] - fill.b) <= tol) count++;
            }
            return count;
        }
    }
}
