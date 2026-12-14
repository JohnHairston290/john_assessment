using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace StoreIntake.Tests;

public sealed class CapacityApiTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "store-intake-api-" + Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> factory;

    public CapacityApiTests()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Intake:ReplayOnStart", "false");
            builder.UseSetting("Intake:OutputDirectory", directory);
            builder.UseSetting("Intake:DatabaseFile", Path.Combine(directory, "intake.db"));
        });
    }

    [Fact]
    public async Task Api_exposes_load_provenance_and_both_clock_representations()
    {
        var client = factory.CreateClient();
        factory.Services.GetRequiredService<IntakeConsumer>().Process(TestData.Json(TestData.Message(quantity: 4)));
        var response = await client.GetAsync("/stores/101/capacity/2026-11-23");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<CapacityView>();
        Assert.NotNull(view);
        Assert.Equal("base", view.Capacity.Source);
        Assert.Equal(new DateOnly(2026, 1, 5), view.Capacity.EffectiveFrom);
        Assert.Equal(new Load(1, 4), view.Committed);
        Assert.Equal(new Load(2, 8), view.Remaining);
        var parcel = Assert.Single(view.Carriers, carrier => carrier.CarrierCode == "PARCEL");
        Assert.Equal(TimeSpan.FromHours(-5), parcel.Cutoff.Local.Offset);
        Assert.Equal(DateTimeOffset.Parse("2026-11-23T16:00:00Z"), parcel.Cutoff.Utc);
        Assert.Equal(DateTimeOffset.Parse("2026-11-23T16:30:00Z"), parcel.StagingDeadline.Utc);
    }

    [Theory]
    [InlineData("/stores/unknown/capacity/2026-11-23", HttpStatusCode.NotFound)]
    [InlineData("/stores/101/capacity/not-a-date", HttpStatusCode.BadRequest)]
    [InlineData("/stores/101/capacity/2026-02-30", HttpStatusCode.BadRequest)]
    [InlineData("/stores/101/capacity/11-23-2026", HttpStatusCode.BadRequest)]
    public async Task Bad_requests_return_problem_details(string url, HttpStatusCode status)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    public void Dispose()
    {
        factory.Dispose();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
