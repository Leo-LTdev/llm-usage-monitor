using LlmUsageMonitor.Abstractions.Configurations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     Applies the retention on start, then once a day: <see cref="AppConfig.HistoryRetentionDays" />.
/// </summary>
internal sealed class SqliteRetention(SqliteDatabase database, IOptions<AppConfig> config, TimeProvider time, ILogger<SqliteRetention> logger) : BackgroundService
{
	/// <summary>A mistyped setting must not erase the history.</summary>
	public const int MinRetentionDays = 30;

	private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

	public async Task Purge(CancellationToken cancellationToken)
	{
		var limit = time.GetUtcNow() - TimeSpan.FromDays(Math.Max(MinRetentionDays, config.Value.HistoryRetentionDays));
		// A run without end keeps its idempotency key until it is resolved, even after a long outage.
		var deleted = await database.Execute(
			"""
			DELETE FROM usage_snapshots WHERE fetched_at < $limit;
			DELETE FROM resets WHERE detected_at < $limit;
			DELETE FROM trigger_runs WHERE started_at < $limit;
			DELETE FROM reset_credit_runs WHERE ended_at < $limit;
			DELETE FROM ai_sessions WHERE seen_at < $limit;
			""", cancellationToken, ("$limit", limit));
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
