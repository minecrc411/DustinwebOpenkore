using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RagBot.Core
{
    public class BotAction
    {
        public string ActionType { get; set; }
        public object Target { get; set; }
        public bool Cancel { get; set; }
    }

    public class GameSnapshot
    {
        public int MapId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int HP { get; set; }
        public int SP { get; set; }
        public int MP { get; set; }
        public int Gold { get; set; }
        public int Weight { get; set; }
        public int MaxWeight { get; set; }
        public bool IsStuck { get; set; }
        public DateTime LastUpdate { get; set; }

        // ข้อมูลจริงจาก Process (เติมโดย RealProcessAdapter)
        public int ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string WindowTitle { get; set; }
        public int MemoryMB { get; set; }

        public List<GameMonster> Monsters { get; set; } = new List<GameMonster>();
        public List<GameItem> Items { get; set; } = new List<GameItem>();
    }

    public interface IBotPolicy
    {
        BotAction Decide(GameSnapshot state, BotConfig config);
    }
}