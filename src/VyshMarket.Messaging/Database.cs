using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VyshMarket.Messaging;

public record PaymentRequest(Guid OrderId, string UserId, long Amount);
public record PaymentResult(Guid OrderId, string Status);

public sealed class Database
{
    private readonly string _connectionString;

    public Database(string directory, string schema)
    {
        Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "market.db"),
            DefaultTimeout = 20
        }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS outbox (
                id TEXT PRIMARY KEY, payload TEXT NOT NULL
            );
            """ + schema;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public T Write<T>(Func<SqliteTransaction, T> operation)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var result = operation(transaction);
        transaction.Commit();
        return result;
    }

    public T Read<T>(Func<SqliteConnection, T> operation)
    {
        using var connection = Open();
        return operation(connection);
    }

    public static SqliteCommand Command(SqliteConnection connection, string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }

    public static int Execute(SqliteTransaction transaction, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = Command(transaction.Connection!, sql, parameters);
        command.Transaction = transaction;
        return command.ExecuteNonQuery();
    }

    public static void Enqueue(SqliteTransaction transaction, Guid orderId, object message)
    {
        Execute(transaction, "INSERT INTO outbox VALUES ($id, $payload)",
            ("$id", orderId.ToString()), ("$payload", JsonSerializer.Serialize(message)));
    }

    internal List<(string Id, string Payload)> Pending() => Read(connection =>
    {
        using var command = Command(connection, "SELECT id, payload FROM outbox ORDER BY rowid LIMIT 32");
        using var reader = command.ExecuteReader();
        var messages = new List<(string, string)>();
        while (reader.Read())
            messages.Add((reader.GetString(0), reader.GetString(1)));
        return messages;
    });

    internal void Confirm(string id)
    {
        Write(tx => Execute(tx, "DELETE FROM outbox WHERE id = $id", ("$id", id)));
    }
}
