namespace LlmUsageMonitor.Abstractions.Data;

/// <summary>
///     What the new AI sessions of a workstation start with.
/// </summary>
/// <param name="Guide">The standing instructions every session reads first.</param>
/// <param name="Claude">Null when the assistant is not installed, as for the others.</param>
public sealed record SessionSetup(string Guide, AssistantSetup? Claude, AssistantSetup? Codex, AssistantSetup? Copilot, AssistantSetup? Gemini)
{
	public const int MaxGuideLength = 64_000;

	public AssistantSetup? For(Provider provider)
	{
		return provider switch
		{
			Provider.Claude => Claude,
			Provider.Codex => Codex,
			Provider.Copilot => Copilot,
			_ => Gemini
		};
	}
}

/// <param name="Model">The model of the new sessions, null for the default of the assistant.</param>
/// <param name="Effort">The reasoning effort of that model, null for its default.</param>
public sealed record AssistantSetup(string? Model, ReasoningEffort? Effort);

/// <param name="Answered">The proposal the user has just accepted or declined on the workstation.</param>
public sealed record SessionSetupUpload(string MachineId, string MachineName, SessionSetup Setup, SessionSetup? Answered = null);

/// <param name="Current">What the workstation uses.</param>
/// <param name="Proposed">
///     A change made here, until the user answers it on the workstation: whoever takes over the monitor must not instruct the AI sessions of the workstation.
/// </param>
public sealed record WorkstationSetup(string MachineId, string MachineName, SessionSetup Current, DateTimeOffset UpdatedAt, SessionSetup? Proposed);
