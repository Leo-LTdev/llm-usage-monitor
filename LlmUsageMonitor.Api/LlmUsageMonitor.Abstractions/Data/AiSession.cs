namespace LlmUsageMonitor.Abstractions.Data;

public enum AiSessionStatus
{
	/// <summary>The AI is working.</summary>
	Busy,

	/// <summary>The AI needs the user: see <see cref="AiSession.WaitingFor" />.</summary>
	Waiting,

	/// <summary>Open, its last answer given.</summary>
	Idle,
	Closed
}

public sealed record AiSessionModelUsage(string Model, TokenCounts Tokens);

/// <summary>
///     A session as its workstation sees it: of Claude Code, or of a local model from its loading to its unloading. Nothing
///     of its conversation is sent.
/// </summary>
/// <param name="Name">Its title, or the name of the local model; the last known one is kept when absent.</param>
/// <param name="WaitingFor">What a waiting session is blocked on, as Claude Code writes it: <c>permission prompt</c>, <c>input needed</c>…</param>
/// <param name="OpenedAt">When it was last opened; the last known time is kept when absent.</param>
/// <param name="LastActivityAt">The last answer of the AI.</param>
/// <param name="Models">The tokens of the whole session by model.</param>
public sealed record AiSessionUploadItem(
	Provider Provider,
	string Id,
	string? Name,
	AiSessionStatus Status,
	string? WaitingFor,
	DateTimeOffset? OpenedAt,
	DateTimeOffset? LastActivityAt,
	IReadOnlyList<AiSessionModelUsage> Models);

/// <summary>
///     Every open session of a workstation, and the closed ones that changed since its last upload.
/// </summary>
/// <param name="Providers">Those whose open sessions are all listed: the missing ones are closed. Absent from the collectors before 0.11: every provider.</param>
public sealed record AiSessionUpload(string MachineId, string MachineName, IReadOnlyList<AiSessionUploadItem> Sessions, IReadOnlyList<Provider>? Providers = null)
{
	public const int MaxSessions = 500;
	public const int MaxModels = 50;
	public const int MaxNameLength = 200;
	public const int MaxWaitingForLength = 64;
}

/// <param name="StatusSince">When the status was first seen: at once on Linux with systemd, to the minute elsewhere. Later for a run the workstation slept through: the sleep does not count.</param>
/// <param name="SeenAt">The last upload with this session. An open session no longer uploaded is on a workstation asleep or offline.</param>
/// <param name="CostUsd">The API equivalent of the priced models, or <c>null</c> when none is priced.</param>
public sealed record AiSession(
	string MachineId,
	Provider Provider,
	string Id,
	string? Name,
	AiSessionStatus Status,
	string? WaitingFor,
	DateTimeOffset StatusSince,
	DateTimeOffset? OpenedAt,
	DateTimeOffset? LastActivityAt,
	DateTimeOffset SeenAt,
	TokenCounts Tokens,
	double? CostUsd);

/// <summary>
///     The last sessions, the open ones first, and the workstations they run on.
/// </summary>
public sealed record AiSessionReport(IReadOnlyList<AiSession> Sessions, IReadOnlyList<UsageMachine> Machines);
