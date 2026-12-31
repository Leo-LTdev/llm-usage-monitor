using System.Reflection;
using System.Text.Json;
using LlmUsageMonitor.Abstractions.Configurations;
using Microsoft.AspNetCore.Builder.Extensions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Hosting;

/// <summary>
///     Hosting on the server: settings outside the deployed directory, Tailscale Serve in front, SPA served by the API.
/// </summary>
public static class ProductionHosting
{
	/// <summary>Environment variable naming the production settings file (outside the directory each deployment overwrites).</summary>
	public const string SettingsFileVariable = "LLM_USAGE_MONITOR_SETTINGS";

	private const string ApiPaths = "api/|health/|hangfire|swagger|openapi|conf\\.js";

	/// <summary>Directory of the embedded files holding the SPA, in a release build.</summary>
	private const string EmbeddedSpaDirectory = "wwwroot";

	/// <summary>The version of the build (<c>0.0.0-dev</c> outside a release), shown by the SPA.</summary>
	public static string Version { get; } =
		typeof(ProductionHosting).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0-dev";

	public static WebApplicationBuilder AddProductionHosting(this WebApplicationBuilder builder)
	{
		AddDefaultSettings(builder.Configuration, new ManifestEmbeddedFileProvider(typeof(ProductionHosting).Assembly));
		if (Environment.GetEnvironmentVariable(SettingsFileVariable) is { Length: > 0 } settingsFile)
		{
			AddSettingsFile(builder.Configuration, settingsFile);
		}

		// Tailscale Serve terminates TLS on this machine: the loopback addresses are the proxies known by default.
		builder.Services.Configure<ForwardedHeadersOptions>(options =>
			options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost);
		// Over HTTPS too: UseLightResponses only compresses answers holding no secret, whose size gives nothing away.
		builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

		return builder;
	}

	/// <summary>
	///     Adds the <c>appsettings.json</c> of <paramref name="files" /> below every other source: the executable carries its
	///     defaults, and an <c>appsettings</c> file on disk, the production settings file, an environment variable or a
	///     command-line argument overrides them.
	/// </summary>
	public static void AddDefaultSettings(IConfigurationBuilder configuration, IFileProvider files)
	{
		configuration.AddJsonFile(files, "appsettings.json", true, false);

		var sources = configuration.Sources;
		var defaults = sources[^1];
		sources.RemoveAt(sources.Count - 1);
		var firstJsonFile = 0;
		while (firstJsonFile < sources.Count && sources[firstJsonFile] is not JsonConfigurationSource)
			firstJsonFile++;

		sources.Insert(firstJsonFile == sources.Count ? 0 : firstJsonFile, defaults);
	}

	/// <summary>
	///     Adds the production settings file right after the <c>appsettings</c> files: it overrides them, while an environment
	///     variable (unprefixed, e.g. <c>Tailscale__Login</c>) or a command-line argument still overrides the file.
	/// </summary>
	public static void AddSettingsFile(IConfigurationBuilder configuration, string settingsFile)
	{
		configuration.AddJsonFile(settingsFile, false, true);

		var sources = configuration.Sources;
		var settings = sources[^1];
		sources.RemoveAt(sources.Count - 1);
		var lastJsonFile = -1;
		for (var index = 0; index < sources.Count; index++)
			if (sources[index] is JsonConfigurationSource)
			{
				lastJsonFile = index;
			}

		sources.Insert(lastJsonFile + 1, settings);
	}

	/// <summary>The path of <see cref="AppConfig.PublicUrl" /> without its final slash, empty at the root.</summary>
	public static string PublicPath(this WebApplication app)
	{
		var publicUrl = app.Services.GetRequiredService<IOptions<AppConfig>>().Value.PublicUrl;
		return Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) ? uri.AbsolutePath.TrimEnd('/') : "";
	}

	/// <summary>
	///     Serves the application under its <see cref="PublicPath" /> too, for a proxy that keeps this path.
	///     Without it, the addresses stay at the root: health checks, development. Placed first: everything after reads the path.
	/// </summary>
	public static void UsePublicPath(this WebApplication app)
	{
		if (app.PublicPath() is { Length: > 0 } path)
		{
			// Not UsePathBase: it also routes at once, and the static files step aside for an endpoint already selected.
			app.UseMiddleware<UsePathBaseMiddleware>(new PathString(path));
		}
	}

	/// <summary>
	///     In production, every response carries the security headers and the <see cref="ContentSecurityPolicy" />; the Hangfire
	///     dashboard (its own pages, with inline scripts) a policy reduced to <see cref="DashboardContentSecurityPolicy" />.
	///     Placed first, and written as the response starts: the exception handler clears the headers set before.
	/// </summary>
	public static void UseSecurityHeaders(this WebApplication app)
	{
		if (!app.Environment.IsProduction())
		{
			return;
		}

		app.Use((context, next) =>
		{
			var dashboard = context.Request.Path.StartsWithSegments("/hangfire");
			context.Response.OnStarting(() =>
			{
				var headers = context.Response.Headers;
				headers.ContentSecurityPolicy = dashboard ? DashboardContentSecurityPolicy : ContentSecurityPolicy;
				headers.XFrameOptions = "DENY";
				headers.XContentTypeOptions = "nosniff";
				headers["Referrer-Policy"] = "same-origin";
				headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=(), payment=(), usb=()";
				// The host alone: the other subdomains are not this application's to decide for.
				if (context.Request.IsHttps) headers.StrictTransportSecurity = "max-age=31536000";
				return Task.CompletedTask;
			});

			return next(context);
		});
	}

	/// <summary>No framing (its buttons delete and run jobs), no plugin, no other base; its inline scripts forbid more.</summary>
	public const string DashboardContentSecurityPolicy = "object-src 'none'; base-uri 'self'; frame-ancestors 'none'";

	/// <summary>
	///     The scripts come from the application only (index.html has no inline script, <c>/conf.js</c> is a file), and so
	///     do the API calls.
	/// </summary>
	public static readonly string ContentSecurityPolicy = string.Join("; ",
		"default-src 'self'",
		"script-src 'self'",
		// Inline styles, never scripts: Emotion (the styling engine of MUI) inserts its <style> elements at runtime, and MUI
		// sets style attributes. A nonce would need index.html rendered per request and the nonce given to Emotion.
		"style-src 'self' 'unsafe-inline'",
		// Vite inlines the small assets (fonts, images) as data: URLs.
		"img-src 'self' data:",
		"font-src 'self' data:",
		"connect-src 'self'",
		"object-src 'none'",
		"base-uri 'self'",
		"form-action 'self'",
		"frame-ancestors 'none'");

	/// <summary>
	///     The code of the page and the readings it asks for again and again. Nothing else: the settings hold the ntfy topic, the
	///     Hangfire dashboard its request tokens.
	/// </summary>
	private static readonly PathString[] Compressed = ["/assets", "/api/dashboard", "/api/sessions", "/api/token-usage", "/api/history"];

	/// <summary>Compresses the <see cref="Compressed" /> answers; any other is sent as is.</summary>
	public static void UseLightResponses(this WebApplication app)
	{
		app.UseWhen(context => Compressed.Any(path => context.Request.Path.StartsWithSegments(path)), branch => branch.UseResponseCompression());
	}

	/// <summary>The build names each asset after its content: a browser that has it never asks for it again.</summary>
	public static StaticFileOptions StaticFiles { get; } = new()
	{
		OnPrepareResponse = file =>
		{
			if (file.Context.Request.Path.StartsWithSegments("/assets")) file.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
		},
	};

	/// <summary>
	///     The SPA embedded in <paramref name="assembly" /> by a release build, or <c>null</c> when it has none.
	/// </summary>
	public static IFileProvider? EmbeddedSpa(Assembly assembly)
	{
		var files = new ManifestEmbeddedFileProvider(assembly);
		return files.GetFileInfo($"{EmbeddedSpaDirectory}/index.html").Exists ? new ManifestEmbeddedFileProvider(assembly, EmbeddedSpaDirectory) : null;
	}

	/// <summary>
	///     A release build serves the SPA embedded in the executable, whatever a <c>wwwroot</c> directory on disk holds; any
	///     other build serves <c>wwwroot</c>. Called before the static files middleware, which reads the provider.
	/// </summary>
	public static void UseEmbeddedSpa(this WebApplication app)
	{
		if (EmbeddedSpa(typeof(ProductionHosting).Assembly) is { } spa)
		{
			app.Environment.WebRootFileProvider = spa;
		}
	}

	/// <summary>
	///     Serves the built SPA (<see cref="UseEmbeddedSpa" />) when there is one, with the runtime <c>/conf.js</c> and a
	///     fallback to <c>index.html</c> for the client routes.
	/// </summary>
	public static void MapSpa(this WebApplication app)
	{
		// Public, like the SPA itself. Never cached: a configuration change applies on the next load.
		app.MapGet("/conf.js", (HttpContext context) =>
			{
				context.Response.Headers.CacheControl = "no-store";
				return Results.Text(RuntimeConfigScript(context.Request.PathBase), "text/javascript; charset=utf-8");
			})
			.AllowAnonymous()
			.ExcludeFromDescription();

		var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
		if (!index.Exists) return;

		using var reader = new StreamReader(index.CreateReadStream());
		var html = reader.ReadToEnd();
		// The build writes relative addresses, wrong for a client route or without the final slash: completed with the public path.
		foreach (var pattern in new[] { "/", $"{{*path:regex(^(?!{ApiPaths}).*$)}}" })
			app.MapMethods(pattern, [HttpMethods.Get, HttpMethods.Head],
					(HttpContext context) => Results.Text(html.Replace("=\"./", $"=\"{context.Request.PathBase}/"), "text/html; charset=utf-8"))
				.WithOrder(int.MaxValue)
				.AllowAnonymous()
				.ExcludeFromDescription();
	}

	/// <summary>
	///     The configuration read by the SPA before it starts; the origin comes from the browser, the path from the request.
	/// </summary>
	public static string RuntimeConfigScript(PathString pathBase)
	{
		var version = JsonSerializer.Serialize(Version);
		var path = JsonSerializer.Serialize(pathBase.ToString());
		return $$"""
		         window["llm-usage-monitor"] = {
		         	config: {
		         		version: {{version}},
		         		endpoints: { apiUrl: window.location.origin + {{path}} },
		         	},
		         };
		         """;
	}
}