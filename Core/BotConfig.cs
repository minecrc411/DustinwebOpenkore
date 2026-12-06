using System;
using System.IO;
using System.Text.Json;

namespace RagBot.Core
{
    public class BotConfig
    {
        // Process จริงที่บอทเชื่อมต่อ (0 = ยังไม่ได้เลือก)
        public int SelectedGamePid { get; set; } = 0;

        // ที่อยู่ค่า HP/SP ใน Memory เกม (จาก wizard คาลิเบรต - ใช้ไม่ได้แล้วถ้า Gepard บล็อก)
        public long HpAddress { get; set; } = 0;
        public long SpAddress { get; set; } = 0;

        // ตำแหน่ง bar HP/SP บนภาพจอ (Pixel Vision - จากการกด K ตอนแถบเต็ม)
        public int HpBarX { get; set; } = 0;
        public int HpBarY { get; set; } = 0;
        public int HpBarFullWidth { get; set; } = 0;
        public int SpBarX { get; set; } = 0;
        public int SpBarY { get; set; } = 0;
        public int SpBarFullWidth { get; set; } = 0;

        // Bar ใน Panel ตารางข้อมูลพื้นฐาน (มุมซ้ายบน ตำแหน่งคงที่ - หลักสำหรับอ่าน %)
        public int HpPanelX { get; set; } = 0;
        public int HpPanelY { get; set; } = 0;
        public int HpPanelW { get; set; } = 0;
        public int HpPanelR { get; set; } = 0;
        public int HpPanelG { get; set; } = 0;
        public int HpPanelB { get; set; } = 0;
        public int HpPanelFullCount { get; set; } = 0;
        public int SpPanelX { get; set; } = 0;
        public int SpPanelY { get; set; } = 0;
        public int SpPanelW { get; set; } = 0;
        public int SpPanelR { get; set; } = 0;
        public int SpPanelG { get; set; } = 0;
        public int SpPanelB { get; set; } = 0;
        public int SpPanelFullCount { get; set; } = 0;

        // Key Setting
        public System.Windows.Forms.Keys AutoPotionKey { get; set; } = System.Windows.Forms.Keys.F1;
        public System.Windows.Forms.Keys AutoSkillKey { get; set; } = System.Windows.Forms.Keys.F2;
        public bool AutoPotionEnabled { get; set; } = false;
        public bool AutoSkillEnabled { get; set; } = false;

        // Target Selection
        public bool TargetNearestMonster { get; set; } = true;
        public int MaxTargetDistance { get; set; } = 10;
        public int MinHPToFight { get; set; } = 30;

        // Combat
        public bool AutoSkill { get; set; } = true;
        public bool AutoPotion { get; set; } = true;
        public int SkillCooldown { get; set; } = 3000;

        // Navigation
        public bool AutoWalk { get; set; } = true;
        public bool AvoidStuck { get; set; } = true;
        public int StuckTimeout { get; set; } = 10000;

        // Loot
        public bool AutoLoot { get; set; } = true;
        public int MaxWeightPercent { get; set; } = 80;

        // Recovery
        public int MinHPToRecovery { get; set; } = 20;
        public int MinSPToRecovery { get; set; } = 15;

        // Serialization
        public string SavePath { get; set; } = "config.json";

        public void Save()
        {
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                string dir = Path.GetDirectoryName(Path.GetFullPath(SavePath));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(SavePath, JsonSerializer.Serialize(this, options));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ บันทึก config ไม่สำเร็จ: {ex.Message}");
            }
        }

        public static BotConfig Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    return JsonSerializer.Deserialize<BotConfig>(json) ?? new BotConfig();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ อ่าน config ไม่สำเร็จ ({ex.Message}) - ใช้ค่าเริ่มต้น");
            }
            return new BotConfig();
        }
    }
}