using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Elyspio.Utils.Results;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Abstractions.Interfaces.Services;

namespace LlmUsageMonitor.Core.Services;

public sealed partial class SessionSetupService(ISessionSetupRepository setups, INotificationService notifications, TimeProvider time) : ISessionSetupService
{
	/// <summary>The levels each assistant accepts as a default in its settings file; Gemini has none.</summary>
	private static readonly Dictionary<Provider, ReasoningEffort[]> Efforts = new()
	{
		[Provider.Claude] = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.Xhigh],
		[Provider.Codex] = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.Xhigh, ReasoningEffort.Max, ReasoningEffort.Ultra],
		[Provider.Copilot] = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.Xhigh, ReasoningEffort.Max],
		[Provider.Gemini] = []
	};

	/// <summary>
	///     The last report of each workstation.
	///     shortcut: in memory, a restart of the monitor repeats the notification of a change still waiting; store it if that becomes a nuisance.
	/// </summary>
	private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new();

	public async Task<Result<WorkstationSetup>> Upload(SessionSetupUpload upload, CancellationToken cancellationToken)
	{
		var errors = new Dictionary<string, string[]>();
		if (string.IsNullOrWhiteSpace(upload.MachineId) || upload.MachineId.Length > TokenUsageUpload.MaxIdLength)
		{
			errors["machineId"] = [$"Required, {TokenUsageUpload.MaxIdLength} characters at most."];
		}

		if (string.IsNullOrWhiteSpace(upload.MachineName) || upload.MachineName.Trim().Length > TokenUsageUpload.MaxIdLength)
		{
			errors["machineName"] = [$"Required, {TokenUsageUpload.MaxIdLength} characters at most."];
		}

		ValidateGuideLength(errors, upload.Setup);
		if (errors.Count > 0) return new RequestInvalid(errors);

		var now = time.GetUtcNow();
		await setups.Report(upload.MachineId, upload.MachineName.Trim(), Normalize(upload.Setup), upload.Answered is null ? null : Normalize(upload.Answered), now, cancellationToken);
		var found = await Find(upload.MachineId, cancellationToken);

		// The workstations report every minute: after a longer silence, it has just connected again.
		var isBack = !_seen.TryGetValue(upload.MachineId, out var seen) || now - seen > AiSessionService.MaxUploadGap;
		_seen[upload.MachineId] = now;
		if (isBack && found.TryGet(out var setup, out _) && setup.Proposed is { }
		    // The name of the workstation stays out: the notification goes through a third-party server.
		    && await notifications.Notify(NotificationKind.SetupProposed, Provider.Claude, "Sur le PC qui vient de se connecter : llm-usage review", cancellationToken) == NotificationOutcome.Failed)
		{
			// Sent again by the next report.
			_seen.TryRemove(upload.MachineId, out _);
		}

		return found;
	}

	public async Task<Result<WorkstationSetup>> Propose(string machineId, SessionSetup setup, CancellationToken cancellationToken)
	{
		var errors = new Dictionary<string, string[]>();
		ValidateGuideLength(errors, setup);
		if (InvisiblePattern().IsMatch(setup.Guide ?? "")) errors["guide"] = ["Invisible or control characters are refused."];

		var normalized = Normalize(setup);
		foreach (var (provider, efforts) in Efforts)
		{
			if (normalized.For(provider) is not { } assistant) continue;
			var field = provider.ToString().ToLowerInvariant();
			if (assistant.Model is { } model && !ModelPattern().IsMatch(model)) errors[$"{field}.model"] = ["Letters, digits, spaces and _ . : / ( ) [ ] - only, 100 characters at most."];
			if (assistant.Effort is not { } effort) continue;
			if (!efforts.Contains(effort)) errors[$"{field}.effort"] = [$"Effort not available for {provider}."];
			// Claude Code saves the effort under the full name of the model.
			else if (provider == Provider.Claude && assistant.Model?.StartsWith("claude-", StringComparison.Ordinal) != true) errors[$"{field}.model"] = ["An effort needs the full name of the model: claude-…"];
		}

		if (errors.Count > 0) return new RequestInvalid(errors);

		await setups.Propose(machineId, normalized, cancellationToken);
		return await Find(machineId, cancellationToken);
	}

	public Task<IReadOnlyList<WorkstationSetup>> Get(CancellationToken cancellationToken)
	{
		return setups.GetAll(cancellationToken);
	}

	private async Task<Result<WorkstationSetup>> Find(string machineId, CancellationToken cancellationToken)
	{
		return (await setups.GetAll(cancellationToken)).FirstOrDefault(setup => setup.MachineId == machineId) is { } found
			? found
			: new ResourceNotFound("This workstation has not sent its setup yet.");
	}

	/// <summary>The same setup is always written the same way: the proposals are compared as text.</summary>
	private static SessionSetup Normalize(SessionSetup setup)
	{
		return new(setup.Guide.TrimEnd(), Normalize(setup.Claude), Normalize(setup.Codex), Normalize(setup.Copilot), Normalize(setup.Gemini));
	}

	private static AssistantSetup? Normalize(AssistantSetup? assistant)
	{
		return assistant is null ? null : assistant with { Model = string.IsNullOrWhiteSpace(assistant.Model) ? null : assistant.Model.Trim() };
	}

	private static void ValidateGuideLength(Dictionary<string, string[]> errors, SessionSetup setup)
	{
		if (setup.Guide is null || setup.Guide.Length > SessionSetup.MaxGuideLength) errors["guide"] = [$"{SessionSetup.MaxGuideLength} characters at most."];
	}

	[GeneratedRegex(@"^[A-Za-z0-9_ .:/()\[\]-]{1,100}$")]
	private static partial Regex ModelPattern();

	/// <summary>The workstation checks it again: what the user approves there must be all there is. U+200D joins emojis.</summary>
	[GeneratedRegex(@"[\p{Cc}\p{Cf}-[\n\t\u200D]]")]
	private static partial Regex InvisiblePattern();
}
