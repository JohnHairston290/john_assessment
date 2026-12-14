namespace StoreIntake.Tests;

public sealed class CapacityRulesTests
{
    private readonly CapacityRules rules = new(TestData.Config());

    [Theory]
    [InlineData("245", "2026-11-28", "base", 10, 40)]
    [InlineData("245", "2026-11-30", "base", 4, 10)]
    [InlineData("101", "2026-11-27", "override", 5, 20)]
    [InlineData("245", "2026-11-24", "shut-off", 0, 0)]
    [InlineData("101", "2026-11-29", "base", 0, 0)]
    [InlineData("101", "2026-01-02", "base", 0, 0)]
    public void Resolves_precedence_and_effective_dates(string store, string date, string source,
        int orders, int items)
    {
        var result = rules.Resolve(store, DateOnly.Parse(date));
        Assert.Equal(source, result.Source);
        Assert.Equal(new CapacityLimits(orders, items), result.Limits);
    }

    [Theory]
    [InlineData("101", "2026-10-30", "2026-10-30T15:00:00Z", "2026-10-30T15:30:00Z")]
    [InlineData("101", "2026-11-02", "2026-11-02T16:00:00Z", "2026-11-02T16:30:00Z")]
    [InlineData("245", "2026-11-25", "2026-11-25T17:00:00Z", "2026-11-25T17:30:00Z")]
    public void Deadlines_use_store_timezone_on_the_ship_date(string store, string date,
        string cutoff, string staging)
    {
        var carrier = rules.GetCarrier(store, DateOnly.Parse(date), "PARCEL")!;
        Assert.Equal(DateTimeOffset.Parse(cutoff), carrier.Cutoff.Utc);
        Assert.Equal(DateTimeOffset.Parse(staging), carrier.StagingDeadline.Utc);
        Assert.Equal(11, carrier.Cutoff.Local.Hour);
        Assert.Equal(TimeSpan.Zero, carrier.Cutoff.Utc.Offset);
    }

    [Theory]
    [InlineData("2026-11-23T16:00:00Z", false)]
    [InlineData("2026-11-23T16:00:00.0000001Z", true)]
    public void Cutoff_is_inclusive(string sentAt, bool late)
    {
        var failures = rules.Evaluate(TestData.Message(sentAt: sentAt), new(0, 0));
        Assert.Equal(late, failures.Contains(Reasons.PastCutoff));
    }

    [Fact]
    public void Reports_every_failed_dimension_even_when_the_store_is_shut_off()
    {
        var message = TestData.Message(store: "245", carrier: "LASTMILE", date: "2026-11-24",
            sentAt: "2026-11-25T00:00:00Z");
        Assert.Equal(new[] { Reasons.NoOrderCapacity, Reasons.NoItemCapacity,
            Reasons.CarrierUnavailable, Reasons.PastCutoff, Reasons.StoreShutOff },
            rules.Evaluate(message, new(0, 0)));
    }

    [Theory]
    [InlineData("101", "PARCEL", "2026-11-26")]
    [InlineData("245", "LASTMILE", "2026-11-23")]
    [InlineData("101", "UNKNOWN", "2026-11-23")]
    public void Rejects_blacked_out_unassigned_and_unknown_carriers(string store, string carrier, string date)
    {
        Assert.Contains(Reasons.CarrierUnavailable,
            rules.Evaluate(TestData.Message(store: store, carrier: carrier, date: date), new(0, 0)));
    }

    [Fact]
    public void Buffers_can_cross_midnight()
    {
        var config = TestData.Config();
        var parcel = config.Carriers[0] with { PickupWindow = new(new(0, 30), new(2, 0)),
            FulfillmentBufferMinutes = 60 };
        var result = new CapacityRules(config with { Carriers = [parcel, config.Carriers[1]] })
            .GetCarrier("101", new(2026, 11, 23), "PARCEL")!;
        Assert.Equal(DateTimeOffset.Parse("2026-11-22T23:30:00-05:00"), result.Cutoff.Local);
    }

    [Fact]
    public void Repeated_clock_time_uses_earlier_instant_and_missing_clock_time_fails_closed()
    {
        var config = TestData.Config();
        var parcel = config.Carriers[0] with { PickupWindow = new(new(2, 30), new(4, 0)),
            FulfillmentBufferMinutes = 60, StagingBufferMinutes = 60 };
        var customRules = new CapacityRules(config with { Carriers = [parcel, config.Carriers[1]] });
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T05:30:00Z"),
            customRules.GetCarrier("101", new(2026, 11, 1), "PARCEL")!.Cutoff.Utc);

        parcel = parcel with { FulfillmentBufferMinutes = 0 };
        customRules = new(config with { Carriers = [parcel, config.Carriers[1]] });
        Assert.Throws<InvalidOperationException>(() => customRules.GetCarrier("101", new(2026, 3, 8), "PARCEL"));
    }

    [Fact]
    public void Quantity_is_summed_not_counted_as_lines()
    {
        var message = TestData.Message() with { Payload = TestData.Message().Payload with
        {
            Items = [new("a", 7), new("b", 6)]
        } };
        Assert.Equal([Reasons.NoItemCapacity], rules.Evaluate(message, new(0, 0)));
    }
}
