using Elyspio.Utils.Results;
using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Exceptions;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;
using LlmUsageMonitor.Abstractions.Interfaces.Services;
using LlmUsageMonitor.Core.Rules;

namespace LlmUsageMonitor.Core.Services;

public sealed class AiSessionService(
	IAiSessionRepository sessions,
	IUsageMachineRepository machines,
	IModelPriceRepository prices,
	INotificationService notifications,
	TimeProvider time) : IAiSessionService
{
	/// <summary>A shorter run ends in front of the user: no notification.</summary>
	public static readonly TimeSpan LongRun = TimeSpan.FromMinutes(3);

	/// <summary>The workstations upload every minute: beyond, it was asleep or offline.</summary>
	public static readonly TimeSpan MaxUploadGap = TimeSpan.FromMinutes(3);

	private const int MaxReported = 200;

	/// <summary>What Claude Code waits for when a tool needs the approval of the user.</summary>
	private static readonly string[] Approvals = ["permission prompt", "sandbox request", "worker request"];

	public async Task<Result<Unit>> Upload(AiSessionUpload upload, CancellationToken cancellationToken)
	{
		if (Validate(upload) is { } invalid) return invalid;

		var now = time.GetUtcNow();
		var stored = (await sessions.Get(upload.MachineId, cancellationToken)).ToDictionary(session => (session.Provider, session.Id));
		var models = upload.Sessions.SelectMany(session => session.Models).SelectMany(usage => TokenPricing.Candidates(usage.Model)).ToHashSet(StringComparer.Ordinal);
		var known = (await prices.Find(models, cancellationToken)).ToDictionary(price => price.Model, StringComparer.Ordinal);

		var changed = upload.Sessions.Select(session =>
		{
			var previous = stored.GetValueOrDefault((session.Provider, session.Id));
			var since = previous?.Status == session.Status ? previous.StatusSince + (session.Status == AiSessionStatus.Busy ? Unseen(previous, now) : TimeSpan.Zero)
				// Closed before the collector followed it: its last answer is the closest known time.
				: previous is null && session.Status == AiSessionStatus.Closed ? session.LastActivityAt ?? now
				: now;
			var costs = session.Models.Select(usage => TokenPricing.Resolve(session.Provider, usage.Model, known) is { } price ? TokenPricing.Cost(usage.Tokens, price).Usd : (double?)null).ToList();
			return new AiSession(upload.MachineId, session.Provider, session.Id, session.Name ?? previous?.Name, session.Status, session.WaitingFor, since,
				session.OpenedAt ?? previous?.OpenedAt, session.LastActivityAt ?? previous?.LastActivityAt, now,
				session.Models.Aggregate(TokenCounts.Zero, (total, usage) => total.Add(usage.Tokens)), costs.Any(cost => cost is { }) ? costs.Sum() : null);
		}).ToList();

		var uploaded = upload.Sessions.Select(session => (session.Provider, session.Id)).ToHashSet();
		changed.AddRange(stored.Values
			.Where(session => session.Status != AiSessionStatus.Closed && upload.Providers?.Contains(session.Provider) != false && !uploaded.Contains((session.Provider, session.Id)))
			.Select(session => session with { Status = AiSessionStatus.Closed, WaitingFor = null, StatusSince = now, SeenAt = now }));

		await sessions.Save(changed, cancellationToken);
		await machines.Save(new(upload.MachineId, upload.MachineName.Trim(), now), cancellationToken);

		foreach (var session in changed)
		{
			if (stored.GetValueOrDefault((session.Provider, session.Id)) is not { Status: AiSessionStatus.Busy } previous || session.Status == AiSessionStatus.Busy) continue;
			var worked = now - previous.StatusSince - Unseen(previous, now);
			if (worked < LongRun) continue;
			await notifications.Notify(session.Status == AiSessionStatus.Waiting ? NotificationKind.SessionWaiting : NotificationKind.SessionFinished, session.Provider,
				Detail(session, worked), cancellationToken);
		}

		return Unit.Value;
	}

	public async Task<AiSessionReport> Get(CancellationToken cancellationToken)
	{
		var all = await sessions.Get(null, cancellationToken);
		// shortcut: only the last sessions are shown, page them when older ones are asked for.
		var recent = all.OrderBy(session => session.Status == AiSessionStatus.Closed).ThenByDescending(session => session.LastActivityAt ?? session.SeenAt).Take(MaxReported).ToList();
		return new(recent, await machines.GetAll(cancellationToken));
	}

	/// <summary>The time since the last upload when it is too long: the workstation may have slept, it is not working time.</summary>
	private static TimeSpan Unseen(AiSession previous, DateTimeOffset now)
	{
		return now - previous.SeenAt > MaxUploadGap ? now - previous.SeenAt : TimeSpan.Zero;
	}

	/// <summary>The title of the session stays out: the notification goes through a third-party server.</summary>
	private static string Detail(AiSession session, TimeSpan worked)
	{
		var duration = worked < TimeSpan.FromHours(1) ? $"{(int)worked.TotalMinutes} min" : $"{(int)worked.TotalHours} h {worked.Minutes:00}";
		return session.Status switch
		{
			AiSessionStatus.Waiting when Approvals.Contains(session.WaitingFor) => $"Elle demande une autorisation, après {duration} de travail.",
			AiSessionStatus.Waiting => $"Elle attend ta réponse, après {duration} de travail.",
			AiSessionStatus.Closed => $"Session fermée après {duration} de travail.",
			_ => $"Après {duration} de travail."
		};
	}

	private static RequestInvalid? Validate(AiSessionUpload upload)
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

		if (upload.Sessions.Count > AiSessionUpload.MaxSessions)
		{
			errors["sessions"] = [$"{AiSessionUpload.MaxSessions} sessions at most per upload."];
			return new RequestInvalid(errors);
		}

		var seen = new HashSet<(Provider, string)>();
		for (var index = 0; index < upload.Sessions.Count; index++)
		{
			var session = upload.Sessions[index];
			var field = $"sessions[{index}]";

			if (string.IsNullOrWhiteSpace(session.Id) || session.Id.Length > TokenUsageUpload.MaxIdLength)
			{
				errors[$"{field}.id"] = [$"Required, {TokenUsageUpload.MaxIdLength} characters at most."];
			}
			else if (!seen.Add((session.Provider, session.Id)))
			{
				errors[field] = ["Duplicate session in the upload."];
			}

			if (session.Name?.Length > AiSessionUpload.MaxNameLength || session.WaitingFor?.Length > AiSessionUpload.MaxWaitingForLength)
			{
				errors[$"{field}.name"] = [$"{AiSessionUpload.MaxNameLength} characters at most, {AiSessionUpload.MaxWaitingForLength} for waitingFor."];
			}

			if (session.Models.Count > AiSessionUpload.MaxModels || session.Models.Any(usage =>
				    string.IsNullOrWhiteSpace(usage.Model) || usage.Model.Length > TokenUsageUpload.MaxModelLength
				    || usage.Tokens is null || usage.Tokens.Input < 0 || usage.Tokens.CacheRead < 0 || usage.Tokens.CacheWrite < 0 || usage.Tokens.Output < 0))
			{
				errors[$"{field}.models"] = [$"{AiSessionUpload.MaxModels} models at most, each with a name and zero or positive counters."];
			}
		}

		return errors.Count > 0 ? new RequestInvalid(errors) : null;
	}
}
