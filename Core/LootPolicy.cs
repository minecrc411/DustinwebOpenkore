using System;
using System.Collections.Generic;
using System.Linq;

namespace RagBot.Core
{
    public class GameItem
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Weight { get; set; }
    }

    public class LootPolicy : IBotPolicy
    {
        // รายการ Item ที่ต้องการเก็บ (ID ที่กำหนด)
        public int[] LootItemIds { get; set; } = new int[] { /* เช่น: 1031, 1033, 1035 สำหรับ RoGear */ };

        // เกณฑ์น้ำหนักสูงสุด (เปอร์เซ็นต์)
        public int MaxWeightPercent { get; set; } = 80;

        public BotAction Decide(GameSnapshot state, BotConfig config)
        {
            // ตรวจสอบว่ามี Item บนพื้นหรือไม่
            if (state.Items == null || state.Items.Count == 0)
            {
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // ตรวจสอบน้ำหนักว่ายังอยู่ภายในขีดจำกัดหรือไม่
            int currentWeightPercent = (int)(((double)state.Weight / state.MaxWeight) * 100);

            if (currentWeightPercent >= config.MaxWeightPercent)
            {
                // น้ำหนักเกิน 80% ให้หยุดเก็บ (หรือเดินกลับไปรับ)
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // หา Item ที่ต้องการเก็บจากรายการ
            var itemsToLoot = state.Items.Where(item =>
                LootItemIds.Contains(item.Id) &&
                !item.Name.ToLower().Contains("junk") // กรองของเสียออก
            ).ToList();

            if (itemsToLoot.Count == 0)
            {
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // เลือก Item ใกล้ที่สุด (สามารถปรับได้)
            var targetItem = itemsToLoot
                .OrderBy(item => Math.Abs(item.X - state.X) + Math.Abs(item.Y - state.Y))
                .FirstOrDefault();

            if (targetItem == null)
            {
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // คืนค่าการกระทำให้เก็บ Item
            return new BotAction
            {
                ActionType = "INTERACT",
                Target = targetItem
            };
        }
    }
}