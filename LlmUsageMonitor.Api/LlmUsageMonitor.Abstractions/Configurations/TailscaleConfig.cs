namespace LlmUsageMonitor.Abstractions.Configurations;

/// <summary>
///     The access through <c>tailscale serve</c>, which names the Tailscale account behind each request.
/// </summary>
public sealed class TailscaleConfig
{
	/// <summary>
	///     The configuration section name.
	/// </summary>
	public const string Section = "Tailscale";

	/// <summary>
	///     The login of the only Tailscale account allowed in, e.g. <c>alice@example.com</c>.
	/// </summary>
	public required string Login { get; init; }
}
