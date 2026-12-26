using System.Text.Json;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using LlmUsageMonitor.Adapters.Gemini;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.Adapters.Tests;

public sealed class GeminiUsageParserTests
{
	[Fact]
	public void The_captured_response_gives_the_weekly_limit()
	{
		var window = GeminiUsageParser.Parse(Fixtures.Load("gemini-usage.json")).ShouldHaveSingleItem();

		window.ShouldBe(new("gemini-weekly", 7, new DateTimeOffset(2027, 1, 2, 23, 23, 33, TimeSpan.Zero), 10_080));
	}

	[Fact]
	public void An_unused_limit_has_no_reset_time_as_the_one_given_moves_at_each_reading()
	{
		var window = Parse("""{ "id": "gemini-weekly", "window": "weekly", "remaining_fraction": 1, "reset_time": "2027-01-02T23:23:33Z" }""").ShouldHaveSingleItem();

		window.UsedPercent.ShouldBe(0);
		window.ResetsAt.ShouldBeNull();
	}

	[Fact]
	public void An_unknown_limit_is_kept_without_duration()
	{
		var windows = Parse("""{ "id": "a", "window": "weekly", "remaining_fraction": 0 }, { "id": "b", "window": "other", "remaining_fraction": 0.5 }""");

		windows.Select(window => (window.Id, window.UsedPercent, window.WindowDurationMinutes)).ShouldBe([("a", 100, 10_080), ("b", 50, null)]);
	}

	[Theory]
	[InlineData("""{ "status": "SUCCESS" }""", ProviderErrorCode.InvalidResponse)]
	[InlineData("[]", ProviderErrorCode.InvalidResponse)]
	[InlineData("""{ "command": { "data": { "groups": [] } } }""", ProviderErrorCode.NoUsageData)]
	[InlineData("""{ "command": { "data": { "groups": [{ "buckets": [{ "remaining_fraction": 1 }] }] } } }""", ProviderErrorCode.InvalidResponse)]
	[InlineData("""{ "command": { "data": { "groups": [{ "buckets": [{ "id": "gemini-weekly" }] }] } } }""", ProviderErrorCode.InvalidResponse)]
	public void An_unexpected_document_is_an_error_and_never_a_zero(string json, ProviderErrorCode expected)
	{
		using var document = JsonDocument.Parse(json);

		Should.Throw<ProviderException>(() => GeminiUsageParser.Parse(document.RootElement)).Code.ShouldBe(expected);
	}

	private static IReadOnlyList<UsageWindow> Parse(string buckets)
	{
		using var document = JsonDocument.Parse($$"""{ "command": { "data": { "groups": [{ "buckets": [{{buckets}}] }] } } }""");
		return GeminiUsageParser.Parse(document.RootElement);
	}
}

public sealed class GeminiUsageReaderTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_usage_is_read_without_any_prompt()
	{
		using var cli = new FakeCli(FakeCli.Scenario(new() { ["usage"] = FakeCli.Command(Fixtures.Load("gemini-usage.json").GetRawText()) }));

		var usage = (await Reader(cli).ReadAccount(Token)).ShouldSucceed();

		usage.Windows.ShouldHaveSingleItem().UsedPercent.ShouldBe(7);
		cli.Invocations.ShouldBe(["usage --json"]);
	}

	[Theory]
	[InlineData("Error: Please sign in to view account usage. Launch the CLI without arguments to sign in.", ProviderErrorCode.AuthExpired)]
	[InlineData("Error: unknown option --json", ProviderErrorCode.CliUnsupportedOption)]
	[InlineData("Error: something else", ProviderErrorCode.CliExited)]
	public async Task A_failed_command_maps_to_a_provider_error(string stderr, ProviderErrorCode expected)
	{
		using var cli = new FakeCli(FakeCli.Scenario(new() { ["usage"] = FakeCli.Command(stderr: stderr, exitCode: 1) }));

		(await Reader(cli).ReadAccount(Token)).ShouldFail().ShouldBeOfType<ProviderError>().ProviderCode.ShouldBe(expected);
	}

	[Fact]
	public async Task An_output_that_is_not_json_is_rejected()
	{
		using var cli = new FakeCli(FakeCli.Scenario(new() { ["usage"] = FakeCli.Command("Gemini Models 100%") }));

		(await Reader(cli).ReadAccount(Token)).ShouldFail().ShouldBeOfType<ProviderError>().ProviderCode.ShouldBe(ProviderErrorCode.InvalidResponse);
	}

	private static IUsageReader Reader(FakeCli cli)
	{
		var configuration = new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["Gemini:Executable"] = FakeCli.Executable, ["Gemini:WorkingDirectory"] = cli.Directory }).Build();
		var services = new ServiceCollection();
		services.AddLogging();
		new GeminiAdapterModule().Load(services, configuration);
		var reader = services.BuildServiceProvider().GetServices<IUsageReader>().ShouldHaveSingleItem();
		reader.Provider.ShouldBe(Provider.Gemini);
		return reader;
	}
}
