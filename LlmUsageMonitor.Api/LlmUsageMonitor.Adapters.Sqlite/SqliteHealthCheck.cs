using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     Readiness: the application database answers a query on one of its tables.
/// </summary>
internal sealed class SqliteHealthCheck(SqliteDatabase database) : IHealthCheck
{
	public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
	{
		try
		{
			await database.Query("SELECT id FROM settings", row => row.Integer("id"), cancellationToken);
			return HealthCheckResult.Healthy();
		}
		catch (SqliteException exception)
		{
			return HealthCheckResult.Unhealthy("The SQLite database does not answer.", exception);
		}
	}
}
