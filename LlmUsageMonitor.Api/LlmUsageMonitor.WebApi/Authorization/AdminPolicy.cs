using LlmUsageMonitor.Abstractions.Configurations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Authorization;

/// <summary>
///     The policy of the whole application: the Tailscale account of <see cref="TailscaleConfig.Login" />, and no other.
/// </summary>
public static class AdminPolicy
{
	public const string Name = "Admin";

	/// <summary>Also the fallback policy of the endpoints without authorization data.</summary>
	public static AuthorizationPolicy Policy { get; } = new AuthorizationPolicyBuilder()
		.RequireAuthenticatedUser()
		.AddRequirements(new AdminLoginRequirement())
		.Build();

	public static AuthorizationBuilder AddAdminPolicy(this AuthorizationBuilder builder)
	{
		builder.Services.AddSingleton<IAuthorizationHandler, AdminLoginHandler>();
		return builder.AddPolicy(Name, Policy);
	}
}

public sealed class AdminLoginRequirement : IAuthorizationRequirement;

public sealed class AdminLoginHandler(IOptions<TailscaleConfig> tailscale) : AuthorizationHandler<AdminLoginRequirement>
{
	protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminLoginRequirement requirement)
	{
		if (string.Equals(context.User.Identity?.Name, tailscale.Value.Login, StringComparison.OrdinalIgnoreCase))
		{
			context.Succeed(requirement);
		}

		return Task.CompletedTask;
	}
}
