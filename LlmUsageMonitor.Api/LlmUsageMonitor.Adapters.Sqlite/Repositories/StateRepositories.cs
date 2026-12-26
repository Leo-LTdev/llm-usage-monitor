using LlmUsageMonitor.Abstractions.Data;
using LlmUsageMonitor.Abstractions.Interfaces.Repositories;

namespace LlmUsageMonitor.Adapters.Sqlite.Repositories;

internal sealed class ProviderStateRepository(SqliteDatabase database) : IProviderStateRepository
{
	public async Task<ProviderState> Get(Provider provider, CancellationToken cancellationToken)
	{
		var states = await database.Query("SELECT state FROM provider_states WHERE provider = $provider", row => row.Json<ProviderState>("state"), cancellationToken, ("$provider", provider));
		return states.SingleOrDefault() ?? new ProviderState(provider);
	}

	public Task Save(ProviderState state, CancellationToken cancellationToken)
	{
		return database.Execute("INSERT INTO provider_states (provider, state) VALUES ($provider, $state) ON CONFLICT DO UPDATE SET state = excluded.state", cancellationToken,
			("$provider", state.Provider), ("$state", SqliteValues.ToJson(state)));
	}
}

internal sealed class SettingsRepository(SqliteDatabase database) : ISettingsRepository
{
	public async Task<AppSettings?> Find(CancellationToken cancellationToken)
	{
		var settings = await database.Query("SELECT * FROM settings", row => new AppSettings(
			row.Json<PollingSettings>("polling"),
			row.Json<TriggerSettings>("triggers"),
			row.Json<NotificationSettings>("notifications") with { LastSendFailure = row.JsonOrNull<NotificationSendFailure>("last_send_failure") })
		{
			ResetCredits = row.Json<ResetCreditSettings>("reset_credits")
		}, cancellationToken);
		return settings.SingleOrDefault();
	}

	public Task Initialize(AppSettings defaults, CancellationToken cancellationToken)
	{
		// Created meanwhile: the stored settings win.
		return database.Execute(
			"""
			INSERT INTO settings (id, polling, triggers, reset_credits, notifications, last_send_failure)
			VALUES (1, $polling, $triggers, $resetCredits, $notifications, $failure)
			ON CONFLICT DO NOTHING
			""", cancellationToken,
			("$polling", SqliteValues.ToJson(defaults.Polling)), ("$triggers", SqliteValues.ToJson(defaults.Triggers)), ("$resetCredits", SqliteValues.ToJson(defaults.ResetCredits)),
			("$notifications", NotificationsJson(defaults.Notifications)), ("$failure", FailureJson(defaults.Notifications.LastSendFailure)));
	}

	public Task SavePolling(PollingSettings polling, CancellationToken cancellationToken)
	{
		return Update("UPDATE settings SET polling = $value", SqliteValues.ToJson(polling), cancellationToken);
	}

	public Task SaveTriggers(TriggerSettings triggers, CancellationToken cancellationToken)
	{
		return Update("UPDATE settings SET triggers = $value", SqliteValues.ToJson(triggers), cancellationToken);
	}

	public Task SaveResetCredits(ResetCreditSettings settings, CancellationToken cancellationToken)
	{
		return Update("UPDATE settings SET reset_credits = $value", SqliteValues.ToJson(settings), cancellationToken);
	}

	public Task SaveNotifications(NotificationSettings notifications, CancellationToken cancellationToken)
	{
		return Update("UPDATE settings SET notifications = $value", NotificationsJson(notifications), cancellationToken);
	}

	public Task SaveSendFailure(NotificationSendFailure? failure, CancellationToken cancellationToken)
	{
		return Update("UPDATE settings SET last_send_failure = $value", FailureJson(failure), cancellationToken);
	}

	private async Task Update(string sql, string? value, CancellationToken cancellationToken)
	{
		if (await database.Execute(sql, cancellationToken, ("$value", value)) == 0)
		{
			throw new InvalidOperationException("The settings are not initialized.");
		}
	}

	/// <summary>The last delivery failure has its own column: the background deliveries write it.</summary>
	private static string NotificationsJson(NotificationSettings notifications)
	{
		return SqliteValues.ToJson(notifications with { LastSendFailure = null });
	}

	private static string? FailureJson(NotificationSendFailure? failure)
	{
		return failure is null ? null : SqliteValues.ToJson(failure);
	}
}
