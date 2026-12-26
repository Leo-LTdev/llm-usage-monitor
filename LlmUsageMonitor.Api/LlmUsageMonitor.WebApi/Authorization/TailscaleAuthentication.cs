using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Authorization;

/// <summary>
///     The identity of a request: the Tailscale account written by <c>tailscale serve</c>, which drops the same header when a
///     client sends it. Only a proxy of the same machine is trusted: see <see cref="UseLocalProxyOnly" />.
/// </summary>
public sealed class TailscaleAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
	: AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
	public const string SchemeName = "Tailscale";
	public const string LoginHeader = "Tailscale-User-Login";

	protected override Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		// Absent for a tagged device and for a public access (Funnel).
		if (Request.Headers[LoginHeader] is not [{ Length: > 0 } login])
		{
			return Task.FromResult(AuthenticateResult.NoResult());
		}

		var identity = new ClaimsIdentity([new(ClaimTypes.Name, login)], SchemeName);
		return Task.FromResult(AuthenticateResult.Success(new(new(identity), SchemeName)));
	}
}

public static class TailscaleAuthentication
{
	public static AuthenticationBuilder AddTailscale(this AuthenticationBuilder builder)
	{
		return builder.AddScheme<AuthenticationSchemeOptions, TailscaleAuthenticationHandler>(TailscaleAuthenticationHandler.SchemeName, null);
	}

	/// <summary>
	///     Refuses the connections from another machine: whoever reaches the port directly could write the identity header itself.
	///     Placed before the forwarded headers, which replace the address of the connection.
	/// </summary>
	public static void UseLocalProxyOnly(this WebApplication app)
	{
		app.Use((context, next) =>
		{
			if (context.Connection.RemoteIpAddress is { } address && !IPAddress.IsLoopback(address))
			{
				context.Response.StatusCode = StatusCodes.Status403Forbidden;
				return Task.CompletedTask;
			}

			return next(context);
		});
	}

	/// <summary>
	///     Refuses the writes sent by another site. The identity comes with every request of the browser, as a cookie would: a page
	///     open in another tab could otherwise use it. A request without either header comes from a program, not from a browser.
	/// </summary>
	public static void UseSameSiteWrites(this WebApplication app)
	{
		app.Use((context, next) =>
		{
			var request = context.Request;
			if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method) || IsSameSite(request))
			{
				return next(context);
			}

			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			return Task.CompletedTask;
		});
	}

	private static bool IsSameSite(HttpRequest request)
	{
		var site = request.Headers["Sec-Fetch-Site"].ToString();
		if (site.Length > 0)
		{
			return site is "same-origin" or "none";
		}

		var origin = request.Headers.Origin.ToString();
		return origin.Length == 0 || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Authority == request.Host.Value);
	}
}
