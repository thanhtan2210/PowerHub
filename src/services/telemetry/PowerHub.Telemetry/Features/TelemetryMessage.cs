using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerHub.Telemetry.Features;

/// <summary>Why a message was refused; also the <c>reason</c> tag of the rejection metric.</summary>
public static class Rejections
{
    public const string TooLarge = "too_large";
    public const string Malformed = "malformed";
    public const string UnsupportedVersion = "unsupported_version";
    public const string DeviceMismatch = "device_mismatch";
    public const string UnknownDevice = "unknown_device";
    public const string ObservedInFuture = "observed_in_future";
    public const string UnknownMeasurement = "unknown_measurement";
    public const string OutOfRange = "out_of_range";
}

/// <summary>A telemetry payload that satisfies contracts/mqtt/telemetry.v1.schema.json.</summary>
public sealed partial record TelemetryMessage(Guid MessageId, Guid DeviceId, DateTimeOffset ObservedAt, string Data, string Provenance)
{
    public const int MaxBytes = 16 * 1024;

    private const int MaxMeasurements = 32;
    private static readonly string[] Fields = ["schemaVersion", "messageId", "deviceId", "observedAt", "sequence", "data", "provenance"];
    private static readonly string[] ProvenanceFields = ["origin", "dataset", "sourceRow"];
    private static readonly string[] Origins = ["real_replay", "live_external", "synthetic"];

    /// <summary>Returns the message, or the reason it is refused.</summary>
    public static (TelemetryMessage? Message, string? Rejection) Parse(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length > MaxBytes)
        {
            return (null, Rejections.TooLarge);
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            return Read(document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that is not valid UTF-16, such as a lone surrogate.
            return (null, Rejections.Malformed);
        }
    }

    private static (TelemetryMessage? Message, string? Rejection) Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number)
        {
            return (null, Rejections.Malformed);
        }

        if (!version.TryGetInt32(out var number) || number != 1)
        {
            return (null, Rejections.UnsupportedVersion);
        }

        if (!HasOnly(root, Fields)
            || Id(root, "messageId") is not { } messageId
            || Id(root, "deviceId") is not { } deviceId
            || Text(root, "observedAt") is not { } observed || !UtcTime().IsMatch(observed)
            || !DateTimeOffset.TryParse(observed, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var observedAt)
            || !IsAbsentOrSequence(root)
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || data.GetPropertyCount() is 0 or > MaxMeasurements
            || !root.TryGetProperty("provenance", out var provenance) || !IsProvenance(provenance))
        {
            return (null, Rejections.Malformed);
        }

        foreach (var property in data.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Number)
            {
                return (null, Rejections.Malformed);
            }

            if (!Measurement.All.TryGetValue(property.Name, out var measurement))
            {
                return (null, Rejections.UnknownMeasurement);
            }

            if (!property.Value.TryGetDouble(out var value) || !(value >= measurement.Minimum && value <= measurement.Maximum))
            {
                return (null, Rejections.OutOfRange);
            }
        }

        return (new TelemetryMessage(messageId, deviceId, observedAt, data.GetRawText(), provenance.GetRawText()), null);
    }

    private static bool IsAbsentOrSequence(JsonElement root) =>
        !root.TryGetProperty("sequence", out var sequence)
        || (sequence.ValueKind == JsonValueKind.Number && sequence.TryGetInt64(out var value) && value >= 0);

    private static bool IsProvenance(JsonElement provenance) =>
        provenance.ValueKind == JsonValueKind.Object
        && HasOnly(provenance, ProvenanceFields)
        && Origins.Contains(Text(provenance, "origin"), StringComparer.Ordinal)
        && IsAbsentOrText(provenance, "dataset", 64)
        && IsAbsentOrText(provenance, "sourceRow", 128);

    // PostgreSQL cannot store U+0000 in jsonb, so it is refused here rather than failing on every retry.
    private static bool IsAbsentOrText(JsonElement element, string name, int maxLength) =>
        !element.TryGetProperty(name, out _)
        || (Text(element, name) is { Length: > 0 } text && text.Length <= maxLength && !text.Contains('\0', StringComparison.Ordinal));

    private static bool HasOnly(JsonElement element, string[] names) =>
        element.EnumerateObject().All(property => names.Contains(property.Name, StringComparer.Ordinal));

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Guid? Id(JsonElement element, string name) =>
        Text(element, name) is { } text && LowercaseUuid().IsMatch(text) ? Guid.ParseExact(text, "D") : null;

    [GeneratedRegex(@"^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LowercaseUuid();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,9})?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex UtcTime();
}
