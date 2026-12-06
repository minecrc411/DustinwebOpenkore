using System;
using System.Threading;
using System.Threading.Tasks;
using RagBot.Core;

namespace RagBot.Simulator
{
    public class SimulatorAdapter : IGamePort
    {
        private Random _rng = new Random();

        public Task<GameSnapshot> ObserveAsync(CancellationToken ct)
        {
            return Task.FromResult(new GameSnapshot
            {
                MapId = _rng.Next(1, 10),
                X = _rng.Next(0, 100),
                Y = _rng.Next(0, 100),
                HP = _rng.Next(100, 1000),
                SP = _rng.Next(50, 500),
                Gold = _rng.Next(0, 1000),
                Weight = _rng.Next(0, 50),
                MaxWeight = 100,
                IsStuck = _rng.NextDouble() > 0.95,
                LastUpdate = DateTime.Now
            });
        }

        public Task<ActionResult> ExecuteAsync(BotAction action, CancellationToken ct)
        {
            return Task.FromResult(action.ActionType switch
            {
                "MOVE" => ActionResult.Success,
                "USE_SKILL" => ActionResult.Success,
                "USE_POTION" => ActionResult.Success,
                _ => ActionResult.Failed
            });
        }
    }
}