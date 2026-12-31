using System.Text.Json;
using System.Text.Json.Serialization;
using Elyspio.Utils.Telemetry;
using Hangfire;
using LlmUsageMonitor.Abstractions.Helpers;
using LlmUsageMonitor.Adapters.Claude;
using LlmUsageMonitor.Adapters.Codex;
using LlmUsageMonitor.Adapters.Copilot;
using LlmUsageMonitor.Adapters.Gemini;
using LlmUsageMonitor.Adapters.Hangfire;
using LlmUsageMonitor.Adapters.LiteLlm;
using LlmUsageMonitor.Adapters.Ntfy;
using LlmUsageMonitor.Adapters.Sqlite;
using LlmUsageMonitor.Authorization;
using LlmUsageMonitor.Core;
using LlmUsageMonitor.Hosting;
using LlmUsageMonitor.OpenApi;
using Microsoft.AspNetCore.Mvc;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
builder.AddProductionHosting();

// Serilog on the console (levels from the "Serilog" section; no timestamp: journald and the Aspire dashboard date each
// line). Traces, metrics and logs go over OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set (Aspire, appsettings on the server).
builder.AddElyspioTelemetry(options => options.Tracing = tracing => tracing.AddHangfireInstrumentation());

builder.AddModule<CoreModule>();
builder.AddModule<SqliteAdapterModule>();
builder.AddModule<ClaudeAdapterModule>();
builder.AddModule<CodexAdapterModule>();
builder.AddModule<CopilotAdapterModule>();
builder.AddModule<GeminiAdapterModule>();
builder.AddModule<NtfyAdapterModule>();
builder.AddModule<LiteLlmAdapterModule>();
builder.AddModule<HangfireAdapterModule>();

// Enums travel as camelCase strings, both in responses and in the OpenAPI document.
var enumConverter = new JsonStringEnumConverter(JsonNamingPolicy.CamelCase);
builder.Services.AddControllers(options =>
	{
		options.Filters.Add(new ProducesAttribute("application/json"));
	})
	.AddJsonOptions(options =>
	{
		options.JsonSerializerOptions.Converters.Add(enumConverter);
		options.JsonSerializerOptions.NumberHandling = JsonNumberHandling.Strict;
	});
// Strict numbers: otherwise the OpenAPI document types every number as "integer | string".
builder.Services.ConfigureHttpJsonOptions(options =>
{
	options.SerializerOptions.Converters.Add(enumConverter);
	options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(options =>
{
	options.AddSchemaTransformer<CamelCaseEnumParameterTransformer>();
});

builder.Services.AddAuthentication(TailscaleAuthenticationHandler.SchemeName)
	.AddTailscale();

// Every endpoint requires the admin account unless it opts out: the anonymous ones are listed with AllowAnonymous.
builder.Services.AddAuthorizationBuilder()
	.AddAdminPolicy()
	.SetFallbackPolicy(AdminPolicy.Policy);

var app = builder.Build();

app.UsePublicPath();
app.UseLocalProxyOnly();
app.UseForwardedHeaders();
app.UseSecurityHeaders();
app.UseSameSiteWrites();
// Unhandled errors become a 500 ProblemDetails; the business errors are Result values mapped by the controllers (ToActionResult).
app.UseExceptionHandler();
app.UseLightResponses();

// index.html is served by ProductionHosting.MapSpa, for "/" and the client routes.
// Static files are served before the authorization: the published SPA and its assets are public.
app.UseEmbeddedSpa();
app.UseStaticFiles(ProductionHosting.StaticFiles);

// Swagger UI and the OpenAPI document outside production only: the document is committed with the front, and every call
// made from Swagger UI still requires the admin account. Before the routing, so the fallback policy never applies to the UI.
var exposeOpenApi = !app.Environment.IsProduction();
if (exposeOpenApi)
{
	app.UseSwaggerUI(options =>
	{
		options.SwaggerEndpoint("/openapi/v1.json", "LLM Usage Monitor");
	});
}

// Explicit, and after the static files: routing is otherwise inserted at the top of the pipeline, the SPA fallback matches
// every asset path, and the static file middleware steps aside for the endpoint already selected.
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

if (exposeOpenApi)
{
	app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();

// Probes for the supervision (Uptime Kuma) and the AppHost: anonymous, the body is the status alone.
app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains(HealthCheckTags.Ready) }).AllowAnonymous();

// Mapped wherever Hangfire is configured (not in the build-time OpenAPI generation, nor in most integration tests).
if (app.Services.GetService<IGlobalConfiguration>() is { })
{
	app.MapHangfireDashboard("/hangfire", new() { Authorization = [], DashboardTitle = "LLM Usage Monitor · jobs", AppPath = $"{app.PublicPath()}/" })
		.RequireAuthorization(AdminPolicy.Name);
}

app.MapSpa();

app.Run();

public partial class Program;