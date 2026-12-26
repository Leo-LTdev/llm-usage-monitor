using System.Text.Json;
using System.Text.RegularExpressions;
using Elyspio.Utils.Results;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Helpers;
using LlmUsageMonitor.Abstractions.Interfaces.Adapters;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LlmUsageMonitor.Adapters.Gemini;

/// <summary>
///     Reads the Gemini limits with <c>agy usage --json</c>: a documented command, without any model turn (checked on
///     Antigravity CLI 1.6.4).
/// </summary>
internal sealed partial class GeminiUsageReader(IOptions<GeminiOptions> options, ILogger<GeminiUsageReader> logger) : IUsageReader
{
	public Provider Provider => Provider.Gemini;

	public async Task<Result<IReadOnlyList<UsageWindow>, ProviderError>> Read(CancellationToken cancellationToken) =>
		(await ReadAccount(cancellationToken)).Map(usage => usage.Windows);

	public Task<Result<ProviderUsage, ProviderError>> ReadAccount(CancellationToken cancellationToken) => ProviderResult.Capture(() => ReadAccountOrThrow(cancellationToken));

	private async Task<ProviderUsage> ReadAccountOrThrow(CancellationToken cancellationToken)
	{
		var settings = options.Value;
		var directory = settings.ResolveWorkingDirectory();
		var result = await CliProcess.Run(settings.Executable, ["usage", "--json"], directory, TimeSpan.FromSeconds(settings.ReadTimeoutSeconds), logger, cancellationToken);
		if (result.ExitCode != 0)
		{
			var output = $"{result.StandardError}\n{result.StandardOutput}";
			if (SignedOutPattern().IsMatch(output))
			{
				throw new ProviderException(ProviderErrorCode.AuthExpired, $"The Antigravity CLI is no longer signed in. Run `{Provider.LoginCommand()}` on the service host.");
			}

			if (CliProcess.IsUnsupportedOption(output))
			{
				var version = await CliProcess.ReadVersion(settings.Executable, directory, logger, cancellationToken);
				throw new ProviderException(ProviderErrorCode.CliUnsupportedOption, $"The Antigravity CLI rejects `usage --json` (agy {version}: update GeminiUsageReader).");
			}

			throw new ProviderException(ProviderErrorCode.CliExited, $"agy usage exited with code {result.ExitCode}: {CliProcess.Truncate(output)}");
		}

		try
		{
			using var document = JsonDocument.Parse(result.StandardOutput);
			return new(GeminiUsageParser.Parse(document.RootElement), null);
		}
		catch (JsonException exception)
		{
			throw new ProviderException(ProviderErrorCode.InvalidResponse, "The Antigravity CLI returned an invalid usage document.", exception);
		}
	}

	[GeneratedRegex("sign in|signed in|authentication required", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex SignedOutPattern();
}

/// <summary>One window per bucket of <c>command.data.groups</c>, under the id given by the CLI (<c>gemini-weekly</c>).</summary>
public static class GeminiUsageParser
{
	public static IReadOnlyList<UsageWindow> Parse(JsonElement root)
	{
		if (!TryGet(root, "command", JsonValueKind.Object, out var command) || !TryGet(command, "data", JsonValueKind.Object, out var data))
		{
			throw new ProviderException(ProviderErrorCode.InvalidResponse, "Expected the usage data of the Antigravity CLI.");
		}

		var windows = Items(data, "groups").SelectMany(group => Items(group, "buckets")).Select(ParseBucket).ToList();
		return windows.Count > 0 ? windows : throw new ProviderException(ProviderErrorCode.NoUsageData, "The Antigravity account reports no quota.");
	}

	private static UsageWindow ParseBucket(JsonElement bucket)
	{
		if (!TryGet(bucket, "id", JsonValueKind.String, out var idValue) || idValue.GetString() is not { Length: > 0 } id)
		{
			throw new ProviderException(ProviderErrorCode.InvalidResponse, "An Antigravity quota has no id.");
		}

		double? used = bucket.TryGetProperty("remaining_fraction", out var fraction) && UsageWindowFactory.ReadNumber(fraction) is { } remaining
			? Math.Round(Math.Clamp(1 - remaining, 0, 1) * 100, 2)
			: null;
		// Until its first use the window has not started: the CLI gives "now + 7 days", which moves at each reading.
		var resetsAt = used > 0 && bucket.TryGetProperty("reset_time", out var reset) ? UsageWindowFactory.ParseReset(reset, id) : null;
		// shortcut: only the weekly limit was seen (AI Plus), another one has no duration; map it when a paid plan shows its name.
		double? duration = TryGet(bucket, "window", JsonValueKind.String, out var window) && window.GetString() == "weekly" ? TimeSpan.FromDays(7).TotalMinutes : null;
		return UsageWindowFactory.Create(id, used, resetsAt, duration);
	}

	private static IEnumerable<JsonElement> Items(JsonElement element, string name) => TryGet(element, name, JsonValueKind.Array, out var items) ? items.EnumerateArray() : [];

	private static bool TryGet(JsonElement element, string name, JsonValueKind kind, out JsonElement value)
	{
		value = default;
		return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value) && value.ValueKind == kind;
	}
}
