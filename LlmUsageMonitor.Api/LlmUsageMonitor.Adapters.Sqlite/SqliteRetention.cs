using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     Applies the retention on start, then once a day: snapshots 30 days, resets and runs 90 days.
/// </summary>
internal sealed class SqliteRetention(SqliteDatabase database, TimeProvider time, ILogger<SqliteRetention> logger) : BackgroundService
{
	public static readonly TimeSpan SnapshotRetention = TimeSpan.FromDays(30);
	public static readonly TimeSpan JournalRetention = TimeSpan.FromDays(90);

	private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

	public async Task Purge(CancellationToken cancellationToken)
	{
		var now = time.GetUtcNow();
		// A run without end keeps its idempotency key until it is resolved, even after a long outage.
		var deleted = await database.Execute(
			"""
			DELETE FROM usage_snapshots WHERE fetched_at < $snapshots;
			DELETE FROM resets WHERE detected_at < $journals;
			DELETE FROM trigger_runs WHERE started_at < $journals;
			DELETE FROM reset_credit_runs WHERE ended_at < $journals;
			""", cancellationToken, ("$snapshots", now - SnapshotRetention), ("$journals", now - JournalRetention));
		logger.LogInformation("{Count} expired rows purged", deleted);
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(Interval, time);
		do
		{
			try
			{
				await Purge(stoppingToken);
			}
			catch (Microsoft.Data.Sqlite.SqliteException exception)
			{
				// An exception here would stop the application: the next purge catches up.
				logger.LogError(exception, "Expired rows not purged");
			}
		} while (await timer.WaitForNextTickAsync(stoppingToken));
	}
}
