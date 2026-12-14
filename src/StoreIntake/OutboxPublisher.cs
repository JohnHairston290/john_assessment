using static StoreIntake.IntakeDatabase;

namespace StoreIntake;

public sealed class OutboxPublisher(IntakeDatabase database, string outputDirectory)
{
    public async Task<int> PublishPendingAsync(CancellationToken cancellationToken = default)
    {
        var pending = new List<(string EventId, string Json)>();
        using (var connection = database.Open())
        using (var command = Command(connection, null,
            "SELECT event_id, event_json FROM outbox WHERE published = 0 ORDER BY sequence"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) pending.Add((reader.GetString(0), reader.GetString(1)));

        Directory.CreateDirectory(outputDirectory);
        foreach (var (eventId, json) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(outputDirectory, eventId + ".json");
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, json, cancellationToken);
                // Same-directory rename exposes a complete event. A crash before the
                // DB mark safely rewrites the same event ID on the next attempt.
                File.Move(temporary, destination, overwrite: true);
                using var connection = database.Open();
                Execute(connection, null, "UPDATE outbox SET published = 1 WHERE event_id = $id", ("$id", eventId));
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        return pending.Count;
    }
}
