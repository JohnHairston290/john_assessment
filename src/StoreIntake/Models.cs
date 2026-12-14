using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreIntake;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
}

public sealed record CapacityConfig(StoreConfig[] Stores, CarrierConfig[] Carriers);
public sealed record StoreConfig(string StoreId, string TimeZone, string[] Carriers,
    BaseSchedule[] BaseSchedules, DateOverride[] Overrides, ShutOff[] ShutOffs);
public sealed record BaseSchedule(DateOnly EffectiveFrom, Dictionary<DayOfWeek, CapacityLimits> Days);
public sealed record CapacityLimits(int MaxOrders, int MaxItems);
public sealed record DateOverride(DateOnly Date, int MaxOrders, int MaxItems, string Reason);
public sealed record ShutOff(DateOnly Date, string Reason);
public sealed record CarrierConfig(string CarrierCode, PickupWindow PickupWindow,
    int FulfillmentBufferMinutes, int StagingBufferMinutes, DateOnly[] BlackoutDates);
public sealed record PickupWindow(TimeOnly Start, TimeOnly End);

public sealed record OrderMessage(string MessageId, string Type, string OrderId, int Version,
    DateTimeOffset SentAt, OrderPayload Payload);
public sealed record OrderPayload(string StoreId, string Carrier, DateOnly ShipDate, OrderItem[] Items)
{
    [JsonIgnore]
    public long ItemCount => Items.Sum(item => (long)item.Qty);
}
public sealed record OrderItem(string Sku, int Qty);

public sealed record ResolvedCapacity(CapacityLimits Limits, string Source,
    DateOnly? EffectiveFrom, string? Reason, bool IsShutOff);
public sealed record Load(long Orders, long Items);
public sealed record Deadline(DateTimeOffset Local, DateTimeOffset Utc);
public sealed record CarrierCapacity(string CarrierCode, bool Assigned, bool BlackedOut,
    bool Available, Deadline Cutoff, Deadline StagingDeadline);
public sealed record CapacityView(string StoreId, DateOnly ShipDate, string TimeZone,
    ResolvedCapacity Capacity, Load Committed, Load Remaining, CarrierCapacity[] Carriers);

public sealed record DecisionEvent(string EventId, string Type, string MessageId,
    string OrderId, int Version, DateTimeOffset EvaluatedAt, OrderPayload Requested,
    string[] ReasonCodes, OrderPayload? CommittedOrder);
public sealed record IntakeResult(string? MessageId, string? OrderId, int? Version,
    string Status, string? EventType, string? EventId, string[] ReasonCodes, string[] Errors);

public static class Reasons
{
    public const string NoOrderCapacity = "NO_ORDER_CAPACITY";
    public const string NoItemCapacity = "NO_ITEM_CAPACITY";
    public const string CarrierUnavailable = "CARRIER_UNAVAILABLE";
    public const string PastCutoff = "PAST_CUTOFF";
    public const string StoreShutOff = "STORE_SHUT_OFF";
}
