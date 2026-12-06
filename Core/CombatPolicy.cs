using System;
using System.Threading.Tasks;

namespace RagBot.Core
{
    public class CombatPolicy : IBotPolicy
    {
        public BotAction Decide(GameSnapshot state, BotConfig config)
        {
            if (state.SP < config.SkillCooldown && !config.AutoSkillEnabled)
            {
                return new BotAction { ActionType = "USE_POTION" };
            }

            return new BotAction { ActionType = "USE_SKILL" };
        }
    }
}