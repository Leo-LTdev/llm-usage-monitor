using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

public sealed class AiSessionEndpointTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
	private static readonly object Upload = new
	{
		machineId = "pc-sessions",
		machineName = "Laptop",
		sessions = new[]
		{
			new
			{
				provider = "claude", id = "s1", name = "Home server", status = "waiting", waitingFor = "permission prompt", openedAt = "2026-12-27T10:00:00.000Z",
				models = new[] { new { model = "claude-opus-5", tokens = new { input = 10, cacheRead = 0, cacheWrite = 0, output = 5 } } }
			}
		}
	};

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task Another_account_neither_reads_nor_sends_sessions()
	{
		using var client = factory.CreateClientFor(ApiFactory.OtherLogin);

		(await client.GetAsync("/api/sessions", Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await client.PostAsJsonAsync("/api/sessions", Upload, Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task An_uploaded_session_is_read_back()
	{
		using var client = factory.CreateAdminClient();

		var uploaded = await client.PostAsJsonAsync("/api/sessions", Upload, Token);
		var report = await client.GetFromJsonAsync<JsonElement>("/api/sessions", Token);

		uploaded.IsSuccessStatusCode.ShouldBeTrue(await uploaded.Content.ReadAsStringAsync(Token));
		var session = report.GetProperty("sessions").EnumerateArray().Single(found => found.GetProperty("machineId").GetString() == "pc-sessions");
		session.GetProperty("status").GetString().ShouldBe("waiting");
		session.GetProperty("waitingFor").GetString().ShouldBe("permission prompt");
		session.GetProperty("tokens").GetProperty("output").GetInt64().ShouldBe(5);
	}

	[Fact]
	public async Task A_local_model_is_followed_apart_from_the_other_sessions()
	{
		using var client = factory.CreateAdminClient();
		var local = new
		{
			machineId = "pc-local", machineName = "Tower", providers = new[] { "local" },
			sessions = new[]
			{
				new { provider = "local", id = "ollama-1", name = "gemma4:12b", status = "busy", models = new[] { new { model = "gemma4:12b", tokens = new { input = 10, cacheRead = 0, cacheWrite = 0, output = 5 } } } }
			}
		};

		var uploaded = await client.PostAsJsonAsync("/api/sessions", local, Token);
		var report = await client.GetFromJsonAsync<JsonElement>("/api/sessions", Token);

		uploaded.IsSuccessStatusCode.ShouldBeTrue(await uploaded.Content.ReadAsStringAsync(Token));
		var session = report.GetProperty("sessions").EnumerateArray().Single(found => found.GetProperty("machineId").GetString() == "pc-local");
		session.GetProperty("provider").GetString().ShouldBe("local");
		session.GetProperty("costUsd").GetDouble().ShouldBe(0.00000225, 1e-12);
	}

	[Fact]
	public async Task An_unknown_status_is_refused()
	{
		using var client = factory.CreateAdminClient();

		var response = await client.PostAsJsonAsync("/api/sessions",
			new { machineId = "pc-bad", machineName = "Bad", sessions = new[] { new { provider = "claude", id = "s1", status = "dancing", models = Array.Empty<object>() } } }, Token);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
