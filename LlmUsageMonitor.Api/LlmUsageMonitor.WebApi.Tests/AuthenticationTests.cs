using System.Net;
using LlmUsageMonitor.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

public sealed class AuthenticationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData(ApiFactory.AdminLogin, HttpStatusCode.OK)]
	[InlineData("Admin@Example.com", HttpStatusCode.OK)]
	[InlineData(ApiFactory.OtherLogin, HttpStatusCode.Forbidden)]
	[InlineData("admin@example.com.evil.test", HttpStatusCode.Forbidden)]
	[InlineData("", HttpStatusCode.Unauthorized)]
	public async Task Only_the_configured_account_is_let_in(string login, HttpStatusCode expected)
	{
		using var client = factory.CreateClientFor(login);

		(await client.GetAsync("/api/dashboard", Token)).StatusCode.ShouldBe(expected);
	}

	[Fact]
	public async Task A_request_without_identity_or_with_two_is_rejected()
	{
		using var anonymous = factory.CreateClient();
		using var ambiguous = factory.CreateClient();
		ambiguous.DefaultRequestHeaders.Add(TailscaleAuthenticationHandler.LoginHeader, [ApiFactory.OtherLogin, ApiFactory.AdminLogin]);

		(await anonymous.GetAsync("/api/dashboard", Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await ambiguous.GetAsync("/api/dashboard", Token)).IsSuccessStatusCode.ShouldBeFalse();
	}

	[Theory]
	[InlineData("127.0.0.1", StatusCodes.Status200OK)]
	[InlineData("::1", StatusCodes.Status200OK)]
	[InlineData("192.168.1.20", StatusCodes.Status403Forbidden)]
	[InlineData("100.64.0.2", StatusCodes.Status403Forbidden)]
	public async Task An_identity_written_by_another_machine_is_refused(string address, int expected)
	{
		var context = await factory.Server.SendAsync(request =>
		{
			request.Connection.RemoteIpAddress = IPAddress.Parse(address);
			request.Request.Method = "GET";
			request.Request.Path = "/api/dashboard";
			request.Request.Headers[TailscaleAuthenticationHandler.LoginHeader] = ApiFactory.AdminLogin;
			request.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
		}, Token);

		context.Response.StatusCode.ShouldBe(expected);
	}

	[Theory]
	[InlineData("same-origin", null, true)]
	[InlineData("none", null, true)]
	[InlineData("same-site", null, false)]
	[InlineData("cross-site", null, false)]
	[InlineData("cross-site", "http://localhost", false)]
	// A browser that sends no Sec-Fetch-Site still sends its origin.
	[InlineData(null, "http://localhost", true)]
	[InlineData(null, "https://evil.test", false)]
	[InlineData(null, "null", false)]
	// Neither: a program, such as the collector.
	[InlineData(null, null, true)]
	public async Task A_write_sent_by_another_site_is_refused(string? site, string? origin, bool accepted)
	{
		using var client = factory.CreateAdminClient();
		if (site is { }) client.DefaultRequestHeaders.Add("Sec-Fetch-Site", site);
		if (origin is { }) client.DefaultRequestHeaders.Add("Origin", origin);

		var write = await client.PostAsync("/api/providers/codex/trigger", null, Token);
		var read = await client.GetAsync("/api/dashboard", Token);

		(write.StatusCode != HttpStatusCode.Forbidden).ShouldBe(accepted);
		read.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	public async Task The_application_does_not_start_without_an_allowed_account()
	{
		await using var unconfigured = factory.WithWebHostBuilder(builder => builder.UseSetting("Tailscale:Login", " "));

		Should.Throw<OptionsValidationException>(() => unconfigured.CreateClient());
	}
}
