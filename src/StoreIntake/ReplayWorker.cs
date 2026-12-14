using System.Text.Json;

namespace StoreIntake;

public sealed record IntakePaths(string ConfigFile, string MessagesFile, string DatabaseFile, string OutputDirectory);

public sealed class MessageReplay(IntakeConsumer consumer, IntakePaths paths, ILogger<MessageReplay> logger)
{
    public async Task<IntakeResult[]> RunAsync(CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(paths.MessagesFile);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The message file must contain a JSON array.");

        var results = new List<IntakeResult>();
        // The supplied file is arrival ordered. Replaying it in parallel would let
        // scheduler timing choose who gets the last slot. The consumer itself is thread safe.
        foreach (var element in document.RootElement.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = consumer.Process(element.GetRawText());
            results.Add(result);
            logger.LogInformation("{MessageId}: {Status} {Reasons} {Errors}", result.MessageId,
                result.Status, string.Join(", ", result.ReasonCodes), string.Join("; ", result.Errors));
        }
        try
        {
            Directory.CreateDirectory(paths.OutputDirectory);
            await File.WriteAllTextAsync(Path.Combine(paths.OutputDirectory, "results.json"),
                JsonSerializer.Serialize(results, JsonDefaults.Options), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not write the replay report. Receipts are still in SQLite.");
        }
        return results.ToArray();
    }
}

public sealed class ReplayWorker(MessageReplay replay, OutboxPublisher publisher,
    ILogger<ReplayWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await replay.RunAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                var count = await publisher.PublishPendingAsync(stoppingToken);
                if (count > 0) logger.LogInformation("Published {Count} decision files.", count);
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Output is unavailable; committed decisions will be retried.");
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogWarning(exception, "Output is not writable; committed decisions will be retried.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
