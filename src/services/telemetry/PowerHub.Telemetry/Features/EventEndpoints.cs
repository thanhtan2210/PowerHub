using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PowerHub.ServiceDefaults;
using PowerHub.Telemetry.Data;

namespace PowerHub.Telemetry.Features;

/// <summary>The events this service consumes (contracts/events).</summary>
public abstract record DeviceEvent(Guid EventId, string EventType, Guid DeviceId)
{
    public const string Producer = "device-service";
    public const string RegisteredType = "device.registered.v1";
    public const string RemovedType = "device.removed.v1";

    /// <summary>Reads an envelope, or returns null when it is not an event this service can apply.</summary>
    public static DeviceEvent? Parse(JsonElement envelope)
    {
        if (envelope.ValueKind != JsonValueKind.Object
            || Id(envelope, "eventId") is not { } eventId
            || Text(envelope, "producer") != Producer
            || !envelope.TryGetProperty("schemaVersion", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1
            || !Time(envelope, "occurredAt", out var occurredAt)
            || !envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || Id(data, "deviceId") is not { } deviceId)
        {
            return null;
        }

        return Text(envelope, "eventType") switch
        {
            RegisteredType when Id(data, "ownerUserId") is { } owner => new Registered(eventId, deviceId, owner),
            RemovedType => new Removed(eventId, deviceId, occurredAt),
            _ => null,
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Guid? Id(JsonElement element, string name) =>
        Guid.TryParseExact(Text(element, name), "D", out var id) ? id : null;

    private static bool Time(JsonElement element, string name, out DateTimeOffset time)
    {
        time = default;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out time))
        {
            return false;
        }

        time = time.ToUniversalTime();
        return true;
    }

    public sealed record Registered(Guid EventId, Guid DeviceId, Guid OwnerUserId) : DeviceEvent(EventId, RegisteredType, DeviceId);

    public sealed record Removed(Guid EventId, Guid DeviceId, DateTimeOffset OccurredAt) : DeviceEvent(EventId, RemovedType, DeviceId);
}

/// <summary>
/// Receives integration events from the Device Service relay (ADR 0017). Internal: absent
/// from the public contract and never routed by the gateway or ingress (INT-007).
/// </summary>
public static class EventEndpoints
{
    private const int MaxBodyBytes = 64 * 1024;

    public static void MapEventEndpoints(this IEndpointRouteBuilder app) =>
        app.MapPost("/internal/v1/events", Receive)
            .RequireAuthorization(AuthOptions.ServiceScheme)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ExcludeFromDescription();

    /// <summary>
    /// Answers success only after the Inbox record and the projection commit together
    /// (INT-011). 400 tells the relay that repeating this event cannot help.
    /// </summary>
    private static async Task<Results<NoContent, BadRequest>> Receive(
        JsonElement envelope, TelemetryDb db, TimeProvider time, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (DeviceEvent.Parse(envelope) is not { } received)
        {
            loggers.CreateLogger(typeof(EventEndpoints)).LogWarning("Rejected an integration event this service cannot apply");
            return TypedResults.BadRequest();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // A concurrent delivery of the same event waits here for the first one to commit.
        var first = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO inbox_messages (event_id, event_type, received_at)
            VALUES ({received.EventId}, {received.EventType}, {time.GetUtcNow()})
            ON CONFLICT DO NOTHING
            """,
            cancellationToken) == 1;

        if (first)
        {
            await ApplyAsync(db, received, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    /// <summary>Order independent: the relay may deliver a removal before the registration it retries.</summary>
    private static async Task ApplyAsync(TelemetryDb db, DeviceEvent received, CancellationToken cancellationToken)
    {
        switch (received)
        {
            case DeviceEvent.Registered registered:
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO device_references (id) VALUES ({registered.DeviceId}) ON CONFLICT DO NOTHING",
                    cancellationToken);
                await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO device_access (device_id, user_id, permission)
                    VALUES ({registered.DeviceId}, {registered.OwnerUserId}, {(int)DevicePermission.Manage})
                    ON CONFLICT DO NOTHING
                    """,
                    cancellationToken);
                break;

            case DeviceEvent.Removed removed:
                await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO device_references (id, removed_at) VALUES ({removed.DeviceId}, {removed.OccurredAt})
                    ON CONFLICT (id) DO UPDATE SET removed_at = EXCLUDED.removed_at
                    """,
                    cancellationToken);
                break;
        }
    }
}
