using LlmUsageMonitor.Abstractions.Data;

namespace LlmUsageMonitor.Abstractions.Configurations;

/// <summary>
///     Infrastructure settings of the application (configuration files only).
/// </summary>
public sealed class AppConfig
{
	public const string Section = "App";

	/// <summary>
	///     The public address of the dashboard, opened by a click on a notification. The application also answers under its path,
	///     e.g. <c>https://machine.tailnet.ts.net/llm-monitor-usage</c>.
	/// </summary>
	public string PublicUrl { get; init; } = "https://localhost:3000";

	/// <summary>
	///     The default of the automatic trigger when the settings are created. Disabled in development so a local run never
	///     prompts the real accounts on its own.
	/// </summary>
	public bool AutoTriggerEnabledByDefault { get; init; } = true;

	/// <summary>
	///     The providers without a subscription, e.g. <c>["Copilot"]</c>: neither read, shown on the dashboard nor counted in the
	///     readiness.
	/// </summary>
	public Provider[] DisabledProviders { get; init; } = [];

	/// <summary>How long the readings, resets and triggers are kept; two years by default, never less than 30 days.</summary>
	public int HistoryRetentionDays { get; init; } = 730;

	/// <summary>Every provider with a subscription, but the disabled ones.</summary>
	public IEnumerable<Provider> Providers => Enum.GetValues<Provider>().Except([Provider.Local, .. DisabledProviders]);
}
