using LlmUsageMonitor.Abstractions.Interfaces.Adapters;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     Creates the tables and the indexes, including the automatic trigger guard.
/// </summary>
internal sealed class SqliteStorageInitializer(SqliteDatabase database) : IStorageInitializer
{
	private const string Schema =
		"""
		CREATE TABLE IF NOT EXISTS usage_snapshots (
			provider TEXT NOT NULL,
			window_id TEXT NOT NULL,
			fetched_at INTEGER NOT NULL,
			used_percent REAL NOT NULL,
			resets_at INTEGER,
			window_duration_minutes INTEGER
		);
		CREATE INDEX IF NOT EXISTS usage_snapshots_time ON usage_snapshots (fetched_at);

		-- One reset per transition: a poll replayed after an interruption does not store it twice.
		CREATE TABLE IF NOT EXISTS resets (
			id TEXT PRIMARY KEY,
			provider TEXT NOT NULL,
			window_id TEXT NOT NULL,
			previous_fetched_at TEXT NOT NULL,
			detected_at INTEGER NOT NULL,
			used_percent_before REAL NOT NULL,
			used_percent_after REAL NOT NULL,
			previous_resets_at INTEGER,
			UNIQUE (provider, window_id, previous_fetched_at)
		);
		CREATE INDEX IF NOT EXISTS resets_last ON resets (provider, window_id, detected_at);

		CREATE TABLE IF NOT EXISTS trigger_runs (
			id TEXT PRIMARY KEY,
			provider TEXT NOT NULL,
			manual INTEGER NOT NULL,
			cycle_key TEXT,
			model TEXT NOT NULL,
			effort TEXT NOT NULL,
			status TEXT NOT NULL,
			started_at INTEGER NOT NULL,
			ended_at INTEGER,
			error_code TEXT,
			error TEXT,
			attempts INTEGER NOT NULL,
			next_retry_at INTEGER
		);
		-- At most one automatic trigger per provider and cycle: a duplicate insert does nothing.
		CREATE UNIQUE INDEX IF NOT EXISTS trigger_runs_automatic_cycle ON trigger_runs (provider, cycle_key) WHERE manual = 0;
		CREATE INDEX IF NOT EXISTS trigger_runs_time ON trigger_runs (started_at);

		CREATE TABLE IF NOT EXISTS reset_credit_runs (
			id TEXT PRIMARY KEY,
			provider TEXT NOT NULL,
			credit_id TEXT NOT NULL,
			manual INTEGER NOT NULL,
			automatic_key TEXT UNIQUE,
			started_at INTEGER NOT NULL,
			expires_at INTEGER,
			status TEXT NOT NULL,
			attempts INTEGER NOT NULL,
			ended_at INTEGER,
			next_retry_at INTEGER,
			outcome TEXT,
			before TEXT,
			after TEXT
		);
		CREATE INDEX IF NOT EXISTS reset_credit_runs_provider ON reset_credit_runs (provider, started_at);

		CREATE TABLE IF NOT EXISTS provider_states (
			provider TEXT PRIMARY KEY,
			state TEXT NOT NULL
		);

		-- A single row, one column per section: concurrent saves of different sections never undo each other.
		CREATE TABLE IF NOT EXISTS settings (
			id INTEGER PRIMARY KEY CHECK (id = 1),
			polling TEXT NOT NULL,
			triggers TEXT NOT NULL,
			reset_credits TEXT NOT NULL,
			notifications TEXT NOT NULL,
			last_send_failure TEXT
		);

		-- Kept without expiry; the reports read it by period, for every workstation or one.
		CREATE TABLE IF NOT EXISTS token_usage (
			machine_id TEXT NOT NULL,
			provider TEXT NOT NULL,
			model TEXT NOT NULL,
			hour INTEGER NOT NULL,
			input INTEGER NOT NULL,
			cache_read INTEGER NOT NULL,
			cache_write INTEGER NOT NULL,
			output INTEGER NOT NULL,
			cost TEXT,
			PRIMARY KEY (hour, machine_id, provider, model)
		) WITHOUT ROWID;

		CREATE TABLE IF NOT EXISTS usage_machines (
			id TEXT PRIMARY KEY,
			name TEXT NOT NULL,
			last_upload_at INTEGER NOT NULL
		);

		CREATE TABLE IF NOT EXISTS ai_sessions (
			machine_id TEXT NOT NULL,
			provider TEXT NOT NULL,
			id TEXT NOT NULL,
			name TEXT,
			status TEXT NOT NULL,
			waiting_for TEXT,
			status_since INTEGER NOT NULL,
			opened_at INTEGER,
			last_activity_at INTEGER,
			seen_at INTEGER NOT NULL,
			tokens TEXT NOT NULL,
			cost_usd REAL,
			PRIMARY KEY (machine_id, provider, id)
		) WITHOUT ROWID;

		CREATE TABLE IF NOT EXISTS session_setups (
			machine_id TEXT PRIMARY KEY,
			machine_name TEXT NOT NULL,
			current TEXT NOT NULL,
			updated_at INTEGER NOT NULL,
			proposed TEXT
		);

		CREATE TABLE IF NOT EXISTS model_prices (
			model TEXT PRIMARY KEY,
			input_per_token REAL NOT NULL,
			output_per_token REAL NOT NULL,
			cache_read_per_token REAL,
			cache_write_per_token REAL
		);

		CREATE TABLE IF NOT EXISTS data_protection_keys (
			id INTEGER PRIMARY KEY,
			friendly_name TEXT NOT NULL,
			xml TEXT NOT NULL
		);
		""";

	public async Task Initialize(CancellationToken cancellationToken)
	{
		// Kept in the file: readings go on during a write.
		await database.Execute("PRAGMA journal_mode = WAL", cancellationToken);
		await database.Execute(Schema, cancellationToken);
	}
}
