using System.Globalization;
using System.Text.Json;
using StoreIntake;
using StoreIntake.Components;

var replayOnly = args.Contains("--replay-only");
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--replay-only").ToArray());
var output = Path.GetFullPath(builder.Configuration["Intake:OutputDirectory"] ?? "output");
var paths = new IntakePaths(
    Path.GetFullPath(builder.Configuration["Intake:ConfigFile"] ?? Path.Combine(AppContext.BaseDirectory, "data", "capacity-config.json")),
    Path.GetFullPath(builder.Configuration["Intake:MessagesFile"] ?? Path.Combine(AppContext.BaseDirectory, "data", "order-messages.json")),
    Path.GetFullPath(builder.Configuration["Intake:DatabaseFile"] ?? Path.Combine(output, "intake.db")), output);
var config = JsonSerializer.Deserialize<CapacityConfig>(File.ReadAllText(paths.ConfigFile), JsonDefaults.Options)
    ?? throw new InvalidOperationException("Capacity configuration is empty.");
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(new CapacityRules(config));
builder.Services.AddSingleton(new IntakeDatabase(paths.DatabaseFile));
builder.Services.AddSingleton<IntakeConsumer>();
builder.Services.AddRazorComponents();
builder.Services.AddSingleton<MessageReplay>();
builder.Services.AddSingleton(serviceProvider => new OutboxPublisher(
    serviceProvider.GetRequiredService<IntakeDatabase>(), Path.Combine(paths.OutputDirectory, "decisions")));
if (!replayOnly && builder.Configuration.GetValue("Intake:ReplayOnStart", true))
    builder.Services.AddHostedService<ReplayWorker>();

var app = builder.Build();
if (replayOnly)
{
    await app.Services.GetRequiredService<MessageReplay>().RunAsync(CancellationToken.None);
    var count = await app.Services.GetRequiredService<OutboxPublisher>().PublishPendingAsync();
    Console.WriteLine($"Published {count} decisions. Results: {Path.Combine(output, "results.json")}");
    await app.DisposeAsync();
    return;
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>();
app.MapGet("/stores/{storeId}/capacity/{date}", (string storeId, string date,
    CapacityRules rules, IntakeDatabase database) =>
{
    if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var shipDate))
        return Results.Problem("Date must be a valid calendar date in yyyy-MM-dd format.", statusCode: 400);
    if (!rules.HasStore(storeId))
        return Results.Problem($"Store {storeId} was not found.", statusCode: 404);
    return Results.Ok(rules.View(storeId, shipDate, database.GetLoad(storeId, shipDate)));
});
app.Run();

public partial class Program;
