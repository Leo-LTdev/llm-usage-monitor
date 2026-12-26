using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using LlmUsageMonitor.Abstractions.Exceptions;
using Microsoft.Data.Sqlite;

namespace LlmUsageMonitor.Adapters.Sqlite;

/// <summary>
///     The application database file. Every call opens a pooled connection; a write waits for the previous one (30 s at most).
/// </summary>
internal sealed class SqliteDatabase(string connectionString)
{
	/// <summary>Runs a statement and returns the number of rows written.</summary>
	public async Task<int> Execute(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
	{
		await using var connection = await Open(cancellationToken);
		await using var command = CreateCommand(connection, sql, parameters);
		return await command.ExecuteNonQueryAsync(cancellationToken);
	}

	/// <summary>Runs the statement once per set of parameters, in one transaction.</summary>
	public async Task ExecuteAll(string sql, IEnumerable<(string Name, object? Value)[]> rows, CancellationToken cancellationToken)
	{
		await using var connection = await Open(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		foreach (var parameters in rows)
		{
			await using var command = CreateCommand(connection, sql, parameters);
			command.Transaction = (SqliteTransaction)transaction;
			await command.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
	}

	public async Task<List<T>> Query<T>(string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
	{
		await using var connection = await Open(cancellationToken);
		await using var command = CreateCommand(connection, sql, parameters);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var rows = new List<T>();
		while (await reader.ReadAsync(cancellationToken))
		{
			rows.Add(map(reader));
		}

		return rows;
	}

	private async Task<SqliteConnection> Open(CancellationToken cancellationToken)
	{
		var connection = new SqliteConnection(connectionString);
		try
		{
			await connection.OpenAsync(cancellationToken);
			return connection;
		}
		catch
		{
			await connection.DisposeAsync();
			throw;
		}
	}

	private static SqliteCommand CreateCommand(SqliteConnection connection, string sql, (string Name, object? Value)[] parameters)
	{
		var command = connection.CreateCommand();
		command.CommandText = sql;
		foreach (var (name, value) in parameters)
		{
			command.Parameters.AddWithValue(name, value switch
			{
				null => DBNull.Value,
				DateTimeOffset instant => instant.ToUnixTimeMilliseconds(),
				Enum constant => constant.ToString(),
				_ => value
			});
		}

		return command;
	}
}

/// <summary>
///     The column formats: instants in Unix milliseconds, enums by name, nested values in JSON.
/// </summary>
internal static class SqliteValues
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
	{
		Converters = { new ProviderErrorCodeConverter(), new JsonStringEnumConverter() }
	};

	public static string ToJson<T>(T value)
	{
		return JsonSerializer.Serialize(value, JsonOptions);
	}

	public static T Json<T>(this DbDataReader row, string column)
	{
		return JsonSerializer.Deserialize<T>(row.Text(column), JsonOptions) ?? throw new InvalidOperationException($"The column {column} holds no value.");
	}

	public static T? JsonOrNull<T>(this DbDataReader row, string column) where T : class
	{
		return row.IsNull(column) ? null : row.Json<T>(column);
	}

	public static string Text(this DbDataReader row, string column)
	{
		return row.GetString(row.GetOrdinal(column));
	}

	public static string? TextOrNull(this DbDataReader row, string column)
	{
		return row.IsNull(column) ? null : row.Text(column);
	}

	public static long Integer(this DbDataReader row, string column)
	{
		return row.GetInt64(row.GetOrdinal(column));
	}

	public static double Real(this DbDataReader row, string column)
	{
		return row.GetDouble(row.GetOrdinal(column));
	}

	public static double? RealOrNull(this DbDataReader row, string column)
	{
		return row.IsNull(column) ? null : row.Real(column);
	}

	public static DateTimeOffset Instant(this DbDataReader row, string column)
	{
		return DateTimeOffset.FromUnixTimeMilliseconds(row.Integer(column));
	}

	public static DateTimeOffset? InstantOrNull(this DbDataReader row, string column)
	{
		return row.IsNull(column) ? null : row.Instant(column);
	}

	public static T Constant<T>(this DbDataReader row, string column) where T : struct, Enum
	{
		return Enum.Parse<T>(row.Text(column));
	}

	private static bool IsNull(this DbDataReader row, string column)
	{
		return row.IsDBNull(row.GetOrdinal(column));
	}

	/// <summary>A code written by another version reads as an unexpected error instead of failing the whole state.</summary>
	private sealed class ProviderErrorCodeConverter : JsonConverter<ProviderErrorCode>
	{
		public override ProviderErrorCode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
		{
			return ProviderErrorCodeStorage.ParseStoredCode(reader.GetString() ?? "");
		}

		public override void Write(Utf8JsonWriter writer, ProviderErrorCode value, JsonSerializerOptions options)
		{
			writer.WriteStringValue(value.ToStoredCode());
		}
	}
}
