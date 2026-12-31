using System.IO.Compression;
using System.Net;
using Hangfire;
using Hangfire.InMemory;
using LlmUsageMonitor.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

public sealed class HostingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
	[Fact]
	public async Task The_runtime_configuration_is_public_and_carries_the_version()
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync("/conf.js", TestContext.Current.CancellationToken);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");
		var script = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		script.ShouldContain("window.location.origin");
		script.ShouldContain("version: \"0.0.0-dev\"");
		response.Headers.CacheControl!.NoStore.ShouldBeTrue();
	}

	[Fact]
	public async Task Outside_production_no_content_security_policy_is_sent()
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

		response.Headers.Contains("Content-Security-Policy").ShouldBeFalse();
	}

	[Fact]
	public async Task A_published_asset_is_served_as_itself_and_not_as_the_single_page_shell()
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync(ApiFactory.AssetPath, TestContext.Current.CancellationToken);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");
		(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("marker");
	}

	[Fact]
	public async Task An_asset_is_kept_by_the_browser_and_the_shell_naming_it_is_not()
	{
		using var client = factory.CreateClient();

		(await client.GetAsync(ApiFactory.AssetPath, TestContext.Current.CancellationToken)).Headers.CacheControl!.ToString()
			.ShouldBe("public, max-age=31536000, immutable");
		(await client.GetAsync("/", TestContext.Current.CancellationToken)).Headers.CacheControl.ShouldBeNull();
	}

	[Theory]
	[InlineData(ApiFactory.AssetPath, true)]
	[InlineData("/api/dashboard", true)]
	[InlineData("/api/sessions", true)]
	[InlineData("/", false)]
	[InlineData("/api/settings/notifications", false)]
	[InlineData("/api/session-setups", false)]
	public async Task The_page_and_its_readings_are_compressed_but_never_the_settings(string path, bool compressed)
	{
		var token = TestContext.Current.CancellationToken;
		using var client = factory.CreateAdminClient();
		var plain = await client.GetAsync(path, token);
		using var request = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "Accept-Encoding", "gzip" }, { "X-Forwarded-Proto", "https" } } };

		var response = await client.SendAsync(request, token);

		plain.StatusCode.ShouldBe(HttpStatusCode.OK);
		plain.Content.Headers.ContentEncoding.ShouldBeEmpty();
		response.Content.Headers.ContentEncoding.ShouldBe(compressed ? ["gzip"] : []);
		await using var body = await response.Content.ReadAsStreamAsync(token);
		using var reader = new StreamReader(compressed ? new GZipStream(body, CompressionMode.Decompress) : body);
		(await reader.ReadToEndAsync(token)).ShouldBe(await plain.Content.ReadAsStringAsync(token));
	}

	[Theory]
	[InlineData("/")]
	[InlineData("/settings")]
	public async Task A_client_route_falls_back_to_the_single_page_shell(string path)
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
		(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(ApiFactory.IndexMarker);
	}

	[Fact]
	public async Task An_unknown_api_route_stays_a_404_instead_of_the_shell()
	{
		// Signed in: an anonymous request is turned away by the fallback policy before any route is looked up.
		using var client = factory.CreateAdminClient();

		var response = await client.GetAsync("/api/unknown", TestContext.Current.CancellationToken);

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}
}

/// <summary>The API published by Tailscale Serve under a path, which it keeps.</summary>
public sealed class PublicPathApiFactory : ApiFactory
{
	public const string PublicPath = "/llm-monitor-usage";

	protected override string IndexHtml => "<script src=\"./assets/index-test.js\"></script>";

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.UseSetting("App:PublicUrl", $"https://machine.test{PublicPath}");
		builder.ConfigureTestServices(services => services.AddHangfire(configuration => configuration.UseStorage(new InMemoryStorage())));
	}
}

[Collection(HangfireCollection.Name)]
public sealed class PublicPathTests(PublicPathApiFactory factory) : IClassFixture<PublicPathApiFactory>
{
	[Theory]
	[InlineData("/llm-monitor-usage", "/llm-monitor-usage/assets/")]
	[InlineData("/llm-monitor-usage/", "/llm-monitor-usage/assets/")]
	[InlineData("/llm-monitor-usage/history", "/llm-monitor-usage/assets/")]
	[InlineData("/", "/assets/")]
	[InlineData("/history", "/assets/")]
	public async Task The_shell_loads_its_assets_from_the_path_it_was_opened_with(string path, string assets)
	{
		using var client = factory.CreateClient();

		(await client.GetStringAsync(path, TestContext.Current.CancellationToken)).ShouldBe($"<script src=\"{assets}index-test.js\"></script>");
	}

	[Fact]
	public async Task Everything_answers_under_the_public_path_with_the_same_access_rules()
	{
		var token = TestContext.Current.CancellationToken;
		using var anonymous = factory.CreateClient();
		using var admin = factory.CreateAdminClient();

		(await anonymous.GetStringAsync(PublicPathApiFactory.PublicPath + ApiFactory.AssetPath, token)).ShouldContain("marker");
		(await anonymous.GetStringAsync("/llm-monitor-usage/conf.js", token)).ShouldContain("window.location.origin + \"/llm-monitor-usage\"");
		(await anonymous.GetStringAsync("/conf.js", token)).ShouldContain("window.location.origin + \"\"");
		(await anonymous.GetAsync("/llm-monitor-usage/api/dashboard", token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await admin.GetAsync("/llm-monitor-usage/api/dashboard", token)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await admin.GetAsync("/llm-monitor-usage/api/unknown", token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await anonymous.GetAsync("/llm-monitor-usage/hangfire", token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		var dashboard = await admin.GetStringAsync("/llm-monitor-usage/hangfire", token);
		dashboard.ShouldContain("href=\"/llm-monitor-usage/hangfire/jobs/");
		dashboard.ShouldContain("href=\"/llm-monitor-usage/\"");
	}
}

public sealed class EmbeddedSpaTests
{
	[Fact]
	public void A_release_build_serves_the_spa_embedded_in_the_executable()
	{
		var spa = ProductionHosting.EmbeddedSpa(typeof(EmbeddedSpaTests).Assembly).ShouldNotBeNull();

		spa.GetFileInfo("index.html").Exists.ShouldBeTrue();
		spa.GetFileInfo("assets/index-embedded.js").Exists.ShouldBeTrue();
	}

	[Fact]
	public void Another_build_has_no_embedded_spa()
	{
		ProductionHosting.EmbeddedSpa(typeof(ProductionHosting).Assembly).ShouldBeNull();
	}
}

public sealed class ProductionHostingTests(ProductionApiFactory factory) : IClassFixture<ProductionApiFactory>
{
	[Theory]
	[InlineData("/")]
	[InlineData("/settings")]
	[InlineData(ApiFactory.AssetPath)]
	[InlineData("/conf.js")]
	[InlineData("/api/dashboard")]
	public async Task In_production_every_response_carries_a_strict_content_security_policy(string path)
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

		var directives = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem().Split("; ");
		directives.ShouldContain("default-src 'self'");
		directives.ShouldContain("script-src 'self'");
		directives.ShouldContain("connect-src 'self'");
		directives.ShouldContain("object-src 'none'");
		directives.ShouldContain("frame-ancestors 'none'");
		directives.ShouldAllBe(directive => directive.StartsWith("style-src") || !directive.Contains("'unsafe-inline'"));
		directives.ShouldAllBe(directive => !directive.Contains("'unsafe-eval'"));
	}

	[Fact]
	public async Task The_hangfire_dashboard_keeps_its_inline_scripts_but_is_never_framed()
	{
		using var client = factory.CreateClient();

		var response = await client.GetAsync("/hangfire", TestContext.Current.CancellationToken);

		response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem().ShouldBe(ProductionHosting.DashboardContentSecurityPolicy);
	}
}
