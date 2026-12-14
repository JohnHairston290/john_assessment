using System.Text.Json;

namespace StoreIntake.Tests;

internal static class TestData
{
    public static CapacityConfig Config() => JsonSerializer.Deserialize<CapacityConfig>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "capacity-config.json")),
        JsonDefaults.Options)!;

    public static OrderMessage Message(string id = "one", string order = "order-one", int version = 1,
        int quantity = 1, string store = "101", string carrier = "PARCEL", string date = "2026-11-23",
        string sentAt = "2026-11-22T14:00:00Z", string type = "OrderCreated") =>
        new(id, type, order, version, DateTimeOffset.Parse(sentAt),
            new(store, carrier, DateOnly.Parse(date), [new("sku", quantity)]));

    public static string Json(OrderMessage message) => JsonSerializer.Serialize(message, JsonDefaults.Options);
}
