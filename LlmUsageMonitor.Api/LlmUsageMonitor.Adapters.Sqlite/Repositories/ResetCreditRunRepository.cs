using System.Data.Common;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class ResetCreditRunRepository(SqliteDatabase database) : IResetCreditRunRepository
{
	public async Task<ResetCreditRun> Start(ResetCreditRun run, CancellationToken cancellationToken)
	{
		var inserted = await database.Execute(
			"""
			INSERT INTO reset_credit_runs (id, provider, credit_id, manual, automatic_key, started_at, expires_at, status, attempts, ended_at, next_retry_at, outcome, before, after)
			VALUES ($id, $provider, $creditId, $manual, $automaticKey, $startedAt, $expiresAt, $status, $attempts, $endedAt, $nextRetryAt, $outcome, $before, $after)
			ON CONFLICT DO NOTHING
			""", cancellationToken, Parameters(run));
		if (inserted > 0)
		{
			return run;
		}

		return (await database.Query("SELECT * FROM reset_credit_runs WHERE id = $id OR automatic_key = $automaticKey", Map, cancellationToken,
			("$id", run.Id), ("$automaticKey", run.AutomaticKey))).Single();
	}

	public async Task Save(ResetCreditRun run, CancellationToken cancellationToken)
	{
		var updated = await database.Execute(
			"""
			UPDATE reset_credit_runs
			SET provider = $provider, credit_id = $creditId, manual = $manual, automatic_key = $automaticKey, started_at = $startedAt, expires_at = $expiresAt,
				status = $status, attempts = $attempts, ended_at = $endedAt, next_retry_at = $nextRetryAt, outcome = $outcome, before = $before, after = $after
			WHERE id = $id
			""", cancellationToken, Parameters(run));
		if (updated == 0)
		{
			throw new InvalidOperationException("The reset redemption was not durably started.");
		}
	}

	public async Task<ResetCreditRun?> Get(string id, CancellationToken cancellationToken)
	{
		return (await database.Query("SELECT * FROM reset_credit_runs WHERE id = $id", Map, cancellationToken, ("$id", id))).SingleOrDefault();
	}

	public async Task<ResetCreditRun?> GetAutomatic(string automaticKey, CancellationToken cancellationToken)
	{
		return (await database.Query("SELECT * FROM reset_credit_runs WHERE automatic_key = $automaticKey", Map, cancellationToken, ("$automaticKey", automaticKey))).SingleOrDefault();
	}

	public async Task<IReadOnlyList<ResetCreditRun>> GetPending(Provider provider, CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM reset_credit_runs WHERE provider = $provider AND status = $running ORDER BY started_at", Map, cancellationToken,
			("$provider", provider), ("$running", ResetCreditRunStatus.Running));
	}

	public async Task<IReadOnlyList<ResetCreditRun>> GetRecent(Provider provider, int count, CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM reset_credit_runs WHERE provider = $provider ORDER BY started_at DESC LIMIT $count", Map, cancellationToken,
			("$provider", provider), ("$count", count));
	}

	private static (string, object?)[] Parameters(ResetCreditRun run)
	{
		return
		[
			("$id", run.Id), ("$provider", run.Provider), ("$creditId", run.CreditId), ("$manual", run.Manual), ("$automaticKey", run.AutomaticKey),
			("$startedAt", run.StartedAt), ("$expiresAt", run.ExpiresAt), ("$status", run.Status), ("$attempts", run.Attempts), ("$endedAt", run.EndedAt),
			("$nextRetryAt", run.NextRetryAt), ("$outcome", run.Outcome), ("$before", run.Before is null ? null : SqliteValues.ToJson(run.Before)),
			("$after", run.After is null ? null : SqliteValues.ToJson(run.After))
		];
	}

	private static ResetCreditRun Map(DbDataReader row)
	{
		return new(row.Text("id"), row.Constant<Provider>("provider"), row.Text("credit_id"), row.Integer("manual") != 0, row.TextOrNull("automatic_key"),
			row.Instant("started_at"), row.InstantOrNull("expires_at"), row.Constant<ResetCreditRunStatus>("status"), (int)row.Integer("attempts"),
			row.InstantOrNull("ended_at"), row.InstantOrNull("next_retry_at"), row.TextOrNull("outcome"), row.JsonOrNull<IReadOnlyList<UsageWindow>>("before"),
			row.JsonOrNull<IReadOnlyList<UsageWindow>>("after"));
	}
}
