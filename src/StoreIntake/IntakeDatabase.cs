using Microsoft.Data.Sqlite;

namespace StoreIntake;

public sealed class IntakeDatabase
{
    private readonly string connectionString;

    public IntakeDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            DefaultTimeout = 30,
            Pooling = false
        }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS orders (
                order_id TEXT PRIMARY KEY,
                version INTEGER NOT NULL,
                message_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS reservations (
                order_id TEXT PRIMARY KEY,
                store_id TEXT NOT NULL,
                ship_date TEXT NOT NULL,
                item_count INTEGER NOT NULL CHECK (item_count > 0),
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_reservation_bucket ON reservations (store_id, ship_date);
            CREATE TABLE IF NOT EXISTS messages (
                message_id TEXT PRIMARY KEY,
                fingerprint TEXT NOT NULL,
                result_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS receipts (
                arrival INTEGER PRIMARY KEY AUTOINCREMENT,
                raw_json TEXT NOT NULL,
                result_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS outbox (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_id TEXT NOT NULL UNIQUE,
                event_json TEXT NOT NULL,
                published INTEGER NOT NULL DEFAULT 0
            );
            """;
        command.ExecuteNonQuery();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    internal static void Execute(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }

    internal static string? Scalar(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteScalar() as string;
    }

    internal static Load ReadLoad(SqliteConnection connection, SqliteTransaction? transaction,
        string storeId, DateOnly date, string? excludingOrder = null)
    {
        using var command = Command(connection, transaction, """
            SELECT COUNT(*), COALESCE(SUM(item_count), 0) FROM reservations
            WHERE store_id = $store AND ship_date = $date
              AND ($excluded IS NULL OR order_id <> $excluded)
            """, ("$store", storeId), ("$date", date.ToString("yyyy-MM-dd")), ("$excluded", excludingOrder));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt64(0), reader.GetInt64(1));
    }

    public Load GetLoad(string storeId, DateOnly date)
    {
        using var connection = Open();
        return ReadLoad(connection, null, storeId, date);
    }

    public string[] ReadReceipts(int limit = 25)
    {
        using var connection = Open();
        using var command = Command(connection, null,
            "SELECT result_json FROM receipts ORDER BY arrival DESC LIMIT $limit", ("$limit", limit));
        using var reader = command.ExecuteReader();
        var receipts = new List<string>();
        while (reader.Read()) receipts.Add(reader.GetString(0));
        receipts.Reverse();
        return receipts.ToArray();
    }
}
