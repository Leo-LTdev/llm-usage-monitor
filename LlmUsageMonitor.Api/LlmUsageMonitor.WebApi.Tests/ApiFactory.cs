using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using LlmUsageMonitor.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace LlmUsageMonitor.WebApi.Tests;

/// <summary>
///     Hosts the API on a real SQLite file, without Hangfire unless a derived factory enables it (jobs are recorded, never run). The
///     tests write the identity header themselves, in place of Tailscale Serve.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
	public const string AdminLogin = "admin@example.com";
	public const string OtherLogin = "other@example.com";

	public const string AssetPath = "/assets/index-test.js";
	public const string IndexMarker = "<!doctype html><html lang=\"fr\"><body>spa</body></html>";

	private readonly string _dataDirectory = Directory.CreateTempSubdirectory("llm-usage-monitor-data-").FullName;

	public RecordingScheduler Scheduler { get; } = new();

	public StubNotificationSender NotificationSender { get; } = new();

	public StubJobServerMonitor JobServer { get; } = new();

	/// <summary>The hosting environment: anything but Production exposes Swagger UI and the OpenAPI document.</summary>
	protected virtual string EnvironmentName => "Testing";

	/// <summary>The shell of the published SPA.</summary>
	protected virtual string IndexHtml => IndexMarker;

	/// <summary>Whether the real Hangfire storage and job server run; otherwise jobs are recorded by <see cref="Scheduler" />.</summary>
	protected virtual bool HangfireEnabled => false;

	/// <summary>Stands in for the published SPA: one index.html and one asset, as the front-end build produces them.</summary>
	private string WebRoot { get; } = Path.Combine(Path.GetTempPath(), $"llm-usage-monitor-webroot-{Guid.NewGuid():N}");

	public async ValueTask InitializeAsync()
	{
		Directory.CreateDirectory(Path.Combine(WebRoot, "assets"));
		await File.WriteAllTextAsync(Path.Combine(WebRoot, "index.html"), IndexHtml);
		await File.WriteAllTextAsync(Path.Combine(WebRoot, AssetPath.TrimStart('/')), "export const marker = 1;");
	}

	public override async ValueTask DisposeAsync()
	{
		await base.DisposeAsync();
		Directory.Delete(_dataDirectory, true);
		if (Directory.Exists(WebRoot))
		{
			Directory.Delete(WebRoot, true);
		}
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		builder.UseEnvironment(EnvironmentName);
		builder.UseWebRoot(WebRoot);
		builder.UseSetting("ConnectionStrings:Sqlite", $"Data Source={Path.Combine(_dataDirectory, "test.db")}");
		builder.UseSetting("Hangfire:Enabled", HangfireEnabled ? "true" : "false");
		builder.UseSetting("Tailscale:Login", AdminLogin);
		builder.ConfigureTestServices(services =>
		{
			if (!HangfireEnabled)
			{
				services.RemoveAll<IJobScheduler>();
				services.AddSingleton<IJobScheduler>(Scheduler);
				services.RemoveAll<IJobServerMonitor>();
				services.AddSingleton<IJobServerMonitor>(JobServer);
			}

			services.RemoveAll<INotificationSender>();
			services.AddSingleton<INotificationSender>(NotificationSender);
			// UnprotectedProbeController: an endpoint without authorization data, guarded by the fallback policy only.
			services.AddControllers().AddApplicationPart(typeof(ApiFactory).Assembly);
		});
	}

	/// <summary>A client reaching the API as <paramref name="login" /> through Tailscale Serve.</summary>
	public HttpClient CreateClientFor(string login)
	{
		var client = CreateClient();
		client.DefaultRequestHeaders.Add(TailscaleAuthenticationHandler.LoginHeader, login);
		return client;
	}

	public HttpClient CreateAdminClient()
	{
		return CreateClientFor(AdminLogin);
	}
}

/// <summary>Stands in for ntfy: records the messages, or fails with the configured exception.</summary>
public sealed class StubNotificationSender : INotificationSender
{
	public Exception? Failure { get; set; }

	public Task Send(NotificationMessage message, string serverUrl, string topic, string? token, CancellationToken cancellationToken)
	{
		return Failure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
	}
}

/// <summary>Stands in for the Hangfire heartbeats; a live server by default.</summary>
public sealed class StubJobServerMonitor : IJobServerMonitor
{
	public Func<DateTimeOffset?> LastHeartbeat { get; set; } = () => DateTimeOffset.UtcNow;

	public Task<DateTimeOffset?> GetLastHeartbeat(CancellationToken cancellationToken)
	{
		return Task.FromResult(LastHeartbeat());
	}
}

public sealed class RecordingScheduler : IJobScheduler
{
	private int _nextId;

	public List<string> EnqueuedTriggers { get; } = [];

	public void SetPollInterval(Provider provider, int minutes)
	{
	}

	public void EnqueuePoll(Provider provider)
	{
	}

	public string SchedulePostResetCheck(Provider provider, DateTimeOffset runAt)
	{
		return $"job-{Interlocked.Increment(ref _nextId)}";
	}

	public string ScheduleTriggerRetry(Provider provider, DateTimeOffset runAt)
	{
		return $"job-{Interlocked.Increment(ref _nextId)}";
	}

	public string ScheduleKeepAlive(DateTimeOffset runAt)
	{
		return $"job-{Interlocked.Increment(ref _nextId)}";
	}

	public void EnqueueTrigger(string runId)
	{
		lock (EnqueuedTriggers)
		{
			EnqueuedTriggers.Add(runId);
		}
	}

	public void SchedulePriceRefresh()
	{
	}

	public void ScheduleJobPurge()
	{
	}

	public void EnqueuePriceRefresh()
	{
	}

	public void Delete(string jobId)
	{
	}
}

/// <summary>Hosts the API as on the server (Production environment).</summary>
public sealed class ProductionApiFactory : ApiFactory
{
	protected override string EnvironmentName => "Production";
}

/// <summary>An endpoint added without any authorization attribute, as a new controller would be.</summary>
[ApiController]
[Route("api/tests/unprotected")]
public sealed class UnprotectedProbeController : ControllerBase
{
	[HttpGet]
	public string Get()
	{
		return "reached";
	}
}
