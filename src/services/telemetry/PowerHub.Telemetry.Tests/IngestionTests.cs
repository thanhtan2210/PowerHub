using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PowerHub.Telemetry.Features;

namespace PowerHub.Telemetry.Tests;

public sealed class IngestionTests(TelemetryApp app)
{
    private static readonly string Examples = Path.Combine(Repository.Root, "contracts", "mqtt", "examples");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Files(string kind) =>
        [.. Directory.GetFiles(Path.Combine(Examples, kind), "telemetry.*.json").Select(path => Path.GetFileName(path))];

    [Theory]
    [MemberData(nameof(Files), "valid")]
    public void Published_valid_examples_are_read(string file) => Assert.NotNull(Parse("valid", file).Message);

    [Theory]
    [MemberData(nameof(Files), "invalid")]
    public void Published_invalid_examples_are_refused(string file) => Assert.NotNull(Parse("invalid", file).Rejection);

    [Fact]
    public async Task A_reading_keeps_both_times_its_values_and_its_origin()
    {
        var device = await app.AddDeviceAsync();
        var observedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var result = await IngestAsync(device, Payload(device, observedAt));

        Assert.Equal(new IngestResult(true, null), result);
        var reading = await app.WithDbAsync(db => db.Readings.SingleAsync(r => r.DeviceId == device, Ct));
        using var data = JsonDocument.Parse(reading.Data);
        using var provenance = JsonDocument.Parse(reading.Provenance);
        Assert.Equal(observedAt, reading.ObservedAt);
        Assert.True(reading.IngestedAt > observedAt);
        Assert.Equal(12.5, data.RootElement.GetProperty("powerW").GetDouble());
        Assert.Equal("synthetic", provenance.RootElement.GetProperty("origin").GetString());
    }

    [Fact]
    public async Task A_repeated_message_is_stored_once()
    {
        var device = await app.AddDeviceAsync();
        var payload = Payload(device);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => IngestAsync(device, payload)));

        Assert.Single(results, result => result.Stored);
        Assert.All(results, result => Assert.Null(result.Rejection));
        Assert.Equal(1, await CountAsync(device));
    }

    [Fact]
    public async Task Late_and_out_of_order_readings_are_kept()
    {
        var device = await app.AddDeviceAsync();
        foreach (var hoursAgo in new[] { 1, 48, 2 })
        {
            Assert.True((await IngestAsync(device, Payload(device, DateTimeOffset.UtcNow.AddHours(-hoursAgo)))).Stored);
        }

        Assert.Equal(3, await CountAsync(device));
    }

    [Fact]
    public async Task Unknown_and_removed_devices_are_refused()
    {
        var unknown = Guid.NewGuid();
        var removed = await app.AddDeviceAsync(removed: true);

        Assert.Equal(Rejections.UnknownDevice, (await IngestAsync(unknown, Payload(unknown))).Rejection);
        Assert.Equal(Rejections.UnknownDevice, (await IngestAsync(removed, Payload(removed))).Rejection);
    }

    [Fact]
    public async Task A_message_that_names_another_device_than_its_topic_is_refused()
    {
        var (sender, victim) = (await app.AddDeviceAsync(), await app.AddDeviceAsync());

        Assert.Equal(Rejections.DeviceMismatch, (await IngestAsync(sender, Payload(victim))).Rejection);
        Assert.Equal(0, await CountAsync(victim));
    }

    [Fact]
    public async Task Implausible_messages_are_refused_with_their_reason()
    {
        var device = await app.AddDeviceAsync();

        Assert.Equal(Rejections.ObservedInFuture, await RejectionAsync(Payload(device, DateTimeOffset.UtcNow.AddMinutes(10))));
        Assert.Equal(Rejections.OutOfRange, await RejectionAsync(Payload(device, data: new { powerW = -1 })));
        Assert.Equal(Rejections.UnknownMeasurement, await RejectionAsync(Payload(device, data: new { mood = 1 })));
        Assert.Equal(Rejections.Malformed, await RejectionAsync("not json"u8.ToArray()));
        Assert.Equal(Rejections.Malformed, await RejectionAsync(Payload(device, dataset: "a\0b")));
        Assert.Equal(Rejections.TooLarge, await RejectionAsync(new byte[TelemetryMessage.MaxBytes + 1]));
        Assert.Equal(0, await CountAsync(device));

        async Task<string?> RejectionAsync(byte[] payload) => (await IngestAsync(device, payload)).Rejection;
    }

    private static (TelemetryMessage? Message, string? Rejection) Parse(string kind, string file) =>
        TelemetryMessage.Parse(File.ReadAllBytes(Path.Combine(Examples, kind, file)));

    private static byte[] Payload(Guid device, DateTimeOffset? observedAt = null, object? data = null, string dataset = "test") =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            messageId = Guid.NewGuid(),
            deviceId = device,
            observedAt = (observedAt ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", null),
            data = data ?? new { powerW = 12.5 },
            provenance = new { origin = "synthetic", dataset },
        }));

    private Task<IngestResult> IngestAsync(Guid topicDevice, byte[] payload) =>
        app.Services.GetRequiredService<TelemetryIngestor>().IngestAsync($"powerhub/v1/devices/{topicDevice}/telemetry", payload, Ct);

    private Task<int> CountAsync(Guid device) => app.WithDbAsync(db => db.Readings.CountAsync(r => r.DeviceId == device, Ct));
}
