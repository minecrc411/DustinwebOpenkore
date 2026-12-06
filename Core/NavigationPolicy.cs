using System;
using System.Collections.Generic;
using System.Linq;

namespace RagBot.Core
{
    public class Waypoint
    {
        public int X { get; set; }
        public int Y { get; set; }
        public string MapName { get; set; }
        public bool IsRepeating { get; set; }
    }

    public class NavigationPolicy : IBotPolicy
    {
        // Waypoint ลำดับที่ 1, 2, 3... (เส้นทางเดิน)
        public List<Waypoint> Waypoints { get; set; } = new List<Waypoint>
        {
            new Waypoint { X = 50, Y = 50, MapName = "pronterra", IsRepeating = true },
            new Waypoint { X = 10, Y = 30, MapName = "pronterra", IsRepeating = true }
        };

        // เกณฑ์ตรวจ Stuck (มิลลิวินาที)
        public int StuckThresholdMs { get; set; } = 5000;

        // ตัวแปรเก็บสถานะ
        private int _lastX;
        private int _lastY;
        private bool _hasLastPosition;
        private int _movesWithoutProgress = 0;

        public bool IsStuckDetected => _movesWithoutProgress >= Math.Max(1, StuckThresholdMs / 1000);

        public BotAction Decide(GameSnapshot state, BotConfig config)
        {
            // ตรวจสอบสถานะ Stuck
            CheckStuck(state);

            // หา Waypoint ถัดไป
            var nextWaypoint = GetNextWaypoint(state);

            if (nextWaypoint == null)
            {
                // จบรอบแล้ว หรือไม่มี Waypoint
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // คำนวณทิศทางไป Waypoint
            int deltaX = nextWaypoint.X - state.X;
            int deltaY = nextWaypoint.Y - state.Y;

            // ตรวจสอบว่าอยู่ที่ Waypoint แล้วหรือยัง
            if (Math.Abs(deltaX) <= 1 && Math.Abs(deltaY) <= 1)
            {
                // ถึง Waypoint แล้ว - อาจจะทำการอื่นๆ หรือเดิน Waypoint ต่อ
                _movesWithoutProgress = 0;

                // ถ้าเป็น Waypoint ที่ทำ Repeating ให้ไป Point ถัดไป
                if (nextWaypoint.IsRepeating)
                {
                    return new BotAction { ActionType = "NONE" }; // หรืออาจจะ Trigger Event ที่ Waypoint
                }

                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            // คืนค่าให้เดินไปทางทิศทางนั้น
            string direction = deltaX switch
            {
                > 0 => "RIGHT",
                < 0 => "LEFT",
                _ => ""
            } + (deltaY switch
            {
                > 0 => "DOWN",
                < 0 => "UP",
                _ => ""
            });

            // ถ้าทิศทางว่างให้เดิน
            if (!string.IsNullOrEmpty(direction))
            {
                return new BotAction
                {
                    ActionType = "MOVE",
                    Target = direction
                };
            }

            return new BotAction { ActionType = "NONE", Cancel = true };
        }

        // ตรวจจับสถานะ Stuck
        private void CheckStuck(GameSnapshot state)
        {
            if (!_hasLastPosition)
            {
                _lastX = state.X;
                _lastY = state.Y;
                _hasLastPosition = true;
                return;
            }

            // ตรวจสอบว่าตำแหน่งเปลี่ยนแปลงหรือไม่
            bool positionChanged =
                state.X != _lastX ||
                state.Y != _lastY;

            if (positionChanged)
            {
                _movesWithoutProgress = 0;
                _lastX = state.X;
                _lastY = state.Y;
            }
            else
            {
                _movesWithoutProgress++;

                // ถ้าไม่มีการเคลื่อนไหวเกิน Threshold ให้คืน action เพื่อให้ Bot หยุดหรือทำอย่างอื่น
                if (_movesWithoutProgress >= (StuckThresholdMs / 1000)) // ประมาณการ
                {
                    // Bot卡住 - อาจจะสั่งให้ Turn หรือ Jump เพื่อออกจากสถานะ
                    // หรือจะส่งคำสั่ง STOP เพื่อให้ Security จับ
                    Console.WriteLine($"⚠️ ตรวจพบ Bot ติด Fixed Position หลังจาก {_movesWithoutProgress} ครั้ง");
                }
            }
        }

        // หา Waypoint ถัดไปตามสถานะปัจจุบัน
        private Waypoint GetNextWaypoint(GameSnapshot state)
        {
            // หา Waypoint ที่ยังไม่ได้เดินหรือ Waypoint ถัดไป
            // สำหรับความเรียบง่าย ให้วนลูปแบบง่าย
            for (int i = 0; i < Waypoints.Count; i++)
            {
                var wp = Waypoints[i];

                // ตรวจสอบว่า Map ตรงกับหรือไม่
                if (wp.MapName == state.MapId.ToString() || string.IsNullOrEmpty(wp.MapName))
                {
                    return wp;
                }
            }

            // ถ้าไม่พบ ให้ return Waypoint แรก (เริ่มใหม่)
            return Waypoints.FirstOrDefault();
        }
    }
}