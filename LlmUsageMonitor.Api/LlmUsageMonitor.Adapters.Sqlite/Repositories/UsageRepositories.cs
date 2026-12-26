using System.Data.Common;
using System.Globalization;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class UsageSnapshotRepository(SqliteDatabase database) : IUsageSnapshotRepository
{
	public Task Add(Provider provider, UsageReading reading, CancellationToken cancellationToken)
	{
		return database.ExecuteAll(
			"""
			INSERT INTO usage_snapshots (provider, window_id, fetched_at, used_percent, resets_at, window_duration_minutes)
			VALUES ($provider, $windowId, $fetchedAt, $usedPercent, $resetsAt, $duration)
			""",
			reading.Windows.Select(window => new (string, object?)[]
			{
				("$provider", provider), ("$windowId", window.Id), ("$fetchedAt", reading.FetchedAt), ("$usedPercent", window.UsedPercent),
				("$resetsAt", window.ResetsAt), ("$duration", window.WindowDurationMinutes)
			}), cancellationToken);
	}

	/// <summary>
	///     Aggregated by SQLite: one point per window and bucket, the last or the highest reading of the bucket, so a long
	///     range never loads every reading.
	/// </summary>
	public async Task<IReadOnlyList<UsageSeries>> GetHistory(Provider? provider, string? windowId, DateTimeOffset from, DateTimeOffset to, TimeSpan bucket, bool peaks,
		CancellationToken cancellationToken)
	{
		var bucketMs = Math.Max(1, (int)bucket.TotalMinutes) * 60_000L;
		// With MAX, SQLite takes the other columns from the row of the maximum.
		var points = await database.Query(
			"""
			SELECT provider, window_id, fetched_at, used_percent, resets_at, MAX(CASE WHEN $peaks THEN used_percent ELSE fetched_at END)
			FROM usage_snapshots
			WHERE fetched_at BETWEEN $from AND $to
				AND ($provider IS NULL OR provider = $provider)
				AND ($windowId IS NULL OR window_id = $windowId)
			GROUP BY provider, window_id, fetched_at / $bucket
			ORDER BY fetched_at
			""",
			row => (Provider: row.Constant<Provider>("provider"), WindowId: row.Text("window_id"),
				Point: new UsagePoint(row.Instant("fetched_at"), row.Real("used_percent"), row.InstantOrNull("resets_at"))),
			cancellationToken, ("$provider", provider), ("$windowId", windowId), ("$from", from), ("$to", to), ("$bucket", bucketMs), ("$peaks", peaks));

		return points
			.GroupBy(point => (point.Provider, point.WindowId))
			.OrderBy(group => group.Key.Provider).ThenBy(group => group.Key.WindowId, StringComparer.Ordinal)
			.Select(group => new UsageSeries(group.Key.Provider, group.Key.WindowId, group.Select(point => point.Point).ToList()))
			.ToList();
	}
}

internal sealed class ResetRepository(SqliteDatabase database) : IResetRepository
{
	public async Task<ResetEvent?> TryAdd(Provider provider, string windowId, DateTimeOffset previousFetchedAt, DateTimeOffset detectedAt, double usedBefore, double usedAfter,
		DateTimeOffset? previousResetsAt, CancellationToken cancellationToken)
	{
		var added = await database.Query(
			"""
			INSERT INTO resets (id, provider, window_id, previous_fetched_at, detected_at, used_percent_before, used_percent_after, previous_resets_at)
			VALUES ($id, $provider, $windowId, $previousFetchedAt, $detectedAt, $before, $after, $previousResetsAt)
			ON CONFLICT DO NOTHING
			RETURNING *
			""", Map, cancellationToken,
			("$id", Guid.NewGuid().ToString("N")), ("$provider", provider), ("$windowId", windowId),
			// In full precision: it identifies the transition.
			("$previousFetchedAt", previousFetchedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
			("$detectedAt", detectedAt), ("$before", usedBefore), ("$after", usedAfter), ("$previousResetsAt", previousResetsAt));
		return added.SingleOrDefault();
	}

	public async Task<ResetEvent?> GetLast(Provider provider, string windowId, CancellationToken cancellationToken)
	{
		var last = await database.Query("SELECT * FROM resets WHERE provider = $provider AND window_id = $windowId ORDER BY detected_at DESC LIMIT 1", Map, cancellationToken,
			("$provider", provider), ("$windowId", windowId));
		return last.SingleOrDefault();
	}

	private static ResetEvent Map(DbDataReader row)
	{
		return new(row.Text("id"), row.Constant<Provider>("provider"), row.Text("window_id"), row.Instant("detected_at"), row.Real("used_percent_before"),
			row.Real("used_percent_after"), row.InstantOrNull("previous_resets_at"));
	}
}
