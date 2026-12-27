using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class AiSessionRepository(SqliteDatabase database) : IAiSessionRepository
{
	public Task Save(IReadOnlyList<AiSession> sessions, CancellationToken cancellationToken)
	{
		return database.ExecuteAll(
			"""
			INSERT OR REPLACE INTO ai_sessions (machine_id, provider, id, name, status, waiting_for, status_since, opened_at, last_activity_at, seen_at, tokens, cost_usd)
			VALUES ($machineId, $provider, $id, $name, $status, $waitingFor, $statusSince, $openedAt, $lastActivityAt, $seenAt, $tokens, $costUsd)
			""",
			sessions.Select(session => new (string, object?)[]
			{
				("$machineId", session.MachineId), ("$provider", session.Provider), ("$id", session.Id), ("$name", session.Name), ("$status", session.Status),
				("$waitingFor", session.WaitingFor), ("$statusSince", session.StatusSince), ("$openedAt", session.OpenedAt), ("$lastActivityAt", session.LastActivityAt),
				("$seenAt", session.SeenAt), ("$tokens", SqliteValues.ToJson(session.Tokens)), ("$costUsd", session.CostUsd)
			}), cancellationToken);
	}

	public async Task<IReadOnlyList<AiSession>> Get(string? machineId, CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM ai_sessions WHERE $machineId IS NULL OR machine_id = $machineId",
			row => new AiSession(row.Text("machine_id"), row.Constant<Provider>("provider"), row.Text("id"), row.TextOrNull("name"), row.Constant<AiSessionStatus>("status"),
				row.TextOrNull("waiting_for"), row.Instant("status_since"), row.InstantOrNull("opened_at"), row.InstantOrNull("last_activity_at"), row.Instant("seen_at"),
				row.Json<TokenCounts>("tokens"), row.RealOrNull("cost_usd")),
			cancellationToken, ("$machineId", machineId));
	}
}
