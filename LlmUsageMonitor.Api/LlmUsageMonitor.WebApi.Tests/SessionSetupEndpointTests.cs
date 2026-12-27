using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LlmUsageMonitor.Abstractions.Data;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

public sealed class SessionSetupEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	/// <summary>Gemini and Codex are not installed on this workstation.</summary>
	private static object Setup(string guide = "# Rules", string? model = "claude-opus-5-6", string? effort = "high")
	{
		return new { guide, claude = new { model, effort }, copilot = new { model = (string?)null, effort = (string?)null } };
	}

	private static async Task<JsonElement> Report(HttpClient client, string machine, object setup, object? answered = null)
	{
		var response = await client.PostAsJsonAsync("/api/session-setups", new { machineId = machine, machineName = " Laptop ", setup, answered }, Token);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
		return await response.Content.ReadFromJsonAsync<JsonElement>(Token);
	}

	private static Task<HttpResponseMessage> Propose(HttpClient client, string machine, object setup)
	{
		return client.PutAsJsonAsync($"/api/session-setups/{machine}", setup, Token);
	}

	private static bool IsPending(JsonElement workstation)
	{
		return workstation.GetProperty("proposed").ValueKind != JsonValueKind.Null;
	}

	[Fact]
	public async Task Another_account_neither_reads_nor_sends_nor_proposes()
	{
		using var client = factory.CreateClientFor(ApiFactory.OtherLogin);

		(await client.GetAsync("/api/session-setups", Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PostAsJsonAsync("/api/session-setups", new { machineId = "pc", machineName = "PC", setup = Setup() }, Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await Propose(client, "pc", Setup())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task A_proposal_waits_for_the_answer_of_the_workstation()
	{
		using var client = factory.CreateAdminClient();
		var first = await Report(client, "pc-answer", Setup());
		first.GetProperty("machineName").GetString().ShouldBe("Laptop");
		first.GetProperty("current").GetProperty("codex").ValueKind.ShouldBe(JsonValueKind.Null);

		(await Propose(client, "pc-answer", Setup("# New rules\n"))).StatusCode.ShouldBe(HttpStatusCode.OK);
		var waiting = await Report(client, "pc-answer", Setup());
		waiting.GetProperty("proposed").GetProperty("guide").GetString().ShouldBe("# New rules");
		waiting.GetProperty("current").GetProperty("guide").GetString().ShouldBe("# Rules");

		IsPending(await Report(client, "pc-answer", Setup(), Setup("# Older proposal"))).ShouldBeTrue();
		IsPending(await Report(client, "pc-answer", Setup(), Setup("# New rules"))).ShouldBeFalse();
	}

	[Fact]
	public async Task A_proposal_already_in_use_does_not_wait()
	{
		using var client = factory.CreateAdminClient();
		var before = await Report(client, "pc-same", Setup());
		(await Propose(client, "pc-same", Setup(effort: "low"))).StatusCode.ShouldBe(HttpStatusCode.OK);

		var applied = await Report(client, "pc-same", Setup(effort: "low"));
		var again = await Report(client, "pc-same", Setup(effort: "low"));
		var same = await (await Propose(client, "pc-same", Setup(effort: "low"))).Content.ReadFromJsonAsync<JsonElement>(Token);

		IsPending(applied).ShouldBeFalse();
		IsPending(same).ShouldBeFalse();
		applied.GetProperty("updatedAt").GetDateTimeOffset().ShouldBeGreaterThan(before.GetProperty("updatedAt").GetDateTimeOffset());
		again.GetProperty("updatedAt").GetDateTimeOffset().ShouldBe(applied.GetProperty("updatedAt").GetDateTimeOffset());
	}

	[Fact]
	public async Task An_unknown_workstation_gets_no_proposal()
	{
		using var client = factory.CreateAdminClient();

		(await Propose(client, "pc-unknown", Setup())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Theory]
	[InlineData("{\"guide\":\"hidden \\u202E text\"}", "guide")]
	[InlineData("{\"guide\":\"escape \\u001b[2K\"}", "guide")]
	[InlineData("{\"guide\":\"\",\"claude\":{\"model\":\"a\\\"b\"}}", "claude.model")]
	[InlineData("{\"guide\":\"\",\"claude\":{\"model\":\"opus\",\"effort\":\"high\"}}", "claude.model")]
	[InlineData("{\"guide\":\"\",\"claude\":{\"model\":\"claude-opus-5-6\",\"effort\":\"max\"}}", "claude.effort")]
	[InlineData("{\"guide\":\"\",\"gemini\":{\"model\":null,\"effort\":\"low\"}}", "gemini.effort")]
	public async Task A_proposal_the_assistants_or_the_user_could_not_read_is_refused(string body, string field)
	{
		using var client = factory.CreateAdminClient();
		await Report(client, "pc-refused", Setup());

		var response = await client.PutAsync("/api/session-setups/pc-refused", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Token);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("errors").EnumerateObject().Select(error => error.Name).ShouldBe([field]);
	}

	[Fact]
	public async Task A_guide_too_long_is_refused()
	{
		using var client = factory.CreateAdminClient();
		var guide = new string('a', SessionSetup.MaxGuideLength + 1);

		(await client.PostAsJsonAsync("/api/session-setups", new { machineId = "pc-long", machineName = "PC", setup = Setup(guide) }, Token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
