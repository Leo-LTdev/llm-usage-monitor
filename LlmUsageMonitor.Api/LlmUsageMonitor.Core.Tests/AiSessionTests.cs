using Elyspio.Utils.Results;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Core.Services;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.Core.Tests;

public sealed class AiSessionTests
{
	private static readonly ModelPrice Opus = new("claude-opus-5", 5e-6, 25e-6, 0.5e-6, 6.25e-6);

	private readonly TestHarness _harness = new();
	private readonly InMemorySessions _sessions = new();
	private readonly InMemoryPrices _prices = new();
	private readonly AiSessionService _service;

	public AiSessionTests()
	{
		_prices.Stored.Add(Opus);
		_service = new(_sessions, new InMemoryMachines(), _prices, _harness.Notifications, _harness.Time);
	}

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData(AiSessionStatus.Idle, null, "Claude : l'IA a terminé", "Après 3 min de travail.")]
	[InlineData(AiSessionStatus.Waiting, "permission prompt", "Claude : l'IA a besoin de toi", "Elle demande une autorisation, après 3 min de travail.")]
	[InlineData(AiSessionStatus.Waiting, "input needed", "Claude : l'IA a besoin de toi", "Elle attend ta réponse, après 3 min de travail.")]
	[InlineData(AiSessionStatus.Closed, null, "Claude : l'IA a terminé", "Session fermée après 3 min de travail.")]
	public async Task The_end_of_a_long_run_is_notified_once_without_the_title(AiSessionStatus end, string? waitingFor, string title, string body)
	{
		await RunFor(3);

		await Upload(Session(end) with { WaitingFor = waitingFor });
		NextMinute();
		await Upload(Session(end) with { WaitingFor = waitingFor });

		var message = _harness.Sender.Sent.ShouldHaveSingleItem();
		message.Title.ShouldBe(title);
		message.Body.ShouldContain(body);
		$"{message.Title}{message.Body}".ShouldNotContain("Home server");
	}

	[Fact]
	public async Task A_short_run_is_not_notified()
	{
		await RunFor(2);

		await Upload(Session(AiSessionStatus.Idle));

		_harness.Sender.Sent.ShouldBeEmpty();
	}

	[Fact]
	public async Task The_sleep_of_the_workstation_is_not_working_time()
	{
		await RunFor(2);
		_harness.Time.Advance(TimeSpan.FromHours(8));

		await Upload(Session(AiSessionStatus.Idle));

		_harness.Sender.Sent.ShouldBeEmpty();
	}

	[Fact]
	public async Task A_run_that_goes_on_after_the_sleep_counts_without_it()
	{
		await RunFor(2);
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await RunFor(1);

		await Upload(Session(AiSessionStatus.Idle));
		_harness.Sender.Sent.ShouldBeEmpty();

		await RunFor(4);
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await RunFor(3);
		await Upload(Session(AiSessionStatus.Idle));
		_harness.Sender.Sent.ShouldHaveSingleItem().Body.ShouldContain("Après 6 min de travail.");
	}

	[Fact]
	public async Task The_notification_can_be_switched_off()
	{
		var stored = _harness.SettingsRepository.Stored!;
		var events = stored.Notifications.Events;
		_harness.SettingsRepository.Stored = stored with { Notifications = stored.Notifications with { Events = events with { Claude = events.Claude with { SessionFinished = false } } } };
		await RunFor(6);

		await Upload(Session(AiSessionStatus.Idle));

		_harness.Sender.Sent.ShouldBeEmpty();
	}

	[Fact]
	public async Task A_missing_session_is_closed_and_keeps_what_was_known()
	{
		await Upload(Session(AiSessionStatus.Idle));
		NextMinute();

		await Upload();

		var session = (await _service.Get(Token)).Sessions.ShouldHaveSingleItem();
		session.Status.ShouldBe(AiSessionStatus.Closed);
		session.StatusSince.ShouldBe(_harness.Time.GetUtcNow());
		session.Name.ShouldBe("Home server");
		session.Tokens.ShouldBe(new(1_000_000, 0, 0, 100_000));
		session.CostUsd!.Value.ShouldBe(7.5, 1e-9);
	}

	[Fact]
	public async Task The_sessions_of_another_workstation_stay_open()
	{
		await Upload(Session(AiSessionStatus.Idle));

		(await _service.Upload(new("pc-2", "Laptop", []), Token)).IsSuccess.ShouldBeTrue();

		_sessions.Stored.Values.ShouldHaveSingleItem().Status.ShouldBe(AiSessionStatus.Idle);
	}

	[Fact]
	public async Task Only_the_sessions_of_the_listed_providers_are_closed()
	{
		await Upload(Session(AiSessionStatus.Idle), Local(AiSessionStatus.Idle));

		(await _service.Upload(new("pc-1", "PC bureau", [], [Provider.Local]), Token)).IsSuccess.ShouldBeTrue();

		_sessions.Stored.Values.ToDictionary(session => session.Provider, session => session.Status)
			.ShouldBe(new Dictionary<Provider, AiSessionStatus> { [Provider.Claude] = AiSessionStatus.Idle, [Provider.Local] = AiSessionStatus.Closed });
	}

	[Fact]
	public async Task A_local_model_has_its_price_and_its_own_notification()
	{
		for (var minute = 0; minute < 3; minute++)
		{
			await Upload(Local(AiSessionStatus.Busy));
			NextMinute();
		}

		await Upload(Local(AiSessionStatus.Idle));

		_sessions.Stored.Values.ShouldHaveSingleItem().CostUsd!.Value.ShouldBe(0.000122, 1e-12);
		_harness.Sender.Sent.ShouldHaveSingleItem().Title.ShouldBe("Modèle local : l'IA a terminé");

		var stored = _harness.SettingsRepository.Stored!;
		_harness.SettingsRepository.Stored = stored with { Notifications = stored.Notifications with { Events = stored.Notifications.Events with { Local = NotificationEvents.Default with { SessionFinished = false } } } };
		await Upload(Local(AiSessionStatus.Busy));
		for (var minute = 0; minute < 3; minute++)
		{
			NextMinute();
			await Upload(Local(AiSessionStatus.Busy));
		}

		await Upload(Local(AiSessionStatus.Idle));
		_harness.Sender.Sent.Count.ShouldBe(1);
	}

	[Fact]
	public async Task A_closed_session_sent_later_keeps_its_title_and_its_opening()
	{
		await Upload(Session(AiSessionStatus.Idle));

		await Upload(Session(AiSessionStatus.Closed) with { Name = null, OpenedAt = null });

		var session = _sessions.Stored.Values.ShouldHaveSingleItem();
		session.Name.ShouldBe("Home server");
		session.OpenedAt.ShouldBe(TestHarness.Start.AddHours(-1));
	}

	[Fact]
	public async Task Invalid_sessions_are_refused_and_nothing_is_stored()
	{
		var valid = Session(AiSessionStatus.Idle);

		foreach (var sessions in new AiSessionUploadItem[][]
		         {
			         [valid with { Id = " " }],
			         [valid, valid],
			         [valid with { Name = new('x', AiSessionUpload.MaxNameLength + 1) }],
			         [valid with { WaitingFor = new('x', AiSessionUpload.MaxWaitingForLength + 1) }],
			         [valid with { Models = [new("claude-opus-5", new(-1, 0, 0, 0))] }],
			         Enumerable.Range(0, AiSessionUpload.MaxSessions + 1).Select(index => valid with { Id = $"s{index}" }).ToArray()
		         })
			(await _service.Upload(new("pc-1", "PC", sessions), Token)).IsFailure.ShouldBeTrue();

		_sessions.Stored.ShouldBeEmpty();
	}

	/// <summary>One upload per minute, as the collector does.</summary>
	private async Task RunFor(int minutes)
	{
		for (var minute = 0; minute < minutes; minute++)
		{
			await Upload(Session(AiSessionStatus.Busy));
			NextMinute();
		}
	}

	private void NextMinute()
	{
		_harness.Time.Advance(TimeSpan.FromMinutes(1));
	}

	private async Task Upload(params AiSessionUploadItem[] sessions)
	{
		(await _service.Upload(new("pc-1", "PC bureau", sessions), Token)).IsSuccess.ShouldBeTrue();
	}

	private static AiSessionUploadItem Session(AiSessionStatus status)
	{
		return new(Provider.Claude, "s1", "Home server", status, null, TestHarness.Start.AddHours(-1), TestHarness.Start, [new("claude-opus-5", new(1_000_000, 0, 0, 100_000))]);
	}

	private static AiSessionUploadItem Local(AiSessionStatus status)
	{
		return new(Provider.Local, "ollama-1", "gemma4:12b", status, null, TestHarness.Start.AddHours(-1), TestHarness.Start, [new("gemma4:12b", new(1_000, 200, 0, 300))]);
	}
}

internal sealed class InMemorySessions : IAiSessionRepository
{
	public Dictionary<(string, Provider, string), AiSession> Stored { get; } = [];

	public Task Save(IReadOnlyList<AiSession> sessions, CancellationToken cancellationToken)
	{
		foreach (var session in sessions) Stored[(session.MachineId, session.Provider, session.Id)] = session;
		return Task.CompletedTask;
	}

	public Task<IReadOnlyList<AiSession>> Get(string? machineId, CancellationToken cancellationToken)
	{
		return Task.FromResult<IReadOnlyList<AiSession>>(Stored.Values.Where(session => machineId is null || session.MachineId == machineId).ToList());
	}
}
