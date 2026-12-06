using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace RagBot.Core
{
    /// <summary>
    /// สแกน Process ที่รันอยู่จริงบนเครื่อง แล้วให้ผู้ใช้เลือก PID ผ่าน Console
    /// โหมดปกติจะแสดงเฉพาะ "โปรเซสที่น่าจะเป็นเกม" เพื่อไม่ให้รายการยาวจน(setโลก)
    /// </summary>
    public static class ProcessScanner
    {
        // คำที่น่าจะเป็นชื่อเกม RO/Client (เทียบแบบไม่สนตัวพิมพ์)
        private static readonly string[] GameNameHints =
        {
            "rag", "ragnarok", "ro.exe", "ro_", "roclient", "dustin"
        };

        // ชื่อโปรเซสของระบบที่ไม่ควรแสดงใน fallback
        private static readonly HashSet<string> SystemNoise =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "svchost", "conhost", "csrss", "wininit", "winlogon", "lsass", "smss",
            "services", "registry", "dwm", "fontdrvhost", "system", "idle",
            "memory compression", "secure system", "msmpeng", "nissrv", "wmiprvse",
            "wmiapsrv", "dllhost", "audiodg", "spoolsv", "searchindexer",
            "runtimebroker", "taskhostw", "vbcscsscompiler", "lsaiso", "ngciso",
            "backgroundtaskhost", "applicationframehost", "shellexperiencehost",
            "startmenuexperiencehost", "searchhost", "textinputhost", "widgetservice",
            "widgets", "ctfmon", "sihost", "dotnet", "openconsole", "windowsterminal"
        };

        public static int ScanAndSelectProcess(string filterName = "")
        {
            List<Process> all = SafeGetProcesses();

            // --- 1) มี filter ส่งมาจาก args → ใช้กรองตรงๆ ---
            List<Process> list;
            if (!string.IsNullOrEmpty(filterName))
            {
                list = all
                    .Where(p => SafeName(p).IndexOf(filterName, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();

                if (list.Count == 0)
                    Console.WriteLine($"ไม่พบโปรเซสที่ชื่อตรงกับ '{filterName}' - จะแสดงโปรเซสที่น่าจะเป็นเกมแทน");
            }
            else
            {
                // --- 2) ไม่มี filter → แสดงเฉพาะโปรเซสที่ "น่าจะเป็นเกม" ---
                list = all.Where(p => IsLikelyGame(SafeName(p))).ToList();
            }

            // --- 3) ถ้าไม่เจออะไรเลย → ถามว่าจะดูแอปที่ผู้ใช้เปิดอยู่ไหม ---
            if (list.Count == 0)
            {
                Console.WriteLine("\nไม่พบโปรเซสที่น่าจะเป็นเกมอยู่บนเครื่องตอนนี้");
                Console.WriteLine("(ถ้าเกมยังไม่ได้เปิด ให้เปิดเกมก่อนแล้วรันบอทใหม่)");
                Console.Write("จะแสดงเฉพาะแอปที่ผู้ใช้เปิดอยู่ไหม? (y = แสดง, Enter = ยกเลิก): ");
                string ans = Console.ReadLine();

                if (ans != null && ans.Trim().Equals("y", StringComparison.OrdinalIgnoreCase))
                {
                    list = all
                        .Where(p => p.Id > 4 && !SystemNoise.Contains(SafeName(p)))
                        .OrderBy(SafeName)
                        .ToList();

                    if (list.Count == 0)
                    {
                        Console.WriteLine("ไม่มีแอปของผู้ใช้ที่รันอยู่");
                        return 0;
                    }
                }
                else
                {
                    return 0;
                }
            }

            // --- แสดงรายการและให้เลือก ---
            Console.WriteLine("\n=== รายการโปรเซส (สั้นแล้ว) ===");
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                Console.WriteLine($"{i + 1,4}. PID {p.Id,-8} {SafeName(p),-30} {SafeMem(p)}");
            }
            Console.WriteLine("   0. ยกเลิก");

            Console.Write("\nเลือกหมายเลขที่ต้องการ: ");
            string input = Console.ReadLine();

            if (!int.TryParse(input, out int choice))
            {
                Console.WriteLine("❌ ต้องพิมพ์ตัวเลขเท่านั้น");
                return 0;
            }

            if (choice == 0) return 0;
            if (choice < 1 || choice > list.Count)
            {
                Console.WriteLine("❌ เลขที่เลือกอยู่นอกช่วงรายการ");
                return 0;
            }

            var selected = list[choice - 1];
            Console.WriteLine($"✅ เลือก PID: {selected.Id} ({SafeName(selected)})");
            return selected.Id;
        }

        /// <summary>
        /// ตรวจว่าชื่อโปรเซสนี้ "น่าจะเป็นเกม" หรือไม่
        /// </summary>
        private static bool IsLikelyGame(string name)
        {
            // ชื่อสั้นพิเศษ เช่น "ro", "rag"
            if (name.Equals("ro", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("ro", StringComparison.OrdinalIgnoreCase)) return true;

            // ชื่อยาว - ดูว่ามีคำสำคัญอยู่ไหม
            foreach (string hint in GameNameHints)
            {
                if (name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static List<Process> SafeGetProcesses()
        {
            try
            {
                return Process.GetProcesses().OrderBy(SafeName).ToList();
            }
            catch
            {
                return new List<Process>();
            }
        }

        private static string SafeName(Process p)
        {
            try { return p.ProcessName ?? "?"; }
            catch { return "?"; }
        }

        private static string SafeMem(Process p)
        {
            try { return $"{p.WorkingSet64 / 1024 / 1024} MB"; }
            catch { return "? MB"; }
        }
    }
}