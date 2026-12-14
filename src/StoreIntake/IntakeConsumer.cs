using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using static StoreIntake.IntakeDatabase;

namespace StoreIntake;

public sealed class IntakeConsumer(IntakeDatabase database, CapacityRules rules)
{
    public IntakeResult Process(string rawJson)
    {
        var (message, errors) = MessageParser.Parse(rawJson, rules);
        var fingerprint = Hash(errors.Length == 0 ? Serialize(message) : rawJson);
        using var connection = database.Open();
        // Take the write lock BEFORE reading load or version. A process-local lock would
        // not protect two consumers using separate database connections.
        using var transaction = connection.BeginTransaction(deferred: false);

        var messageId = string.IsNullOrWhiteSpace(message?.MessageId) ? null : message.MessageId;
        if (messageId is not null)
        {
            using var command = Command(connection, transaction,
                "SELECT fingerprint, result_json FROM messages WHERE message_id = $id", ("$id", messageId));
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                var originalHash = reader.GetString(0);
                var original = JsonSerializer.Deserialize<IntakeResult>(reader.GetString(1), JsonDefaults.Options)!;
                reader.Close();
                var duplicate = originalHash == fingerprint
                    ? original with { Status = "Duplicate" }
                    : Result(message, "Invalid", ["messageId was reused with different content."]);
                SaveReceipt(connection, transaction, rawJson, duplicate);
                transaction.Commit();
                return duplicate;
            }
        }

        IntakeResult result;
        if (errors.Length > 0)
        {
            result = Result(message, "Invalid", errors);
        }
        else
        {
            result = Decide(connection, transaction, message!);
        }

        if (messageId is not null)
            Execute(connection, transaction, "INSERT INTO messages VALUES ($id, $hash, $result)",
                ("$id", messageId), ("$hash", fingerprint), ("$result", Serialize(result)));
        SaveReceipt(connection, transaction, rawJson, result);
        transaction.Commit();
        return result;
    }

    private IntakeResult Decide(SqliteConnection connection, SqliteTransaction transaction, OrderMessage message)
    {
        var previousJson = Scalar(connection, transaction,
            "SELECT message_json FROM orders WHERE order_id = $id", ("$id", message.OrderId));
        if (previousJson is not null)
        {
            var previous = JsonSerializer.Deserialize<OrderMessage>(previousJson, JsonDefaults.Options)!;
            if (message.Version == previous.Version && Serialize(message.Payload) != Serialize(previous.Payload))
                return Result(message, "Invalid", ["An order version was reused with a different snapshot."]);
            if (message.Version <= previous.Version)
                return Result(message, "Stale", [$"Version {previous.Version} has already been evaluated."]);
        }

        var payload = message.Payload;
        var load = ReadLoad(connection, transaction, payload.StoreId, payload.ShipDate, message.OrderId);
        var reasons = rules.Evaluate(message, load);
        var accepted = reasons.Length == 0;

        Execute(connection, transaction, """
            INSERT INTO orders VALUES ($id, $version, $json)
            ON CONFLICT(order_id) DO UPDATE SET version = excluded.version, message_json = excluded.message_json
            """, ("$id", message.OrderId), ("$version", message.Version), ("$json", Serialize(message)));
        if (accepted)
            Execute(connection, transaction, """
                INSERT INTO reservations VALUES ($id, $store, $date, $items, $payload)
                ON CONFLICT(order_id) DO UPDATE SET store_id = excluded.store_id,
                    ship_date = excluded.ship_date, item_count = excluded.item_count, payload_json = excluded.payload_json
                """, ("$id", message.OrderId), ("$store", payload.StoreId),
                ("$date", payload.ShipDate.ToString("yyyy-MM-dd")), ("$items", payload.ItemCount),
                ("$payload", Serialize(payload)));

        var committedJson = Scalar(connection, transaction,
            "SELECT payload_json FROM reservations WHERE order_id = $id", ("$id", message.OrderId));
        var committedOrder = committedJson is null ? null
            : JsonSerializer.Deserialize<OrderPayload>(committedJson, JsonDefaults.Options);
        var decision = new DecisionEvent($"decision-{Hash(message.MessageId)}",
            accepted ? "OrderAccepted" : "OrderRejected", message.MessageId, message.OrderId,
            message.Version, message.SentAt, payload, reasons, committedOrder);
        Execute(connection, transaction, "INSERT INTO outbox (event_id, event_json) VALUES ($id, $json)",
            ("$id", decision.EventId), ("$json", Serialize(decision)));
        return new(message.MessageId, message.OrderId, message.Version, accepted ? "Accepted" : "Rejected",
            decision.Type, decision.EventId, reasons, []);
    }

    private static IntakeResult Result(OrderMessage? message, string status, string[] errors) =>
        new(message?.MessageId, message?.OrderId, message?.Version, status, null, null, [], errors);

    private static void SaveReceipt(SqliteConnection connection, SqliteTransaction transaction,
        string rawJson, IntakeResult result) => Execute(connection, transaction,
        "INSERT INTO receipts (raw_json, result_json) VALUES ($raw, $result)",
        ("$raw", rawJson), ("$result", Serialize(result)));

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonDefaults.Options);
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
