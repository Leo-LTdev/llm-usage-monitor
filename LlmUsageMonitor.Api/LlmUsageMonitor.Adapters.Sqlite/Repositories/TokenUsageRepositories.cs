using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class TokenUsageRepository(SqliteDatabase database) : ITokenUsageRepository
{
	public Task Upsert(IReadOnlyList<TokenUsageBucket> buckets, CancellationToken cancellationToken)
	{
		return database.ExecuteAll(
			"""
			INSERT OR REPLACE INTO token_usage (machine_id, provider, model, hour, input, cache_read, cache_write, output, cost)
			VALUES ($machineId, $provider, $model, $hour, $input, $cacheRead, $cacheWrite, $output, $cost)
			""",
			buckets.Select(bucket => new (string, object?)[]
			{
				("$machineId", bucket.MachineId), ("$provider", bucket.Provider), ("$model", bucket.Model), ("$hour", bucket.Hour), ("$input", bucket.Tokens.Input),
				("$cacheRead", bucket.Tokens.CacheRead), ("$cacheWrite", bucket.Tokens.CacheWrite), ("$output", bucket.Tokens.Output),
				("$cost", bucket.Cost is null ? null : SqliteValues.ToJson(bucket.Cost))
			}), cancellationToken);
	}

	public async Task<IReadOnlyList<TokenUsageBucket>> Get(DateTimeOffset from, DateTimeOffset to, string? machineId, CancellationToken cancellationToken)
	{
		return await database.Query(
			"SELECT * FROM token_usage WHERE hour >= $from AND hour < $to AND ($machineId IS NULL OR machine_id = $machineId)",
			row => new TokenUsageBucket(row.Text("machine_id"), row.Constant<Provider>("provider"), row.Text("model"), row.Instant("hour"),
				new(row.Integer("input"), row.Integer("cache_read"), row.Integer("cache_write"), row.Integer("output")), row.JsonOrNull<TokenCost>("cost")),
			cancellationToken, ("$from", from), ("$to", to), ("$machineId", machineId));
	}
}

internal sealed class UsageMachineRepository(SqliteDatabase database) : IUsageMachineRepository
{
	public Task Save(UsageMachine machine, CancellationToken cancellationToken)
	{
		return database.Execute("INSERT OR REPLACE INTO usage_machines (id, name, last_upload_at) VALUES ($id, $name, $lastUploadAt)", cancellationToken,
			("$id", machine.Id), ("$name", machine.Name), ("$lastUploadAt", machine.LastUploadAt));
	}

	public async Task<IReadOnlyList<UsageMachine>> GetAll(CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM usage_machines", row => new UsageMachine(row.Text("id"), row.Text("name"), row.Instant("last_upload_at")), cancellationToken);
	}
}

internal sealed class ModelPriceRepository(SqliteDatabase database) : IModelPriceRepository
{
	public Task Save(IReadOnlyList<ModelPrice> prices, CancellationToken cancellationToken)
	{
		return database.ExecuteAll(
			"""
			INSERT OR REPLACE INTO model_prices (model, input_per_token, output_per_token, cache_read_per_token, cache_write_per_token)
			VALUES ($model, $input, $output, $cacheRead, $cacheWrite)
			""",
			prices.Select(price => new (string, object?)[]
			{
				("$model", price.Model), ("$input", price.InputPerToken), ("$output", price.OutputPerToken), ("$cacheRead", price.CacheReadPerToken), ("$cacheWrite", price.CacheWritePerToken)
			}), cancellationToken);
	}

	public async Task<IReadOnlyList<ModelPrice>> Find(IReadOnlyCollection<string> models, CancellationToken cancellationToken)
	{
		return await database.Query("SELECT * FROM model_prices WHERE model IN (SELECT value FROM json_each($models))",
			row => new ModelPrice(row.Text("model"), row.Real("input_per_token"), row.Real("output_per_token"), row.RealOrNull("cache_read_per_token"), row.RealOrNull("cache_write_per_token")),
			cancellationToken, ("$models", SqliteValues.ToJson(models)));
	}

	public async Task<bool> Any(CancellationToken cancellationToken)
	{
		return (await database.Query("SELECT 1 AS found FROM model_prices LIMIT 1", row => row.Integer("found"), cancellationToken)).Count > 0;
	}
}
