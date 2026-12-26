using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using LlmUsageMonitor.Core.Health;
using LlmUsageMonitor.Core.Hosting;
using LlmUsageMonitor.Core.Services;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static LlmUsageMonitor.Core.Tests.TestHarness;

namespace LlmUsageMonitor.Core.Tests;

/// <summary>
///     The start of the application, the scheduling of the Claude keep-alive and the cancellation of a reading.
/// </summary>
public sealed class LifecycleTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_start_prepares_the_storage_recovers_the_runs_and_schedules_every_job()
	{
		var harness = new TestHarness();
		harness.Runs.Start(Provider.Codex, false, "cycle", new(true, "gpt", ReasoningEffort.None), Start.AddMinutes(-5));
		var storage = new RecordingStorage();
		var prices = new InMemoryPrices();

		await new AppInitializer(storage, harness.Settings, harness.Triggers, prices, harness.States, harness.Scheduler, harness.AppConfig, NullLogger<AppInitializer>.Instance).StartAsync(Token);

		storage.Initialized.ShouldBeTrue();
		var interrupted = harness.Runs.All.ShouldHaveSingleItem();
		interrupted.Status.ShouldBe(TriggerStatus.Failed);
		interrupted.ErrorCode.ShouldBe(ProviderErrorCode.Interrupted.ToStoredCode());
		harness.Scheduler.PollIntervals.ShouldBe(new Dictionary<Provider, int> { [Provider.Claude] = 3, [Provider.Codex] = 3, [Provider.Copilot] = 15, [Provider.Gemini] = 15 });
		harness.Scheduler.EnqueuedPolls.ShouldBe([Provider.Claude, Provider.Codex, Provider.Copilot, Provider.Gemini]);
		harness.Scheduler.PriceRefreshScheduled.ShouldBeTrue();
		harness.Scheduler.JobPurgeScheduled.ShouldBeTrue();
		// No price yet: they are downloaded at once instead of waiting for the daily refresh.
		harness.Scheduler.EnqueuedPriceRefreshes.ShouldBe(1);
	}

	[Fact]
	public async Task A_disabled_provider_is_neither_read_nor_shown_nor_counted_in_the_readiness()
	{
		var harness = new TestHarness(true, Provider.Copilot, Provider.Gemini);

		await new AppInitializer(new RecordingStorage(), harness.Settings, harness.Triggers, new InMemoryPrices(), harness.States, harness.Scheduler, harness.AppConfig, NullLogger<AppInitializer>.Instance).StartAsync(Token);
		await harness.Settings.UpdatePolling(new(5, 5, 30), Token);

		harness.Scheduler.EnqueuedPolls.ShouldBe([Provider.Claude, Provider.Codex]);
		harness.Scheduler.PollIntervals.Keys.ShouldBe([Provider.Claude, Provider.Codex]);
		var dashboard = await new DashboardService(harness.States, harness.Runs, harness.Settings, harness.Time, harness.CreditRuns, harness.AppConfig).GetDashboard(Token);
		dashboard.Providers.Select(provider => provider.Provider).ShouldBe([Provider.Claude, Provider.Codex]);
		foreach (var provider in new[] { Provider.Claude, Provider.Codex }) await harness.States.Save(new(provider) { LastSuccessAt = Start }, Token);
		(await new PollingHealthCheck(harness.States, harness.Settings, harness.AppConfig, harness.Time).CheckHealthAsync(new(), Token)).Status.ShouldBe(HealthStatus.Healthy);
	}

	[Fact]
	public async Task The_jobs_lost_with_the_previous_process_are_scheduled_again_by_the_first_reading()
	{
		var harness = new TestHarness();
		harness.ClaudeReader.Respond = () => [new("five_hour", 40, Start.AddHours(2), 300)];
		await harness.Monitor.Poll(Provider.Claude, Token);
		var before = harness.States.Stored[Provider.Claude];
		before.PendingResetCheck.ShouldNotBeNull();
		before.KeepAlive.ShouldNotBeNull();

		await new AppInitializer(new RecordingStorage(), harness.Settings, harness.Triggers, new InMemoryPrices(), harness.States, harness.Scheduler, harness.AppConfig, NullLogger<AppInitializer>.Instance).StartAsync(Token);
		harness.States.Stored[Provider.Claude].ShouldBe(before with { PendingResetCheck = null, KeepAlive = null });
		await harness.Monitor.Poll(Provider.Claude, Token);

		var after = harness.States.Stored[Provider.Claude];
		after.PendingResetCheck!.RunAt.ShouldBe(before.PendingResetCheck.RunAt);
		after.PendingResetCheck.JobId.ShouldBe(harness.Scheduler.PostResetChecks[^1].JobId);
		after.PendingResetCheck.JobId.ShouldNotBe(before.PendingResetCheck.JobId);
		after.KeepAlive!.RunAt.ShouldBe(before.KeepAlive.RunAt);
		after.KeepAlive.JobId.ShouldNotBe(before.KeepAlive.JobId);
	}

	[Fact]
	public async Task The_known_prices_wait_for_the_daily_refresh()
	{
		var harness = new TestHarness();
		var prices = new InMemoryPrices();
		await prices.Save([new("claude-sonnet-4", 3, 15, null, null)], Token);

		await new AppInitializer(new RecordingStorage(), harness.Settings, harness.Triggers, prices, harness.States, harness.Scheduler, harness.AppConfig, NullLogger<AppInitializer>.Instance).StartAsync(Token);

		harness.Scheduler.EnqueuedPriceRefreshes.ShouldBe(0);
		harness.Scheduler.PriceRefreshScheduled.ShouldBeTrue();
	}

	[Fact]
	public async Task The_keep_alive_is_scheduled_four_minutes_before_the_expiry_and_moved_with_it()
	{
		var harness = new TestHarness();
		harness.Session.ExpiresAt = Start.AddHours(8);

		await harness.KeepAlive.Run(Token);
		harness.Scheduler.KeepAlives.ShouldHaveSingleItem().RunAt.ShouldBe(Start.AddHours(8).AddMinutes(-4));
		harness.States.Stored[Provider.Claude].TokenExpiresAt.ShouldBe(Start.AddHours(8));

		// Unchanged expiry: the scheduled job stays.
		await harness.KeepAlive.Run(Token);
		harness.Scheduler.KeepAlives.Count.ShouldBe(1);
		harness.Scheduler.Deleted.ShouldBeEmpty();

		// Another CLI process refreshed the token: the job follows the new expiry, the old one is deleted.
		harness.Session.ExpiresAt = Start.AddHours(10);
		await harness.KeepAlive.Run(Token);
		harness.Scheduler.KeepAlives.Count.ShouldBe(2);
		harness.Scheduler.KeepAlives[^1].RunAt.ShouldBe(Start.AddHours(10).AddMinutes(-4));
		harness.Scheduler.Deleted.ShouldBe([harness.Scheduler.KeepAlives[0].JobId]);
		harness.States.Stored[Provider.Claude].KeepAlive!.JobId.ShouldBe(harness.Scheduler.KeepAlives[1].JobId);
	}

	[Fact]
	public async Task A_token_close_to_its_expiry_is_refreshed_and_the_keep_alive_follows_the_new_one()
	{
		var harness = new TestHarness();
		harness.Session.ExpiresAt = Start.AddMinutes(3);
		harness.Session.OnRefresh = _ => Start.AddHours(8);

		await harness.KeepAlive.Run(Token);

		harness.Session.Refreshes.ShouldBe(1);
		harness.Scheduler.KeepAlives.ShouldHaveSingleItem().RunAt.ShouldBe(Start.AddHours(8).AddMinutes(-4));
		harness.States.Stored[Provider.Claude].LastFailure.ShouldBeNull();
	}

	[Fact]
	public async Task A_cancelled_reading_is_neither_a_failure_nor_a_reading()
	{
		var harness = new TestHarness();
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
		harness.CodexReader.Respond = () =>
		{
			// The job is stopping (service shutdown or deleted job) while the CLI runs.
			cancellation.Cancel();
			throw new OperationCanceledException(cancellation.Token);
		};

		await Should.ThrowAsync<OperationCanceledException>(() => harness.Monitor.Poll(Provider.Codex, cancellation.Token));

		harness.States.Stored.ShouldNotContainKey(Provider.Codex);
		harness.Snapshots.Added.ShouldBeEmpty();
		harness.Sender.Sent.ShouldBeEmpty();
	}

	private sealed class RecordingStorage : IStorageInitializer
	{
		public bool Initialized { get; private set; }

		public Task Initialize(CancellationToken cancellationToken)
		{
			Initialized = true;
			return Task.CompletedTask;
		}
	}
}
