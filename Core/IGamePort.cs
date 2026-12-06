using System;
using System.Threading;
using System.Threading.Tasks;

namespace RagBot.Core
{
    public interface IGamePort
    {
        Task<GameSnapshot> ObserveAsync(CancellationToken ct);
        Task<ActionResult> ExecuteAsync(BotAction action, CancellationToken ct);
    }

    public enum ActionResult
    {
        Success,
        Failed,
        GameNotFound,
        ActionBlocked,
        StaleData
    }
}