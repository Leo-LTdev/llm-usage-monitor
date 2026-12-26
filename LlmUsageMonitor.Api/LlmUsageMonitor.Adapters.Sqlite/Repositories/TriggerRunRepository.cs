using System.Data.Common;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class TriggerRunRepository(SqliteDatabase database) : ITriggerRunRepository
{
	public async Task<TriggerRun?> TryStartAutomatic(Provider provider, string cycleKey, ProviderTriggerSettings prompt, DateTimeOffset startedAt, CancellationToken cancellationToken)
	{
		if (await Insert(provider, false, cycleKey, prompt, startedAt, cancellationToken) is { } started)
		{
			return started;
		}

		// The unique index proves this cycle already had its automatic trigger: only a failed run whose retry is due starts again.
		var retried = await database.Query(
			"""
			UPDATE trigger_runs
			SET status = $running, model = $model, effort = $effort, started_at = $startedAt, attempts = attempts + 1,
				ended_at = NULL, error_code = NULL, error = NULL, next_retry_at = NULL
			WHERE provider = $provider AND cycle_key = $cycleKey AND manual = 0 AND status = $failed AND next_retry_at <= $startedAt
			RETURNING *
			""", Map, cancellationToken,
			("$running", TriggerStatus.Running), ("$model", prompt.Model), ("$effort", prompt.Effort), ("$startedAt", startedAt),
			("$provider", provider), ("$cycleKey", cycleKey), ("$failed", TriggerStatus.Failed));
		return retried.SingleOrDefault();
	}

	public async Task<TriggerRun> StartManual(Provider provider, ProviderTriggerSettings prompt, DateTimeOffset startedAt, CancellationToken cancellationToken)
	{
		return await Insert(provider, true, null, prompt, startedAt, cancellationToken) ?? throw new InvalidOperationException("The manual trigger run was not stored.");
	}

	public async Task<TriggerRun> Complete(string id, TriggerStatus status, DateTimeOffset endedAt, string? errorCode, string? error, DateTimeOffset? nextRetryAt,
		CancellationToken cancellationToken)
	{
		var completed = await database.Query(
			"""
			UPDATE trigger_runs
			SET status = $status, ended_at = $endedAt, error_code = $errorCode, error = $error, next_retry_at = $nextRetryAt
			WHERE id = $id
			RETURNING *
			""", Map, cancellationToken,
			("$id", id), ("$status", status), ("$endedAt", endedAt), ("$errorCode", errorCode), ("$error", error), ("$nextRetryAt", nextRetryAt));
		return completed.SingleOrDefault() ?? throw new InvalidOperationException($"Trigger run {id} does not exist.");
	}

	public async Task<TriggerRun?> Get(string id, CancellationToken cancellationToken)
	{
		return (await database.Query("SELECT * FROM trigger_runs WHERE id = $id", Map, cancellationToken, ("$id", id))).SingleOrDefault();
	}

	public async Task<TriggerRun?> GetRunning(Provider provider, CancellationToken cancellationToken)
	{
		var running = await database.Query("SELECT * FROM trigger_runs WHERE provider = $provider AND status = $running ORDER BY started_at DESC LIMIT 1", Map, cancellationToken,
			("$provider", provider), ("$running", TriggerStatus.Running));
		return running.SingleOrDefault();
	}

	public async Task<IReadOnlyList<TriggerRun>> GetRecent(int count, CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM trigger_runs ORDER BY started_at DESC LIMIT $count", Map, cancellationToken, ("$count", count));
	}

	public async Task<IReadOnlyList<TriggerRun>> GetBetween(Provider? provider, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
	{
		return await database.Query(
			"SELECT * FROM trigger_runs WHERE started_at BETWEEN $from AND $to AND ($provider IS NULL OR provider = $provider) ORDER BY started_at", Map, cancellationToken,
			("$from", from), ("$to", to), ("$provider", provider));
	}

	public async Task<IReadOnlyList<TriggerRun>> GetAllRunning(CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM trigger_runs WHERE status = $running", Map, cancellationToken, ("$running", TriggerStatus.Running));
	}

	/// <summary>Returns <c>null</c> when the automatic run of the cycle is already stored.</summary>
	private async Task<TriggerRun?> Insert(Provider provider, bool manual, string? cycleKey, ProviderTriggerSettings prompt, DateTimeOffset startedAt, CancellationToken cancellationToken)
	{
		var inserted = await database.Query(
			"""
			INSERT INTO trigger_runs (id, provider, manual, cycle_key, model, effort, status, started_at, attempts)
			VALUES ($id, $provider, $manual, $cycleKey, $model, $effort, $running, $startedAt, 1)
			ON CONFLICT DO NOTHING
			RETURNING *
			""", Map, cancellationToken,
			("$id", Guid.NewGuid().ToString("N")), ("$provider", provider), ("$manual", manual), ("$cycleKey", cycleKey), ("$model", prompt.Model),
			("$effort", prompt.Effort), ("$running", TriggerStatus.Running), ("$startedAt", startedAt));
		return inserted.SingleOrDefault();
	}

	private static TriggerRun Map(DbDataReader row)
	{
		return new(row.Text("id"), row.Constant<Provider>("provider"), row.Integer("manual") != 0, row.TextOrNull("cycle_key"), row.Text("model"),
			row.Constant<TriggerStatus>("status"), row.Instant("started_at"), row.InstantOrNull("ended_at"), row.TextOrNull("error_code"), row.TextOrNull("error"),
			(int)row.Integer("attempts"), row.InstantOrNull("next_retry_at"))
		{
			Effort = row.Constant<ReasoningEffort>("effort")
		};
	}
}
