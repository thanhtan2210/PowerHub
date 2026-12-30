using System.Net;
using System.Net.Http.Json;
using PowerHub.Telemetry.Data;
using PowerHub.Telemetry.Features;

namespace PowerHub.Telemetry.Tests;

public sealed class QueryTests(TelemetryApp app)
{
    private static readonly DateTimeOffset Day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_a_user_with_access_sees_a_device()
    {
        var owner = Guid.NewGuid();
        var device = await app.AddDeviceAsync(owner);
        var removed = await app.AddDeviceAsync(owner, removed: true);
        await AddReadingAsync(device, Day, 100);
        using var ownerClient = Client(owner);
        using var strangerClient = Client(Guid.NewGuid());
        using var anonymous = app.CreateClient();
        using var service = app.ServiceClient();

        foreach (var path in new[] { "latest", Range("1h", Day, Day.AddDays(1)) })
        {
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(ownerClient, device, path));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(strangerClient, device, path));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ownerClient, Guid.NewGuid(), path));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(ownerClient, removed, path));
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous, device, path));
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(service, device, path));
        }
    }

    [Fact]
    public async Task Latest_is_the_newest_observation_not_the_last_arrival()
    {
        var owner = Guid.NewGuid();
        var device = await app.AddDeviceAsync(owner);
        using var client = Client(owner);

        var empty = await client.GetFromJsonAsync<LatestReadingResponse>(Path(device, "latest"), Ct);
        Assert.Null(empty!.ObservedAt);
        Assert.Empty(empty.Measurements);

        await AddReadingAsync(device, DateTimeOffset.UtcNow.AddMinutes(-1), 200);
        await AddReadingAsync(device, DateTimeOffset.UtcNow.AddHours(-1), 100);

        var latest = await client.GetFromJsonAsync<LatestReadingResponse>(Path(device, "latest"), Ct);
        Assert.Equal(new MeasurementValue("powerW", "W", 200), Assert.Single(latest!.Measurements));
        Assert.False(latest.IsStale);
    }

    [Fact]
    public async Task An_old_observation_is_stale_however_recently_it_arrived()
    {
        var owner = Guid.NewGuid();
        var device = await app.AddDeviceAsync(owner);
        await AddReadingAsync(device, DateTimeOffset.UtcNow - QueryEndpoints.StaleAfter - TimeSpan.FromMinutes(1), 100);
        using var client = Client(owner);

        Assert.True((await client.GetFromJsonAsync<LatestReadingResponse>(Path(device, "latest"), Ct))!.IsStale);
    }

    [Fact]
    public async Task A_series_aggregates_each_interval_and_leaves_gaps_out()
    {
        var owner = Guid.NewGuid();
        var device = await app.AddDeviceAsync(owner);
        await AddReadingAsync(device, Day.AddMinutes(10), 100);
        await AddReadingAsync(device, Day.AddMinutes(50), 300);
        await AddReadingAsync(device, Day.AddHours(3), 50);
        await AddReadingAsync(device, Day.AddHours(24), 999); // 'to' is exclusive.
        using var client = Client(owner);

        var series = await client.GetFromJsonAsync<SeriesResponse>(Path(device, Range("1h", Day, Day.AddDays(1))), Ct);

        Assert.Equal("W", series!.Unit);
        Assert.Equal([new SeriesPoint(Day, 200, 100, 300, 2), new SeriesPoint(Day.AddHours(3), 50, 50, 50, 1)], series.Points);
    }

    [Theory]
    [InlineData("powerW", "1h", 0)]
    [InlineData("powerW", "1h", -1)]
    [InlineData("powerW", "1d", 32)]
    [InlineData("powerW", "5m", 10)]
    [InlineData("powerW", "7m", 1)]
    [InlineData("mood", "1h", 1)]
    public async Task Unbounded_or_unknown_queries_are_refused(string measurement, string interval, int days)
    {
        var owner = Guid.NewGuid();
        var device = await app.AddDeviceAsync(owner);
        using var client = Client(owner);

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(client, device, Range(interval, Day, Day.AddDays(days), measurement)));
    }

    private HttpClient Client(Guid user) => app.ClientWith(user.ToString(), "powerhub-api");

    private static Uri Path(Guid device, string rest) => new($"/api/v1/telemetry/devices/{device}/{rest}", UriKind.Relative);

    private static string Range(string interval, DateTimeOffset from, DateTimeOffset to, string measurement = "powerW") =>
        $"readings?measurement={measurement}&interval={interval}&from={from:yyyy-MM-ddTHH:mm:ssZ}&to={to:yyyy-MM-ddTHH:mm:ssZ}";

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid device, string rest)
    {
        using var response = await client.GetAsync(Path(device, rest), Ct);
        return response.StatusCode;
    }

    private Task<int> AddReadingAsync(Guid device, DateTimeOffset observedAt, double powerW) => app.WithDbAsync(async db =>
    {
        db.Readings.Add(new Reading
        {
            DeviceId = device,
            MessageId = Guid.NewGuid(),
            ObservedAt = observedAt,
            IngestedAt = DateTimeOffset.UtcNow,
            Data = $$"""{"powerW": {{powerW}}}""",
            Provenance = """{"origin": "synthetic"}""",
        });
        return await db.SaveChangesAsync(Ct);
    });
}
