namespace StoreIntake;

public sealed class CapacityRules
{
    private readonly Dictionary<string, StoreConfig> stores;
    private readonly Dictionary<string, CarrierConfig> carriers;
    private readonly Dictionary<string, TimeZoneInfo> timeZones;

    public CapacityRules(CapacityConfig config)
    {
        stores = config.Stores.ToDictionary(store => store.StoreId, StringComparer.Ordinal);
        carriers = config.Carriers.ToDictionary(carrier => carrier.CarrierCode, StringComparer.Ordinal);
        timeZones = stores.Values.ToDictionary(store => store.StoreId,
            store => TimeZoneInfo.FindSystemTimeZoneById(store.TimeZone));

        foreach (var store in stores.Values)
        {
            if (store.Carriers.Any(code => !carriers.ContainsKey(code)))
                throw new InvalidOperationException($"Store {store.StoreId} has an unknown carrier.");
            if (store.BaseSchedules.Select(s => s.EffectiveFrom).Distinct().Count() != store.BaseSchedules.Length
                || store.Overrides.Select(o => o.Date).Distinct().Count() != store.Overrides.Length
                || store.ShutOffs.Select(s => s.Date).Distinct().Count() != store.ShutOffs.Length)
                throw new InvalidOperationException($"Store {store.StoreId} has conflicting capacity entries.");
            var limits = store.BaseSchedules.SelectMany(s => s.Days.Values)
                .Concat(store.Overrides.Select(o => new CapacityLimits(o.MaxOrders, o.MaxItems)));
            if (limits.Any(limit => limit.MaxOrders < 0 || limit.MaxItems < 0))
                throw new InvalidOperationException("Capacity cannot be negative.");
        }
        if (carriers.Values.Any(c => c.FulfillmentBufferMinutes < 0 || c.StagingBufferMinutes < 0
            || c.PickupWindow.Start >= c.PickupWindow.End))
            throw new InvalidOperationException("Carrier windows and buffers are invalid.");
    }

    public IEnumerable<StoreConfig> Stores => stores.Values;
    public bool HasStore(string storeId) => stores.ContainsKey(storeId);

    public ResolvedCapacity Resolve(string storeId, DateOnly date)
    {
        var store = stores[storeId];
        var schedule = store.BaseSchedules.Where(s => s.EffectiveFrom <= date)
            .OrderByDescending(s => s.EffectiveFrom).FirstOrDefault();
        var limits = schedule?.Days.GetValueOrDefault(date.DayOfWeek) ?? new CapacityLimits(0, 0);
        var dateOverride = store.Overrides.SingleOrDefault(o => o.Date == date);
        var shutOff = store.ShutOffs.SingleOrDefault(s => s.Date == date);

        if (shutOff is not null)
            return new(new(0, 0), "shut-off", schedule?.EffectiveFrom, shutOff.Reason, true);
        if (dateOverride is not null)
            return new(new(dateOverride.MaxOrders, dateOverride.MaxItems), "override",
                schedule?.EffectiveFrom, dateOverride.Reason, false);
        return new(limits, "base", schedule?.EffectiveFrom, null, false);
    }

    public CarrierCapacity? GetCarrier(string storeId, DateOnly date, string carrierCode)
    {
        if (!carriers.TryGetValue(carrierCode, out var carrier))
            return null;
        var store = stores[storeId];
        var pickupStart = date.ToDateTime(carrier.PickupWindow.Start, DateTimeKind.Unspecified);
        var assigned = store.Carriers.Contains(carrierCode, StringComparer.Ordinal);
        var blackedOut = carrier.BlackoutDates.Contains(date);
        return new(carrierCode, assigned, blackedOut, assigned && !blackedOut,
            ToDeadline(pickupStart.AddMinutes(-carrier.FulfillmentBufferMinutes), timeZones[storeId]),
            ToDeadline(pickupStart.AddMinutes(-carrier.StagingBufferMinutes), timeZones[storeId]));
    }

    public string[] Evaluate(OrderMessage message, Load loadWithoutThisOrder)
    {
        var payload = message.Payload;
        var capacity = Resolve(payload.StoreId, payload.ShipDate);
        var carrier = GetCarrier(payload.StoreId, payload.ShipDate, payload.Carrier);
        var failures = new List<string>();
        if (loadWithoutThisOrder.Orders + 1 > capacity.Limits.MaxOrders)
            failures.Add(Reasons.NoOrderCapacity);
        if (loadWithoutThisOrder.Items + payload.ItemCount > capacity.Limits.MaxItems)
            failures.Add(Reasons.NoItemCapacity);
        if (carrier is null || !carrier.Available)
            failures.Add(Reasons.CarrierUnavailable);
        // An unavailable but known carrier can also fail the cutoff independently.
        if (carrier is not null && message.SentAt > carrier.Cutoff.Utc)
            failures.Add(Reasons.PastCutoff);
        if (capacity.IsShutOff)
            failures.Add(Reasons.StoreShutOff);
        return failures.ToArray();
    }

    public CapacityView View(string storeId, DateOnly date, Load committed)
    {
        var capacity = Resolve(storeId, date);
        return new(storeId, date, stores[storeId].TimeZone, capacity, committed,
            new(Math.Max(0, capacity.Limits.MaxOrders - committed.Orders),
                Math.Max(0, capacity.Limits.MaxItems - committed.Items)),
            carriers.Keys.Select(code => GetCarrier(storeId, date, code)!).ToArray());
    }

    private static Deadline ToDeadline(DateTime local, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(local))
            throw new InvalidOperationException($"Deadline {local:s} does not exist in {zone.Id}.");
        // On a repeated clock time, use the earlier instant (the stricter cutoff).
        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        var value = new DateTimeOffset(local, offset);
        return new(value, value.ToUniversalTime());
    }
}
