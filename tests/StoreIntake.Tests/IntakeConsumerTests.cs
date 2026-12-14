using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoreIntake.Tests;

public sealed class IntakeConsumerTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "store-intake-tests-" + Guid.NewGuid().ToString("N"));
    private readonly CapacityRules rules = new(TestData.Config());
    private readonly IntakeDatabase database;
    private readonly IntakeConsumer consumer;

    public IntakeConsumerTests()
    {
        database = new(Path.Combine(directory, "intake.db"));
        consumer = new(database, rules);
    }

    private IntakeResult Process(OrderMessage message) => consumer.Process(TestData.Json(message));
    private Load Load(string store = "101", string date = "2026-11-23") => database.GetLoad(store, DateOnly.Parse(date));

    [Fact]
    public void Duplicate_message_returns_original_decision_without_a_second_reservation_or_event()
    {
        var message = TestData.Message(quantity: 4);
        var first = Process(message);
        var second = Process(message);
        Assert.Equal("Duplicate", second.Status);
        Assert.Equal(first.EventId, second.EventId);
        Assert.Equal("OrderAccepted", second.EventType);
        Assert.Equal(new Load(1, 4), Load());
        Assert.Equal(1, Count("outbox"));
        Assert.Equal(2, Count("receipts"));
    }

    [Fact]
    public void Update_before_create_is_a_snapshot_and_older_create_cannot_roll_it_back()
    {
        Assert.Equal("Accepted", Process(TestData.Message(version: 2, quantity: 5, type: "OrderUpdated")).Status);
        Assert.Equal("Stale", Process(TestData.Message(id: "older", quantity: 2)).Status);
        Assert.Equal(new Load(1, 5), Load());
        Assert.Equal(1, Count("outbox"));
    }

    [Fact]
    public void Accepted_update_replaces_its_own_load_instead_of_reserving_twice()
    {
        Process(TestData.Message(quantity: 4));
        Process(TestData.Message(id: "two", order: "second", quantity: 4));
        Process(TestData.Message(id: "three", order: "third", quantity: 4));
        var update = Process(TestData.Message(id: "update", version: 2, quantity: 3, type: "OrderUpdated"));
        Assert.Equal("Accepted", update.Status);
        Assert.Equal(new Load(3, 11), Load());
    }

    [Fact]
    public void Rejected_update_preserves_previous_commitment_but_advances_seen_version()
    {
        Process(TestData.Message(quantity: 4));
        var rejected = Process(TestData.Message(id: "update", version: 3, quantity: 13, type: "OrderUpdated"));
        Assert.Equal([Reasons.NoItemCapacity], rejected.ReasonCodes);
        Assert.Equal("Stale", Process(TestData.Message(id: "late-v2", version: 2, quantity: 2)).Status);
        Assert.Equal(new Load(1, 4), Load());
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT event_json FROM outbox ORDER BY sequence DESC LIMIT 1";
        var decision = JsonSerializer.Deserialize<DecisionEvent>((string)command.ExecuteScalar()!, JsonDefaults.Options)!;
        Assert.Equal(13, decision.Requested.ItemCount);
        Assert.Equal(4, decision.CommittedOrder!.ItemCount);
    }

    [Fact]
    public void Moving_an_order_frees_the_old_bucket_only_if_the_new_bucket_accepts_it()
    {
        Process(TestData.Message(quantity: 4));
        Assert.Equal("Rejected", Process(TestData.Message(id: "blocked-move", version: 2,
            store: "245", date: "2026-11-24", type: "OrderUpdated")).Status);
        Assert.Equal(new Load(1, 4), Load());
        Assert.Equal("Accepted", Process(TestData.Message(id: "move", version: 3,
            store: "245", date: "2026-11-25", quantity: 3, type: "OrderUpdated")).Status);
        Assert.Equal(new Load(0, 0), Load());
        Assert.Equal(new Load(1, 3), Load("245", "2026-11-25"));
    }

    [Fact]
    public void Equal_version_with_different_snapshot_is_invalid_and_same_snapshot_is_stale()
    {
        Process(TestData.Message());
        Assert.Equal("Invalid", Process(TestData.Message(id: "conflict", quantity: 2)).Status);
        Assert.Equal("Stale", Process(TestData.Message(id: "redelivery")).Status);
        Assert.Equal(new Load(1, 1), Load());
    }

    [Fact]
    public void Reused_message_id_cannot_overwrite_the_original_decision()
    {
        var original = Process(TestData.Message());
        Assert.Equal("Invalid", Process(TestData.Message(quantity: 2)).Status);
        Assert.Equal(original.EventId, Process(TestData.Message()).EventId);
        Assert.Equal(new Load(1, 1), Load());
        Assert.Equal(1, Count("outbox"));
    }

    [Fact]
    public void Invalid_messages_are_quarantined_with_all_validation_errors()
    {
        var invalid = Process(TestData.Message(store: "999", quantity: 0));
        Assert.Equal("Invalid", invalid.Status);
        Assert.Equal(2, invalid.Errors.Length);
        Assert.Empty(invalid.ReasonCodes);
        Assert.Null(invalid.EventId);
        Assert.Equal(0, Count("orders"));
        Assert.Equal(0, Count("outbox"));
        Assert.Equal(1, Count("receipts"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"version\": \"no\"}")]
    public void Malformed_messages_do_not_stop_the_consumer(string json)
    {
        Assert.Equal("Invalid", consumer.Process(json).Status);
        Assert.Equal("Accepted", Process(TestData.Message()).Status);
    }

    [Fact]
    public void Timestamp_without_offset_is_invalid()
    {
        var json = TestData.Json(TestData.Message()).Replace("2026-11-22T14:00:00+00:00", "2026-11-22T14:00:00");
        Assert.Equal("Invalid", consumer.Process(json).Status);
    }

    [Fact]
    public async Task Concurrent_consumers_cannot_oversubscribe_shared_capacity()
    {
        var otherConsumer = new IntakeConsumer(new IntakeDatabase(Path.Combine(directory, "intake.db")), rules);
        using var gate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 40).Select(i => Task.Run(() =>
        {
            gate.Wait();
            var target = i % 2 == 0 ? consumer : otherConsumer;
            return target.Process(TestData.Json(TestData.Message(id: $"m-{i}", order: $"o-{i}",
                quantity: 4, carrier: i % 2 == 0 ? "PARCEL" : "LASTMILE")));
        })).ToArray();
        gate.Set();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(3, results.Count(result => result.Status == "Accepted"));
        Assert.Equal(new Load(3, 12), Load());
        Assert.All(results.Where(result => result.Status == "Rejected"), result =>
            Assert.Equal([Reasons.NoOrderCapacity, Reasons.NoItemCapacity], result.ReasonCodes));
        Assert.Equal(40, Count("outbox"));
    }

    [Fact]
    public async Task Concurrent_duplicates_create_exactly_one_decision()
    {
        var json = TestData.Json(TestData.Message());
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => consumer.Process(json))));
        Assert.Single(results, result => result.Status == "Accepted");
        Assert.Equal(19, results.Count(result => result.Status == "Duplicate"));
        Assert.Equal(1, Count("outbox"));
        Assert.Equal(new Load(1, 1), Load());
    }

    [Fact]
    public void Restart_keeps_load_versions_and_deduplication()
    {
        var message = TestData.Message(version: 2, quantity: 4);
        Process(message);
        var restarted = new IntakeConsumer(new IntakeDatabase(Path.Combine(directory, "intake.db")), rules);
        Assert.Equal("Duplicate", restarted.Process(TestData.Json(message)).Status);
        Assert.Equal("Stale", restarted.Process(TestData.Json(TestData.Message(id: "old"))).Status);
        Assert.Equal(new Load(1, 4), Load());
    }

    [Fact]
    public async Task Concurrent_versions_leave_the_latest_snapshot_and_one_reservation()
    {
        var tasks = Enumerable.Range(1, 10).Select(version => Task.Run(() =>
            Process(TestData.Message(id: $"v{version}", version: version, quantity: version, type: "OrderUpdated"))));
        await Task.WhenAll(tasks);
        Assert.Equal(new Load(1, 10), Load());
        Assert.Equal("Stale", Process(TestData.Message(id: "late", version: 9)).Status);
    }

    [Fact]
    public void Previously_rejected_order_can_be_accepted_with_a_new_version()
    {
        Assert.Equal("Rejected", Process(TestData.Message(quantity: 13)).Status);
        Assert.Equal("Accepted", Process(TestData.Message(id: "corrected", version: 2, quantity: 4)).Status);
        Assert.Equal(new Load(1, 4), Load());
    }

    [Fact]
    public void Event_write_failure_rolls_back_order_reservation_and_inbox()
    {
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail_event BEFORE INSERT ON outbox BEGIN SELECT RAISE(ABORT, 'injected failure'); END";
            command.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => Process(TestData.Message()));
        Assert.Equal(new Load(0, 0), Load());
        Assert.Equal(0, Count("orders"));
        Assert.Equal(0, Count("messages"));
        Assert.Equal(0, Count("receipts"));
    }

    [Fact]
    public async Task Publisher_recovers_after_file_failure_and_rewrites_same_event_after_crash_window()
    {
        var result = Process(TestData.Message());
        var blockedPath = Path.Combine(directory, "blocked");
        File.WriteAllText(blockedPath, "not a directory");
        var blockedPublisher = new OutboxPublisher(database, blockedPath);
        await Assert.ThrowsAsync<IOException>(() => blockedPublisher.PublishPendingAsync());

        var output = Path.Combine(directory, "events");
        var publisher = new OutboxPublisher(database, output);
        Assert.Equal(1, await publisher.PublishPendingAsync());
        var path = Assert.Single(Directory.GetFiles(output, "*.json"));
        var original = File.ReadAllText(path);
        Assert.Contains(result.EventId!, original);
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE outbox SET published = 0";
            command.ExecuteNonQuery();
        }
        Assert.Equal(1, await publisher.PublishPendingAsync());
        Assert.Single(Directory.GetFiles(output, "*.json"));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(0, await publisher.PublishPendingAsync());
    }

    private long Count(string table)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
