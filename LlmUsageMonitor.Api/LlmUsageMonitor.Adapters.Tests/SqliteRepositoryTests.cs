using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Adapters.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.Adapters.Tests;

/// <summary>Database files in a temporary directory, deleted with it.</summary>
public sealed class SqliteFixture : IDisposable
{
	private readonly string _directory = Directory.CreateTempSubdirectory("llm-usage-monitor-sqlite-").FullName;

	public void Dispose()
	{
		SqliteConnection.ClearAllPools();
		Directory.Delete(_directory, true);
	}

	/// <summary>The connection string of a fresh database.</summary>
	public string CreateDatabase()
	{
		return $"Data Source={Path.Combine(_directory, $"{Guid.NewGuid():N}.db")}";
	}

	/// <summary>The SQLite adapter on a fresh database per test, or on <paramref name="connectionString" /> when given.</summary>
	public async Task<ServiceProvider> CreateServices(string? connectionString = null, TimeProvider? time = null)
	{
		connectionString ??= CreateDatabase();
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Sqlite"] = connectionString }).Build();

		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton(time ?? TimeProvider.System);
		new SqliteAdapterModule().Load(services, configuration);
		var provider = services.BuildServiceProvider();
		await provider.GetRequiredService<IStorageInitializer>().Initialize(CancellationToken.None);
		return provider;
	}
}

public sealed class SqliteRepositoryTests(SqliteFixture sqlite) : IClassFixture<SqliteFixture>
{
	[Fact]
	public async Task Reset_credit_journal_roundtrips_and_guards_each_automatic_redemption()
	{
		await using var services = await sqlite.CreateServices();
		var repository = services.GetRequiredService<IResetCreditRunRepository>();
		var run = new ResetCreditRun(Guid.NewGuid().ToString(), Provider.Codex, "credit", false, "codex:credit:1", Now, Now.AddHours(1), ResetCreditRunStatus.Running,
			Before: [new("codex/primary", 40, Now.AddDays(1), 10080)]);
		await repository.Start(run, Token);
		var duplicate = await repository.Start(run with { Id = Guid.NewGuid().ToString() }, Token);
		duplicate.Id.ShouldBe(run.Id);
		(await repository.GetAutomatic(run.AutomaticKey!, Token))!.Id.ShouldBe(run.Id);
		(await repository.GetPending(Provider.Codex, Token)).ShouldHaveSingleItem().Before!.ShouldHaveSingleItem().UsedPercent.ShouldBe(40);
		await repository.Save(run with { Status = ResetCreditRunStatus.Succeeded, EndedAt = Now, Outcome = "reset" }, Token);
		(await repository.GetPending(Provider.Codex, Token)).ShouldBeEmpty();
		(await repository.GetRecent(Provider.Codex, 10, Token)).ShouldHaveSingleItem().Status.ShouldBe(ResetCreditRunStatus.Succeeded);
	}

	[Fact]
	public async Task Reset_credit_state_roundtrips_and_settings_saves_preserve_other_sections()
	{
		await using var services = await sqlite.CreateServices();
		var states = services.GetRequiredService<IProviderStateRepository>();
		var state = new ProviderState(Provider.Claude)
		{
			ResetCredits = new(3, [new("grant", 3, Now.AddDays(1), Now, "Reset", true, false, ["seven_day"])]),
			CreditResetSuppressesTrigger = true,
			CreditResetRefreshPending = true,
			CreditResetWindowResetsAt = Now,
			PendingCreditCheck = new("job", Now.AddMinutes(10))
		};
		await states.Save(state, Token);
		var fetched = await states.Get(Provider.Claude, Token);
		fetched.ResetCredits!.Credits!.ShouldHaveSingleItem().ExpiresAt.ShouldBe(Now.AddDays(1));
		fetched.CreditResetSuppressesTrigger.ShouldBeTrue();
		fetched.PendingCreditCheck.ShouldBe(state.PendingCreditCheck);
		var settings = services.GetRequiredService<ISettingsRepository>();
		await settings.Initialize(AppSettings.CreateDefault(false), Token);
		await settings.SaveResetCredits(new(new(true, 15), new(false, 60)), Token);
		await settings.SavePolling(new(5, 10), Token);
		var saved = (await settings.Find(Token))!;
		saved.ResetCredits.Claude.ShouldBe(new ProviderResetCreditSettings(true, 15));
		saved.Polling.ShouldBe(new PollingSettings(5, 10));
	}
	private static readonly DateTimeOffset Now = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	private static ProviderTriggerSettings Prompt(string model, ReasoningEffort effort = ReasoningEffort.None)
	{
		return new(true, model, effort);
	}

	[Fact]
	public async Task The_unique_index_allows_one_automatic_trigger_per_provider_and_cycle()
	{
		await using var services = await sqlite.CreateServices();
		var runs = services.GetRequiredService<ITriggerRunRepository>();

		var first = await runs.TryStartAutomatic(Provider.Codex, "resets:2026-09-14T11:59Z", Prompt("luna"), Now, Token);
		var duplicate = await runs.TryStartAutomatic(Provider.Codex, "resets:2026-09-14T11:59Z", Prompt("luna"), Now, Token);
		var otherProvider = await runs.TryStartAutomatic(Provider.Claude, "resets:2026-09-14T11:59Z", Prompt("haiku"), Now, Token);
		await runs.StartManual(Provider.Codex, Prompt("luna"), Now, Token);
		await runs.StartManual(Provider.Codex, Prompt("luna"), Now, Token);

		first.ShouldNotBeNull();
		duplicate.ShouldBeNull();
		otherProvider.ShouldNotBeNull();
		(await runs.GetRecent(10, Token)).Count.ShouldBe(4);
	}

	[Fact]
	public async Task A_run_is_completed_and_the_runs_left_running_are_listed()
	{
		await using var services = await sqlite.CreateServices();
		var runs = services.GetRequiredService<ITriggerRunRepository>();
		var done = await runs.StartManual(Provider.Codex, Prompt("luna"), Now, Token);
		var running = await runs.StartManual(Provider.Claude, Prompt("haiku"), Now, Token);

		var completed = await runs.Complete(done.Id, TriggerStatus.Failed, Now.AddSeconds(12), "USAGE_LIMIT", "limit", null, Token);

		completed.DurationMs.ShouldBe(12_000);
		completed.Attempts.ShouldBe(1);
		(await runs.GetAllRunning(Token)).ShouldHaveSingleItem().Id.ShouldBe(running.Id);
	}

	[Fact]
	public async Task A_failed_automatic_run_starts_again_once_its_retry_is_due()
	{
		await using var services = await sqlite.CreateServices();
		var runs = services.GetRequiredService<ITriggerRunRepository>();
		const string cycle = "resets:2026-09-14T11:59Z";
		var first = await runs.TryStartAutomatic(Provider.Codex, cycle, Prompt("luna"), Now, Token);
		await runs.Complete(first!.Id, TriggerStatus.Failed, Now.AddSeconds(5), "OVERLOADED", "529", Now.AddMinutes(2), Token);

		var early = await runs.TryStartAutomatic(Provider.Codex, cycle, Prompt("luna"), Now.AddMinutes(1), Token);
		var retried = await runs.TryStartAutomatic(Provider.Codex, cycle, Prompt("luna-2", ReasoningEffort.High), Now.AddMinutes(2), Token);
		var concurrent = await runs.TryStartAutomatic(Provider.Codex, cycle, Prompt("luna"), Now.AddMinutes(2), Token);

		early.ShouldBeNull();
		concurrent.ShouldBeNull();
		retried.ShouldNotBeNull();
		retried.Id.ShouldBe(first.Id);
		(retried.Status, retried.Attempts, retried.Model, retried.Effort, retried.StartedAt).ShouldBe((TriggerStatus.Running, 2, "luna-2", ReasoningEffort.High, Now.AddMinutes(2)));
		(await runs.Get(first.Id, Token))!.Effort.ShouldBe(ReasoningEffort.High);
		(retried.EndedAt, retried.ErrorCode, retried.NextRetryAt).ShouldBe((null, null, null));
	}

	[Fact]
	public async Task A_reset_is_stored_once_per_transition()
	{
		await using var services = await sqlite.CreateServices();
		var resets = services.GetRequiredService<IResetRepository>();

		var first = await resets.TryAdd(Provider.Codex, "codex/primary", Now.AddMinutes(-3), Now, 40, 5, Now.AddMinutes(-1), Token);
		var replayed = await resets.TryAdd(Provider.Codex, "codex/primary", Now.AddMinutes(-3), Now.AddMinutes(3), 40, 5, Now.AddMinutes(-1), Token);
		var otherWindow = await resets.TryAdd(Provider.Codex, "codex/secondary", Now.AddMinutes(-3), Now, 40, 5, null, Token);
		var next = await resets.TryAdd(Provider.Codex, "codex/primary", Now.AddHours(5), Now.AddHours(5).AddMinutes(3), 30, 0, Now.AddHours(5), Token);

		first.ShouldNotBeNull();
		replayed.ShouldBeNull();
		otherWindow.ShouldNotBeNull();
		next.ShouldNotBeNull();
		(await resets.GetLast(Provider.Codex, "codex/primary", Token))!.Id.ShouldBe(next.Id);
	}

	[Fact]
	public async Task History_groups_the_snapshots_per_window_in_time_order()
	{
		await using var services = await sqlite.CreateServices();
		var snapshots = services.GetRequiredService<IUsageSnapshotRepository>();
		await snapshots.Add(Provider.Claude, new(Now.AddMinutes(-3), [new("five_hour", 10, Now.AddHours(2), 300), new("seven_day", 20, null, 10_080)]), Token);
		await snapshots.Add(Provider.Claude, new(Now, [new("five_hour", 12, Now.AddHours(2), 300)]), Token);

		var series = await snapshots.GetHistory(Provider.Claude, null, Now.AddHours(-1), Now, TimeSpan.FromMinutes(1), false, Token);

		series.Select(item => item.WindowId).ShouldBe(["five_hour", "seven_day"]);
		series[0].Points.Select(point => point.UsedPercent).ShouldBe([10, 12]);
		series[0].Points[0].ResetsAt.ShouldBe(Now.AddHours(2));
	}

	[Fact]
	public async Task History_keeps_the_last_reading_of_each_bucket()
	{
		await using var services = await sqlite.CreateServices();
		var snapshots = services.GetRequiredService<IUsageSnapshotRepository>();
		var start = new DateTimeOffset(2026, 9, 14, 11, 0, 0, TimeSpan.Zero);
		for (var minute = 0; minute < 60; minute += 3)
			await snapshots.Add(Provider.Codex, new(start.AddMinutes(minute), [new("codex/primary", minute, start.AddHours(5), 300)]), Token);

		var fiveMinutes = (await snapshots.GetHistory(Provider.Codex, "codex/primary", start, Now, TimeSpan.FromMinutes(5), false, Token)).ShouldHaveSingleItem();
		var hourly = (await snapshots.GetHistory(null, null, start, Now, TimeSpan.FromHours(1), false, Token)).ShouldHaveSingleItem();

		fiveMinutes.Points.Count.ShouldBe(12);
		fiveMinutes.Points.Select(point => point.UsedPercent).Take(3).ShouldBe([3, 9, 12]);
		fiveMinutes.Points[0].FetchedAt.ShouldBe(start.AddMinutes(3));
		fiveMinutes.Points[0].ResetsAt.ShouldBe(start.AddHours(5));
		var point = hourly.Points.ShouldHaveSingleItem();
		(point.UsedPercent, point.FetchedAt).ShouldBe((57, start.AddMinutes(57)));
	}

	[Fact]
	public async Task History_keeps_the_highest_reading_of_each_bucket_for_the_peaks()
	{
		await using var services = await sqlite.CreateServices();
		var snapshots = services.GetRequiredService<IUsageSnapshotRepository>();
		var start = new DateTimeOffset(2026, 9, 10, 0, 0, 0, TimeSpan.Zero);
		foreach (var (hour, used) in new[] { (1, 10.0), (9, 80.0), (23, 5.0), (30, 40.0), (40, 0.0) })
			await snapshots.Add(Provider.Claude, new(start.AddHours(hour), [new("five_hour", used, null, 300)]), Token);

		var points = (await snapshots.GetHistory(null, null, start, start.AddDays(2), TimeSpan.FromDays(1), true, Token)).ShouldHaveSingleItem().Points;

		points.Select(point => (point.UsedPercent, point.FetchedAt)).ShouldBe([(80, start.AddHours(9)), (40, start.AddHours(30))]);
	}

	[Fact]
	public async Task Provider_state_and_settings_round_trip()
	{
		await using var services = await sqlite.CreateServices();
		var states = services.GetRequiredService<IProviderStateRepository>();
		var settingsRepository = services.GetRequiredService<ISettingsRepository>();
		var state = new ProviderState(Provider.Claude)
		{
			LastReading = new(Now, [new("five_hour", 0, null, 300)]),
			LastFailure = new(ProviderErrorCode.RateLimited, "HTTP 429", Now),
			BackoffLevel = 2,
			BackoffUntil = Now.AddMinutes(30),
			ActiveAlerts = [NotificationKind.AuthExpired],
			CurrentCycleKey = "reset:1",
			PendingResetCheck = new("42", Now.AddHours(1)),
			TokenExpiresAt = Now.AddHours(8),
			Quota = new("business", 300, 120.5, 2, true, false, Now.AddDays(9))
		};
		var defaults = AppSettings.CreateDefault(false);
		var settings = defaults with
		{
			Polling = new(5, 7, 30),
			Notifications = defaults.Notifications with
			{
				Events = new(NotificationEvents.Default, NotificationEvents.Default with { Reset = true })
			}
		};

		await states.Save(state, Token);
		await settingsRepository.Initialize(settings, Token);
		await settingsRepository.Initialize(defaults, Token);
		var loaded = await states.Get(Provider.Claude, Token);

		loaded.LastReading!.Windows.ShouldHaveSingleItem().Id.ShouldBe("five_hour");
		(loaded with { LastReading = state.LastReading, ActiveAlerts = state.ActiveAlerts }).ShouldBe(state);
		loaded.ActiveAlerts.ShouldBe([NotificationKind.AuthExpired]);
		var savedSettings = await settingsRepository.Find(Token);
		savedSettings.ShouldBe(settings);
		savedSettings!.Notifications.Events.Claude.Reset.ShouldBeFalse();
		savedSettings.Notifications.Events.Codex.Reset.ShouldBeTrue();
		(await states.Get(Provider.Codex, Token)).ShouldBe(new(Provider.Codex));
	}

	[Fact]
	public async Task Each_settings_section_is_written_alone()
	{
		await using var services = await sqlite.CreateServices();
		var repository = services.GetRequiredService<ISettingsRepository>();
		var defaults = AppSettings.CreateDefault(true);
		await repository.Initialize(defaults, Token);
		var failure = new NotificationSendFailure(Now, "ntfy returned HTTP 502.");

		// Saves of different sections, all at once, as a user save racing with background delivery failures.
		var writes = Enumerable.Range(0, 20).SelectMany(i => new[]
		{
			repository.SaveSendFailure(failure with { At = Now.AddSeconds(i) }, Token),
			repository.SavePolling(new(5, 10), Token),
			repository.SaveTriggers(new(new(false, "sonnet", ReasoningEffort.High), new(true, "luna", ReasoningEffort.Ultra)), Token),
			repository.SaveNotifications(defaults.Notifications with { Topic = "topic_1", ReadFailureThreshold = 7 }, Token)
		});
		await Task.WhenAll(writes);

		var saved = (await repository.Find(Token))!;
		saved.Polling.ShouldBe(new(5, 10));
		saved.Triggers.Claude.ShouldBe(new(false, "sonnet", ReasoningEffort.High));
		saved.Triggers.Codex.Effort.ShouldBe(ReasoningEffort.Ultra);
		(saved.Notifications.Topic, saved.Notifications.ReadFailureThreshold).ShouldBe(("topic_1", 7));
		saved.Notifications.LastSendFailure!.Message.ShouldBe(failure.Message);

		await repository.SaveSendFailure(null, Token);
		(await repository.Find(Token))!.Notifications.LastSendFailure.ShouldBeNull();
	}

	[Fact]
	public async Task Expired_rows_are_purged_and_an_unresolved_redemption_is_kept()
	{
		var time = new FakeTimeProvider(Now);
		await using var services = await sqlite.CreateServices(time: time);
		var snapshots = services.GetRequiredService<IUsageSnapshotRepository>();
		var resets = services.GetRequiredService<IResetRepository>();
		var runs = services.GetRequiredService<ITriggerRunRepository>();
		var credits = services.GetRequiredService<IResetCreditRunRepository>();
		await snapshots.Add(Provider.Codex, new(Now, [new("codex/primary", 1, null, 300)]), Token);
		await snapshots.Add(Provider.Codex, new(Now.AddDays(1), [new("codex/primary", 2, null, 300)]), Token);
		await resets.TryAdd(Provider.Codex, "codex/primary", Now.AddMinutes(-3), Now, 40, 0, null, Token);
		await runs.StartManual(Provider.Codex, Prompt("luna"), Now, Token);
		var pending = new ResetCreditRun("pending", Provider.Codex, "credit", true, null, Now, null, ResetCreditRunStatus.Running);
		await credits.Start(pending, Token);
		await credits.Start(pending with { Id = "ended", Status = ResetCreditRunStatus.Succeeded, EndedAt = Now }, Token);
		var sessions = services.GetRequiredService<IAiSessionRepository>();
		await sessions.Save([new("pc-1", Provider.Claude, "s1", null, AiSessionStatus.Closed, null, Now, null, null, Now, TokenCounts.Zero, null)], Token);
		var retention = services.GetServices<IHostedService>().OfType<SqliteRetention>().Single();

		time.SetUtcNow(Now.AddDays(729));
		await retention.Purge(Token);
		(await snapshots.GetHistory(null, null, Now, Now.AddDays(1), TimeSpan.FromMinutes(1), false, Token)).ShouldHaveSingleItem().Points.Count.ShouldBe(2);
		(await resets.GetLast(Provider.Codex, "codex/primary", Token)).ShouldNotBeNull();
		(await runs.GetRecent(10, Token)).ShouldHaveSingleItem();
		(await sessions.Get(null, Token)).ShouldHaveSingleItem();

		time.SetUtcNow(Now.AddDays(730).AddMinutes(1));
		await retention.Purge(Token);

		(await snapshots.GetHistory(null, null, Now, Now.AddDays(1), TimeSpan.FromMinutes(1), false, Token)).ShouldHaveSingleItem().Points.ShouldHaveSingleItem().UsedPercent.ShouldBe(2);
		(await resets.GetLast(Provider.Codex, "codex/primary", Token)).ShouldBeNull();
		(await runs.GetRecent(10, Token)).ShouldBeEmpty();
		(await credits.GetRecent(Provider.Codex, 10, Token)).ShouldHaveSingleItem().Id.ShouldBe("pending");
		(await sessions.Get(null, Token)).ShouldBeEmpty();
	}

	[Fact]
	public async Task The_same_cycle_started_concurrently_runs_once()
	{
		await using var services = await sqlite.CreateServices();
		var runs = services.GetRequiredService<ITriggerRunRepository>();

		var started = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => runs.TryStartAutomatic(Provider.Claude, "reset:1", Prompt("haiku"), Now, Token))));

		started.Count(run => run is { }).ShouldBe(1);
	}

	[Fact]
	public async Task The_data_survives_a_restart()
	{
		var database = sqlite.CreateDatabase();
		await using (var first = await sqlite.CreateServices(database))
		{
			await first.GetRequiredService<ISettingsRepository>().Initialize(AppSettings.CreateDefault(true), Token);
			await first.GetRequiredService<IProviderStateRepository>().Save(new(Provider.Claude) { CurrentCycleKey = "reset:1" }, Token);
		}

		await using var next = await sqlite.CreateServices(database);

		(await next.GetRequiredService<ISettingsRepository>().Find(Token)).ShouldBe(AppSettings.CreateDefault(true));
		(await next.GetRequiredService<IProviderStateRepository>().Get(Provider.Claude, Token)).CurrentCycleKey.ShouldBe("reset:1");
	}

	[Fact]
	public async Task A_state_written_by_another_version_is_still_read()
	{
		await using var services = await sqlite.CreateServices();
		await services.GetRequiredService<SqliteDatabase>().Execute("INSERT INTO provider_states (provider, state) VALUES ('Codex', $state)", Token,
			("$state", """{ "provider": "Codex", "lastFailure": { "code": "NOT_KNOWN_YET", "message": "x", "at": "2026-09-14T12:00:00+00:00" }, "removedField": 1 }"""));

		var state = await services.GetRequiredService<IProviderStateRepository>().Get(Provider.Codex, Token);

		state.LastFailure!.Code.ShouldBe(ProviderErrorCode.UnexpectedError);
		state.ActiveAlerts.ShouldBeEmpty();
	}

	[Fact]
	public async Task Saving_a_section_before_the_settings_exist_fails()
	{
		await using var services = await sqlite.CreateServices();
		var settings = services.GetRequiredService<ISettingsRepository>();

		(await settings.Find(Token)).ShouldBeNull();
		await Should.ThrowAsync<InvalidOperationException>(() => settings.SavePolling(new(5, 10), Token));
	}

	[Fact]
	public async Task An_unknown_run_is_not_found_and_cannot_be_completed()
	{
		await using var services = await sqlite.CreateServices();
		var runs = services.GetRequiredService<ITriggerRunRepository>();
		var credits = services.GetRequiredService<IResetCreditRunRepository>();

		(await runs.Get("unknown", Token)).ShouldBeNull();
		await Should.ThrowAsync<InvalidOperationException>(() => runs.Complete("unknown", TriggerStatus.Failed, Now, null, null, null, Token));
		await Should.ThrowAsync<InvalidOperationException>(() => credits.Save(new("unknown", Provider.Codex, "credit", true, null, Now, null, ResetCreditRunStatus.Failed), Token));
	}

	[Fact]
	public async Task The_health_check_fails_without_a_usable_database()
	{
		await using var services = await sqlite.CreateServices();
		await using var broken = new ServiceCollection().AddSingleton(new SqliteDatabase("Data Source=/nonexistent/usage.db")).BuildServiceProvider();

		(await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Token)).Status.ShouldBe(HealthStatus.Healthy);
		(await new SqliteHealthCheck(broken.GetRequiredService<SqliteDatabase>()).CheckHealthAsync(new(), Token)).Status.ShouldBe(HealthStatus.Unhealthy);
	}
}

public sealed class SqliteDataProtectionTests(SqliteFixture sqlite) : IClassFixture<SqliteFixture>
{
	[Fact]
	public async Task A_secret_protected_by_one_process_is_read_by_the_next_one()
	{
		var database = sqlite.CreateDatabase();
		string protectedToken;
		await using (var first = await sqlite.CreateServices(database))
		{
			protectedToken = first.GetRequiredService<ISecretProtector>().Protect("tk_secret");
		}

		await using var next = await sqlite.CreateServices(database);

		protectedToken.ShouldNotContain("tk_secret");
		next.GetRequiredService<ISecretProtector>().Unprotect(protectedToken).ShouldBe("tk_secret");
		new SqliteXmlRepository(next.GetRequiredService<SqliteDatabase>()).GetAllElements().ShouldHaveSingleItem();
	}
}
