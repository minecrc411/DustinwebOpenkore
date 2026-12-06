using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace RagBot.Core
{
    /// <summary>
    /// ส่งคำสั่งเข้าเกมจริงด้วย Keyboard/Mouse ระดับ OS (SendInput)
    /// เหมือนคนกดจริง - ระดับ OS ที่ anti-cheat ทั่วไปอนุญาตให้ macro/pixel-bot ใช้ได้
    /// หมายเหตุ: Gepard มี optional module "prevent emulation of mouse/keyboard"
    /// ถ้า server เปิดไว้ การกดเทียมอาจถูกบล็อก - ทดสอบด้วยปุ่ม T หน้าจอ console
    /// </summary>
    public class GameInput
    {
        private readonly Func<IntPtr> _hwndGetter;

        public GameInput(Func<IntPtr> hwndGetter)
        {
            _hwndGetter = hwndGetter;
        }

        // ==================== Win32 API ====================
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        private const uint INPUT_KEYBOARD = 1;
        private const uint INPUT_MOUSE = 0;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;

        // ==================== Focus ====================
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

        /// <summary>ทำให้พิกัดทั้งโปรแกรมเป็น pixel จริงของหน้าจอ (กัน DPI scaling เพี้ยนบนจอระดับ 125%/150%)</summary>
        public static void MakeDpiAware()
        {
            try { SetProcessDPIAware(); } catch { }
        }

        public void Focus()
        {
            IntPtr hwnd = _hwndGetter();
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("ไม่พบหน้าต่างเกม");
            if (GetForegroundWindow() != hwnd)
            {
                SetForegroundWindow(hwnd);
                Thread.Sleep(150); // รอ OS switch focus จริง
            }
        }

        // ==================== กดปุ่ม ====================
        /// <summary>กด virtual key 1 ปุ่ม (เช่น 0x70 = F1) ค้าง holdMs แล้วปล่อย เหมือนมือคนกด</summary>
        public void PressKey(ushort vk, int holdMs = 60)
        {
            Focus();

            var down = new INPUT { type = INPUT_KEYBOARD };
            down.U.ki.wVk = vk;
            SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
            Thread.Sleep(holdMs);

            var up = new INPUT { type = INPUT_KEYBOARD };
            up.U.ki.wVk = vk;
            up.U.ki.dwFlags = KEYEVENTF_KEYUP;
            SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
        }

        /// <summary>กด F กลุ่ม hotkey (F1..F12 = 0x70..0x7B)</summary>
        public void PressFKey(int fNumber) => PressKey((ushort)(0x70 + fNumber - 1));

        // ==================== คลิกเมาส์ ====================
        /// <summary>คลิกซ้ายที่พิกัด client-area (cx,cy) ของหน้าต่างเกม - ใช้เดิน/เลือกโจทย์ตี</summary>
        public void LeftClick(int cx, int cy)
        {
            Focus();

            var pt = new POINT { X = cx, Y = cy };
            if (!ClientToScreen(_hwndGetter(), ref pt)) return;
            SetCursorPos(pt.X, pt.Y);
            Thread.Sleep(30);

            var down = new INPUT { type = INPUT_MOUSE };
            down.U.mi.dwFlags = MOUSEEVENTF_LEFTDOWN;
            SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
            Thread.Sleep(40);

            var up = new INPUT { type = INPUT_MOUSE };
            up.U.mi.dwFlags = MOUSEEVENTF_LEFTUP;
            SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
        }

        // ==================== คาลิเบรตด้วยเมาส์ ====================
        /// <summary>ตำแหน่งเมาส์ปัจจุบัน (พิกัด client-area ของหน้าต่างเกม) - ใช้ตอนโหมด M</summary>
        public Point GetMouseGamePos()
        {
            var cp = new POINT();
            GetCursorPos(out cp);
            ScreenToClient(_hwndGetter(), ref cp);
            return new Point(cp.X, cp.Y);
        }

        /// <summary>
        /// offset ระหว่าง "พิกัดเมาส์ (client)" กับ "พิกัดภาพที่จับได้" (ภาพเริ่มที่มุมหน้าต่างรวม title bar)
        /// พิกัดภาพ = GetMouseGamePos() + GetImageOffset() - จะได้ x,y ที่คลิกกันสัดส่วนกับภาพที่วิเคราะห์จริง
        /// </summary>
        public Point GetImageOffset()
        {
            var client0 = new POINT { X = 0, Y = 0 };
            ClientToScreen(_hwndGetter(), ref client0);
            GetWindowRect(_hwndGetter(), out RECT w);
            return new Point(client0.X - w.Left, client0.Y - w.Top);
        }
    }
}
