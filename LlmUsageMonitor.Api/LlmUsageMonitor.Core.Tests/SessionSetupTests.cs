using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Core.Services;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.Core.Tests;

public sealed class SessionSetupTests
{
	private const string Machine = "pc";

	private readonly TestHarness _harness = new();
	private readonly SessionSetupService _service;

	public SessionSetupTests()
	{
		_service = new(new InMemorySetups(), _harness.Notifications, _harness.Time);
	}

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task A_workstation_that_comes_back_to_a_waiting_change_is_notified_once()
	{
		await Report();
		await Propose("# New");
		_harness.Time.Advance(TimeSpan.FromHours(8));

		await Report();
		NextMinute();
		await Report();

		var message = _harness.Sender.Sent.ShouldHaveSingleItem();
		message.Title.ShouldBe("Prompt ou réglage à valider");
		message.Body.ShouldContain("llm-usage review");
		$"{message.Title}{message.Body}".ShouldNotContain("Laptop");
	}

	[Fact]
	public async Task The_reminder_comes_back_at_each_return_until_the_answer()
	{
		await Report();
		await Propose("# New");
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await Report();
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await Report();
		_harness.Sender.Sent.Count.ShouldBe(2);

		await Report("# New");
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await Report("# New");

		_harness.Sender.Sent.Count.ShouldBe(2);
	}

	[Fact]
	public async Task A_return_without_a_change_or_a_change_made_while_it_is_open_is_silent()
	{
		await Report();
		_harness.Time.Advance(TimeSpan.FromHours(8));
		await Report();

		await Propose("# New");
		NextMinute();
		await Report();

		_harness.Sender.Sent.ShouldBeEmpty();
	}

	[Fact]
	public async Task A_notification_that_failed_is_sent_by_the_next_report()
	{
		await Report();
		await Propose("# New");
		_harness.Time.Advance(TimeSpan.FromHours(8));
		_harness.Sender.Failure = new HttpRequestException("ntfy is down");
		await Report();

		_harness.Sender.Failure = null;
		NextMinute();
		await Report();
		NextMinute();
		await Report();

		_harness.Sender.Sent.ShouldHaveSingleItem();
	}

	private async Task Report(string guide = "# Rules")
	{
		(await _service.Upload(new(Machine, "Laptop", Setup(guide)), Token)).TryGet(out _, out _).ShouldBeTrue();
	}

	private async Task Propose(string guide)
	{
		(await _service.Propose(Machine, Setup(guide), Token)).TryGet(out _, out _).ShouldBeTrue();
	}

	private void NextMinute()
	{
		_harness.Time.Advance(TimeSpan.FromMinutes(1));
	}

	private static SessionSetup Setup(string guide)
	{
		return new(guide, new(null, null), null, null, null);
	}

	private sealed class InMemorySetups : ISessionSetupRepository
	{
		private WorkstationSetup? _stored;

		public Task Report(string machineId, string machineName, SessionSetup current, SessionSetup? answered, DateTimeOffset at, CancellationToken cancellationToken)
		{
			var proposed = _stored?.Proposed;
			_stored = new(machineId, machineName, current, at, proposed == current || proposed == answered ? null : proposed);
			return Task.CompletedTask;
		}

		public Task Propose(string machineId, SessionSetup proposed, CancellationToken cancellationToken)
		{
			_stored = _stored! with { Proposed = proposed };
			return Task.CompletedTask;
		}

		public Task<IReadOnlyList<WorkstationSetup>> GetAll(CancellationToken cancellationToken)
		{
			return Task.FromResult<IReadOnlyList<WorkstationSetup>>(_stored is null ? [] : [_stored]);
		}
	}
}
