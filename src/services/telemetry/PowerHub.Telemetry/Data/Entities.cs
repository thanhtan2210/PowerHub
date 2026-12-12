namespace PowerHub.Telemetry.Data;

/// <summary>An integration event already applied; its id makes a repeated delivery harmless (INT-003).</summary>
public sealed class InboxMessage
{
    public Guid EventId { get; set; }

    public string EventType { get; set; } = "";

    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>
/// Projection of a Device Service device, from <c>device.registered.v1</c> and
/// <c>device.removed.v1</c>. Removal is final, so it wins whichever event arrives first.
/// </summary>
public sealed class DeviceReference
{
    public Guid Id { get; set; }

    public DateTimeOffset? RemovedAt { get; set; }
}

/// <summary>Same order and values as in Device Service: a higher value includes the lower ones.</summary>
public enum DevicePermission
{
    View = 1,
    Control = 2,
    Manage = 3,
}

/// <summary>Who may read a device's telemetry. Projection from <c>device.registered.v1</c>.</summary>
public sealed class DeviceAccess
{
    public Guid DeviceId { get; set; }

    /// <summary>Opaque Identity Service user id.</summary>
    public Guid UserId { get; set; }

    public DevicePermission Permission { get; set; }
}

/// <summary>
/// One accepted telemetry message. The key is the message identity, so a repeated message
/// cannot become a second reading (FR-TEL-003). There is no foreign key to the device
/// projection, which can be cleared and rebuilt without touching measurements.
/// </summary>
public sealed class Reading
{
    public Guid DeviceId { get; set; }

    public Guid MessageId { get; set; }

    /// <summary>When the device says it measured; never trusted as the time of arrival.</summary>
    public DateTimeOffset ObservedAt { get; set; }

    /// <summary>When this service accepted the message.</summary>
    public DateTimeOffset IngestedAt { get; set; }

    /// <summary>Measurements by name, with the unit as suffix: <c>{"powerW": 742.5}</c>.</summary>
    public string Data { get; set; } = "";

    /// <summary>Where the values come from, for example a dataset replay.</summary>
    public string Provenance { get; set; } = "";
}
