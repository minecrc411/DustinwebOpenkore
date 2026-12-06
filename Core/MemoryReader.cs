using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RagBot.Core
{
    /// <summary>
    /// อ่าน Memory จริงของ Process (เรียก Win32 API: OpenProcess + ReadProcessMemory)
    /// ใช้จุดประสงค์: หาที่อยู่ค่า HP/SP ของตัวละครใน Memory เกม แล้วอ่านค่าแบบเรียลไทม์
    /// </summary>
    public class MemoryReader : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress,
            byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress,
            out MEMORY_BASIC_INFORMATION lpBuffer, UIntPtr dwLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint MEM_COMMIT = 0x1000;
        private const uint PAGE_GUARD = 0x100;

        private static readonly uint[] ReadableProtect =
        {
            0x02, // PAGE_READONLY
            0x04, // PAGE_READWRITE
            0x08, // PAGE_WRITECOPY
            0x20, // PAGE_EXECUTE_READ
            0x40, // PAGE_EXECUTE_READWRITE
            0x80  // PAGE_EXECUTE_WRITECOPY
        };

        private const int MaxHits = 500_000;
        private IntPtr _handle;

        public bool IsOpen => _handle != IntPtr.Zero;

        public MemoryReader(int pid)
        {
            _handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, pid);
            if (_handle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(
                    $"เปิด Process {pid} เพื่ออ่าน Memory ไม่ได้ (Error code {err})\n" +
                    "สาเหตุที่พบบ่อย: 1) Gepard ขวางการเปิด  2) ต้องรันโปรแกรมด้วยสิทธิ์ Administrator");
            }
        }

        // ================= อ่านค่า =================
        public bool TryRead32(long address, out int value)
        {
            value = 0;
            byte[] b = new byte[4];
            if (!TryReadBytes(address, b, 4)) return false;
            value = BitConverter.ToInt32(b, 0);
            return true;
        }

        public bool TryRead16(long address, out int value)
        {
            value = 0;
            byte[] b = new byte[2];
            if (!TryReadBytes(address, b, 2)) return false;
            value = BitConverter.ToUInt16(b, 0);
            return true;
        }

        private bool TryReadBytes(long address, byte[] buf, int count)
        {
            try
            {
                return ReadProcessMemory(_handle, (IntPtr)address, buf, (UIntPtr)count, out UIntPtr read)
                       && read.ToUInt64() == (ulong)count;
            }
            catch
            {
                return false;
            }
        }

        // ================= สแกนค้นหาค่า =================
        /// <summary>สแกน Memory ทุกหน้าที่ Commit สำหรับการทำงาน (หา address ของค่าบนหน้าจอเกม)</summary>
        public List<long> ScanValue(uint value, int widthBytes)
        {
            if (!IsOpen) throw new InvalidOperationException("Memory ยังไม่ได้เปิด");

            var found = new List<long>();
            byte[] buf = new byte[0x8000]; // 32 KB ต่อก้อน
            long address = 0x10000;

            while (true)
            {
                if (VirtualQueryEx(_handle, (IntPtr)address, out MEMORY_BASIC_INFORMATION mbi,
                    (UIntPtr)(uint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == UIntPtr.Zero)
                    break;

                long region = (long)mbi.RegionSize;
                if (region <= 0) break;

                if (mbi.State == MEM_COMMIT && IsReadableProtect(mbi.Protect) && region >= widthBytes)
                {
                    for (long offset = 0; offset + widthBytes <= region; offset += buf.Length)
                    {
                        int chunk = (int)Math.Min(buf.Length, region - offset);
                        if (!TryReadBytes(address + offset, buf, chunk)) continue;
                        MatchChunk(address + offset, buf, chunk, value, widthBytes, found);
                    }
                }

                address += region;
            }

            return found;
        }

        /// <summary>ลดรายการที่อยู่เหลือเฉพาะที่อ่านค่าตรงกับตัวเลข (หลังเปลี่ยนค่าในเกม)</summary>
        public void FilterValue(List<long> addresses, uint value, int widthBytes)
        {
            for (int i = addresses.Count - 1; i >= 0; i--)
            {
                long a = addresses[i];
                if (widthBytes == 4)
                {
                    if (!TryRead32(a, out int v) || (uint)v != value) addresses.RemoveAt(i);
                }
                else
                {
                    if (!TryRead16(a, out int v) || (uint)v != value) addresses.RemoveAt(i);
                }
            }
        }

        private void MatchChunk(long baseAddr, byte[] buf, int chunk, uint value, int widthBytes, List<long> found)
        {
            int count = chunk / widthBytes;
            if (widthBytes == 4)
            {
                var ints = MemoryMarshal.Cast<byte, int>(buf.AsSpan(0, chunk));
                for (int i = 0; i < count; i++)
                {
                    if ((uint)ints[i] == value)
                    {
                        found.Add(baseAddr + i * 4L);
                        if (found.Count >= MaxHits)
                            throw new InvalidOperationException(
                                $"พบที่อยู่เกิน {MaxHits} - ค่าที่พิมพ์พบซ้ำมากไป ลองค่าที่น้อยอาจถูกข้าม");
                    }
                }
            }
            else
            {
                var words = MemoryMarshal.Cast<byte, ushort>(buf.AsSpan(0, chunk));
                for (int i = 0; i < count; i++)
                {
                    if (words[i] == (ushort)value)
                    {
                        found.Add(baseAddr + i * 2L);
                        if (found.Count >= MaxHits)
                            throw new InvalidOperationException(
                                $"พบที่อยู่เกิน {MaxHits} - ค่าที่พิมพ์พบซ้ำมากไป ลองค่าที่น้อยอาจถูกข้าม");
                    }
                }
            }
        }

        private static bool IsReadableProtect(uint protect)
        {
            uint clean = protect & ~PAGE_GUARD;
            foreach (uint p in ReadableProtect)
                if (clean == p) return true;
            return false;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}