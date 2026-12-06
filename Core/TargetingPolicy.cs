using System;
using System.Collections.Generic;
using System.Linq;

namespace RagBot.Core
{
    public class TargetingPolicy : IBotPolicy
    {
        public BotAction Decide(GameSnapshot state, BotConfig config)
        {
            if (state.Monsters == null || state.Monsters.Count == 0)
            {
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            var target = state.Monsters
                .OrderBy(m => Math.Abs(m.X - state.X) + Math.Abs(m.Y - state.Y))
                .FirstOrDefault();

            if (target == null)
            {
                return new BotAction { ActionType = "NONE", Cancel = true };
            }

            if (state.HP < config.MinHPToFight && !config.AutoPotionEnabled)
            {
                return new BotAction { ActionType = "USE_POTION" };
            }

            return new BotAction { ActionType = "USE_SKILL", Target = target };
        }
    }
}