using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

/// <summary>One statement per change: a proposal made while the workstation reports is never lost.</summary>
internal sealed class SessionSetupRepository(SqliteDatabase database) : ISessionSetupRepository
{
	public Task Report(string machineId, string machineName, SessionSetup current, SessionSetup? answered, DateTimeOffset at, CancellationToken cancellationToken)
	{
		return database.Execute(
			"""
			INSERT INTO session_setups (machine_id, machine_name, current, updated_at) VALUES ($machineId, $machineName, $current, $at)
			ON CONFLICT (machine_id) DO UPDATE SET
				machine_name = excluded.machine_name,
				current = excluded.current,
				updated_at = CASE WHEN current = excluded.current THEN updated_at ELSE excluded.updated_at END,
				proposed = CASE WHEN proposed = excluded.current OR proposed = $answered THEN NULL ELSE proposed END
			""", cancellationToken,
			("$machineId", machineId), ("$machineName", machineName), ("$current", SqliteValues.ToJson(current)), ("$at", at),
			("$answered", answered is null ? null : SqliteValues.ToJson(answered)));
	}

	public Task Propose(string machineId, SessionSetup proposed, CancellationToken cancellationToken)
	{
		return database.Execute("UPDATE session_setups SET proposed = NULLIF($proposed, current) WHERE machine_id = $machineId", cancellationToken,
			("$machineId", machineId), ("$proposed", SqliteValues.ToJson(proposed)));
	}

	public async Task<IReadOnlyList<WorkstationSetup>> GetAll(CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM session_setups ORDER BY machine_name, machine_id",
			row => new WorkstationSetup(row.Text("machine_id"), row.Text("machine_name"), row.Json<SessionSetup>("current"), row.Instant("updated_at"),
				row.TextOrNull("proposed") is null ? null : row.Json<SessionSetup>("proposed")), cancellationToken);
	}
}
