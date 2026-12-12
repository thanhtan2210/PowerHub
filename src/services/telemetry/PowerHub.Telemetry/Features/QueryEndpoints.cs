using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PowerHub.Telemetry.Data;

namespace PowerHub.Telemetry.Features;

public sealed record MeasurementValue(string Name, string Unit, double Value);

/// <summary>Times are null and the list is empty until the device has sent something.</summary>
public sealed record LatestReadingResponse(
    DateTimeOffset? ObservedAt, DateTimeOffset? IngestedAt, bool IsStale, IReadOnlyList<MeasurementValue> Measurements);

/// <summary>One interval that has readings. An interval without any is absent, never zero.</summary>
public sealed record SeriesPoint(DateTimeOffset At, double Average, double Minimum, double Maximum, long Count);

public sealed record SeriesResponse(
    string Measurement, string Unit, string Interval, DateTimeOffset From, DateTimeOffset To, IReadOnlyList<SeriesPoint> Points);

public static class QueryEndpoints
{
    /// <summary>Longer than the ten-minute cadence of the slowest supported source.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    private const int MaxPoints = 1000;
    private static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);

    /// <summary>Days are UTC days.</summary>
    private static readonly Dictionary<string, TimeSpan> Intervals = new(StringComparer.Ordinal)
    {
        ["5m"] = TimeSpan.FromMinutes(5),
        ["1h"] = TimeSpan.FromHours(1),
        ["1d"] = TimeSpan.FromDays(1),
    };

    public static void MapQueryEndpoints(this IEndpointRouteBuilder app)
    {
        var device = app.MapGroup("/api/v1/telemetry/devices/{deviceId:guid}").WithTags("Telemetry").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        device.MapGet("/latest", Latest).WithName("GetLatestReading");
        device.MapGet("/readings", Series).WithName("GetReadings");
    }

    private static async Task<Results<Ok<LatestReadingResponse>, ProblemHttpResult>> Latest(
        Guid deviceId, ClaimsPrincipal user, TelemetryDb db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await MayViewAsync(db, deviceId, user, cancellationToken))
        {
            return NotFound();
        }

        var latest = await db.Readings.AsNoTracking()
            .Where(reading => reading.DeviceId == deviceId)
            .OrderByDescending(reading => reading.ObservedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return TypedResults.Ok(new LatestReadingResponse(null, null, true, []));
        }

        using var data = JsonDocument.Parse(latest.Data);
        return TypedResults.Ok(new LatestReadingResponse(
            latest.ObservedAt,
            latest.IngestedAt,
            time.GetUtcNow() - latest.ObservedAt > StaleAfter,
            [.. data.RootElement.EnumerateObject().Select(value => new MeasurementValue(value.Name, Measurement.All[value.Name].Unit, value.Value.GetDouble()))]));
    }

    private static async Task<Results<Ok<SeriesResponse>, ValidationProblem, ProblemHttpResult>> Series(
        Guid deviceId,
        string measurement,
        DateTimeOffset from,
        DateTimeOffset to,
        string interval,
        ClaimsPrincipal user,
        TelemetryDb db,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Measurement.All.TryGetValue(measurement, out var known))
        {
            errors["measurement"] = [$"Use one of: {string.Join(", ", Measurement.All.Keys)}."];
        }

        if (!Intervals.TryGetValue(interval, out var width))
        {
            errors["interval"] = [$"Use one of: {string.Join(", ", Intervals.Keys)}."];
        }

        if (to <= from || to - from > MaxRange)
        {
            errors["to"] = [$"Must be after 'from' by at most {MaxRange.TotalDays} days."];
        }
        else if (width > TimeSpan.Zero && (to - from) / width > MaxPoints)
        {
            errors["interval"] = [$"The range would return more than {MaxPoints} points. Use a longer interval."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (!await MayViewAsync(db, deviceId, user, cancellationToken))
        {
            return NotFound();
        }

        var (start, end) = (from.ToUniversalTime(), to.ToUniversalTime());
        var points = await db.Database.SqlQuery<SeriesPoint>(
            $"""
            SELECT date_bin({width}, observed_at, TIMESTAMPTZ '2000-01-01 00:00:00+00') AS at,
                   avg((data ->> {measurement})::float8) AS average,
                   min((data ->> {measurement})::float8) AS minimum,
                   max((data ->> {measurement})::float8) AS maximum,
                   count(*) AS count
            FROM readings
            WHERE device_id = {deviceId} AND observed_at >= {start} AND observed_at < {end} AND jsonb_exists(data, {measurement})
            GROUP BY 1
            """)
            .OrderBy(point => point.At)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new SeriesResponse(measurement, known!.Unit, interval, start, end, points));
    }

    /// <summary>Decided from the local projection, never by asking Device Service (FR-TEL-009).</summary>
    private static Task<bool> MayViewAsync(TelemetryDb db, Guid deviceId, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(user.FindFirstValue("sub")!);
        return db.Access.AnyAsync(
            access => access.DeviceId == deviceId
                && access.UserId == userId
                && access.Permission >= DevicePermission.View
                && db.Devices.Any(device => device.Id == deviceId && device.RemovedAt == null),
            cancellationToken);
    }

    /// <summary>Also the answer when the device belongs to someone else, so it never confirms that it exists.</summary>
    private static ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: 404, title: "The device was not found.", type: "https://docs.powerhub.example/problems/not-found");
}
