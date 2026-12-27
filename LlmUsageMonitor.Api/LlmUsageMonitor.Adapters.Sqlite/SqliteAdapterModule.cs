using LlmUsageMonitor.Abstractions.Helpers;
using LlmUsageMonitor.Abstractions.Injections;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Adapters.Sqlite.Repositories;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     The application storage: one database file, the repositories, and the Data Protection key ring, next to the data it
///     protects (the ntfy token).
/// </summary>
public sealed class SqliteAdapterModule : IModule
{
	public void Load(IServiceCollection services, IConfiguration configuration)
	{
		var connectionString = configuration.GetConnectionString("Sqlite") ?? throw new InvalidOperationException("ConnectionStrings:Sqlite is required.");
		services.AddSingleton(new SqliteDatabase(connectionString));
		services.TryAddSingleton(TimeProvider.System);

		services.AddHealthChecks().AddCheck<SqliteHealthCheck>("sqlite", tags: [HealthCheckTags.Ready], timeout: TimeSpan.FromSeconds(5));

		services.AddSingleton<IStorageInitializer, SqliteStorageInitializer>();
		services.AddSingleton<IUsageSnapshotRepository, UsageSnapshotRepository>();
		services.AddSingleton<IResetRepository, ResetRepository>();
		services.AddSingleton<ITriggerRunRepository, TriggerRunRepository>();
		services.AddSingleton<IResetCreditRunRepository, ResetCreditRunRepository>();
		services.AddSingleton<IProviderStateRepository, ProviderStateRepository>();
		services.AddSingleton<ISettingsRepository, SettingsRepository>();
		services.AddSingleton<ITokenUsageRepository, TokenUsageRepository>();
		services.AddSingleton<IUsageMachineRepository, UsageMachineRepository>();
		services.AddSingleton<IAiSessionRepository, AiSessionRepository>();
		services.AddSingleton<ISessionSetupRepository, SessionSetupRepository>();
		services.AddSingleton<IModelPriceRepository, ModelPriceRepository>();

		services.AddDataProtection().SetApplicationName("llm-usage-monitor");
		services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
		// The build-time OpenAPI generation must not create the database: its key ring stays in memory.
		services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(sp => new ConfigureOptions<KeyManagementOptions>(options =>
			options.XmlRepository = OpenApiGeneration.IsRunning ? new TransientXmlRepository() : new SqliteXmlRepository(sp.GetRequiredService<SqliteDatabase>())));

		if (!OpenApiGeneration.IsRunning)
		{
			// Started after the AppInitializer of the core module, which creates the tables.
			services.AddHostedService<SqliteRetention>();
		}
	}
}
