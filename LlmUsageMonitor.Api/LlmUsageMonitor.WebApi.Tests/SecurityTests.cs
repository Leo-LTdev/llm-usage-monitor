using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

public sealed class SecurityHeadersTests(ProductionApiFactory factory) : IClassFixture<ProductionApiFactory>
{
	[Theory]
	[InlineData("/")]
	[InlineData(ApiFactory.AssetPath)]
	[InlineData("/conf.js")]
	[InlineData("/api/dashboard")]
	[InlineData("/hangfire")]
	public async Task In_production_every_response_is_protected_against_framing_sniffing_and_downgrade(string path)
	{
		using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("https://monitor.test"), AllowAutoRedirect = false });

		var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

		Header(response, "Content-Security-Policy").ShouldContain("frame-ancestors 'none'");
		Header(response, "X-Frame-Options").ShouldBe("DENY");
		Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
		Header(response, "Referrer-Policy").ShouldBe("same-origin");
		Header(response, "Strict-Transport-Security").ShouldBe("max-age=31536000");
	}

	/// <summary>The probes of the host reach the application over http, without Tailscale Serve.</summary>
	[Fact]
	public async Task Over_http_no_strict_transport_security_is_sent()
	{
		using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("http://monitor.test") });

		var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

		Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
		Header(response, "Strict-Transport-Security").ShouldBeEmpty();
	}

	/// <summary>The exception handler clears the response, headers included, before it writes the problem.</summary>
	[Fact]
	public async Task In_production_an_unhandled_error_keeps_the_security_headers()
	{
		using var client = factory.CreateAdminClient();

		var response = await client.GetAsync("/api/tests/failure", TestContext.Current.CancellationToken);

		response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
		Header(response, "Content-Security-Policy").ShouldContain("frame-ancestors 'none'");
		Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
	}

	private static string Header(HttpResponseMessage response, string name)
	{
		return response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : "";
	}
}
