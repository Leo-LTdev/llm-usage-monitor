using System.Net;
using Hangfire;
using Hangfire.InMemory;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Shouldly;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

/// <summary>
///     The API with Hangfire configured on an in-memory storage, without any job server: the dashboard is mapped, nothing runs.
/// </summary>
public sealed class HangfireDashboardApiFactory : ApiFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			services.AddHangfire(configuration => configuration.UseStorage(new InMemoryStorage()));
		});
	}
}

[Collection(HangfireCollection.Name)]
public sealed class HangfireDashboardTests(HangfireDashboardApiFactory factory) : IClassFixture<HangfireDashboardApiFactory>
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_dashboard_is_closed_without_the_admin_account()
	{
		using var anonymous = factory.CreateClient();
		using var other = factory.CreateClientFor(ApiFactory.OtherLogin);

		(await anonymous.GetAsync("/hangfire", Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await other.GetAsync("/hangfire", Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await other.PostAsync("/hangfire/recurring/trigger", Action(), Token)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task The_admin_sees_the_dashboard()
	{
		using var client = factory.CreateAdminClient();

		var response = await client.GetAsync("/hangfire", Token);

		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
	}

	[Theory]
	[InlineData("same-origin", true)]
	[InlineData("cross-site", false)]
	public async Task A_dashboard_action_is_only_accepted_from_the_dashboard(string site, bool accepted)
	{
		using var client = factory.CreateAdminClient();
		client.DefaultRequestHeaders.Add("Sec-Fetch-Site", site);

		var response = await client.PostAsync("/hangfire/recurring/trigger", Action(), Token);

		response.StatusCode.ShouldBe(accepted ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden);
	}

	private static FormUrlEncodedContent Action()
	{
		return new([new("jobs[]", "poll-claude")]);
	}
}
