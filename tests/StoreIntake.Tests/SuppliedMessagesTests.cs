using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace StoreIntake.Tests;

public sealed class SuppliedMessagesTests
{
    [Fact]
    public async Task Unwritable_replay_report_does_not_prevent_decision_publication()
    {
        var directory = Path.Combine(Path.GetTempPath(), "store-intake-report-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "results.json"));
            var database = new IntakeDatabase(Path.Combine(directory, "intake.db"));
            var consumer = new IntakeConsumer(database, new(TestData.Config()));
            var paths = new IntakePaths("unused", Path.Combine(AppContext.BaseDirectory, "data", "order-messages.json"),
                Path.Combine(directory, "intake.db"), directory);
            var replay = new MessageReplay(consumer, paths, NullLogger<MessageReplay>.Instance);
            Assert.Equal(16, (await replay.RunAsync(CancellationToken.None)).Length);
            Assert.Equal(13, await new OutboxPublisher(database, Path.Combine(directory, "events")).PublishPendingAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Every_supplied_arrival_matches_the_documented_outcome()
    {
        var directory = Path.Combine(Path.GetTempPath(), "store-intake-fixture-" + Guid.NewGuid().ToString("N"));
        try
        {
            var database = new IntakeDatabase(Path.Combine(directory, "intake.db"));
            var rules = new CapacityRules(TestData.Config());
            var consumer = new IntakeConsumer(database, rules);
            using var messages = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "data", "order-messages.json")));
            var results = messages.RootElement.EnumerateArray()
                .Select(message => consumer.Process(message.GetRawText())).ToArray();

            // Expectations are written out rather than calculated with the rules under test.
            (string Id, string Status, string[] Reasons)[] expected =
            [
                ("m-001", "Accepted", []),
                ("m-001", "Duplicate", []),
                ("m-003", "Accepted", []),
                ("m-004", "Stale", []),
                ("m-005", "Accepted", []),
                ("m-006", "Rejected", [Reasons.NoOrderCapacity]),
                ("m-007", "Rejected", [Reasons.PastCutoff]),
                ("m-008", "Rejected", [Reasons.NoOrderCapacity, Reasons.NoItemCapacity, Reasons.StoreShutOff]),
                ("m-009", "Accepted", []),
                ("m-010", "Rejected", [Reasons.CarrierUnavailable]),
                ("m-011", "Rejected", [Reasons.PastCutoff]),
                ("m-012", "Accepted", []),
                ("m-013", "Rejected", [Reasons.NoItemCapacity]),
                ("m-014", "Accepted", []),
                ("m-015", "Invalid", []),
                ("m-016", "Rejected", [Reasons.NoOrderCapacity, Reasons.NoItemCapacity])
            ];
            Assert.Equal(expected.Length, results.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Id, results[i].MessageId);
                Assert.Equal(expected[i].Status, results[i].Status);
                Assert.Equal(expected[i].Reasons, results[i].ReasonCodes);
            }
            Assert.Equal(2, results[14].Errors.Length);
            Assert.Equal(new Load(3, 10), database.GetLoad("101", new(2026, 11, 23)));
            Assert.Equal(new Load(1, 15), database.GetLoad("101", new(2026, 11, 27)));
            Assert.Equal(new Load(1, 1), database.GetLoad("101", new(2026, 11, 2)));
            Assert.Equal(new Load(1, 1), database.GetLoad("245", new(2026, 11, 25)));
            Assert.Equal(13, await new OutboxPublisher(database, Path.Combine(directory, "events")).PublishPendingAsync());

            var secondPass = messages.RootElement.EnumerateArray()
                .Select(message => consumer.Process(message.GetRawText())).ToArray();
            Assert.All(secondPass, result => Assert.Equal("Duplicate", result.Status));
            Assert.Equal(new Load(3, 10), database.GetLoad("101", new(2026, 11, 23)));
            Assert.Equal(0, await new OutboxPublisher(database, Path.Combine(directory, "events")).PublishPendingAsync());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
