using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using PowerHub.Telemetry.Data;

namespace PowerHub.Telemetry.Features;

public sealed class TelemetryMetrics : IDisposable
{
    public const string MeterName = "PowerHub.Telemetry";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _accepted;
    private readonly Counter<long> _duplicate;
    private readonly Counter<long> _rejected;
    private int _connected;

    public TelemetryMetrics()
    {
        _accepted = _meter.CreateCounter<long>("powerhub.telemetry.accepted", description: "Messages stored as a new reading.");
        _duplicate = _meter.CreateCounter<long>("powerhub.telemetry.duplicate", description: "Messages whose id was already stored.");
        _rejected = _meter.CreateCounter<long>("powerhub.telemetry.rejected", description: "Messages refused, by reason.");
        _meter.CreateObservableGauge("powerhub.mqtt.connected", () => _connected, description: "1 while connected to the broker.");
    }

    public void Accepted() => _accepted.Add(1);

    public void Duplicate() => _duplicate.Add(1);

    public void Rejected(string reason) => _rejected.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void Connected(bool connected) => _connected = connected ? 1 : 0;

    public void Dispose() => _meter.Dispose();
}

/// <summary>What happened to one message. <paramref name="Rejection"/> is set only when it was refused.</summary>
public sealed record IngestResult(bool Stored, string? Rejection);

/// <summary>
/// Validates one device message and stores it once. A refused message is counted and
/// dropped (FR-TEL-005); only an infrastructure failure throws, so the caller can retry.
/// </summary>
public sealed class TelemetryIngestor(IServiceScopeFactory scopes, TelemetryMetrics metrics, TimeProvider time)
{
    /// <summary>How far ahead of this service a device clock may run.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public async Task<IngestResult> IngestAsync(string topic, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var (message, rejection) = TelemetryMessage.Parse(payload);
        if (message is null)
        {
            return Reject(rejection!);
        }

        // The broker let only this device publish to its topic, so the topic is the authenticated identity.
        if (topic != $"powerhub/v1/devices/{message.DeviceId:D}/telemetry")
        {
            return Reject(Rejections.DeviceMismatch);
        }

        var now = time.GetUtcNow();
        if (message.ObservedAt > now + MaxClockSkew)
        {
            return Reject(Rejections.ObservedInFuture);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TelemetryDb>();
        if (!await db.Devices.AnyAsync(device => device.Id == message.DeviceId && device.RemovedAt == null, cancellationToken))
        {
            return Reject(Rejections.UnknownDevice);
        }

        var stored = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO readings (device_id, message_id, observed_at, ingested_at, data, provenance)
            VALUES ({message.DeviceId}, {message.MessageId}, {message.ObservedAt}, {now}, {message.Data}::jsonb, {message.Provenance}::jsonb)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken) == 1;

        if (stored)
        {
            metrics.Accepted();
        }
        else
        {
            metrics.Duplicate();
        }

        return new IngestResult(stored, null);
    }

    private IngestResult Reject(string reason)
    {
        metrics.Rejected(reason);
        return new IngestResult(false, reason);
    }
}
