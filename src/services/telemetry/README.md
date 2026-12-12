# Telemetry Service

Will ingest device messages and answer authorised telemetry queries. See [service boundaries](../../../docs/architecture/service-boundaries.md).

## Events

`POST /internal/v1/events` receives integration events from the Device Service relay ([ADR 0017](../../../docs/adr/0017-outbox-delivery.md)). It accepts only a service token for the audience `telemetry-service` issued to `device-service` ([ADR 0015](../../../docs/adr/0015-service-client-credentials.md)), and is never routed by the gateway or ingress.

| Event | Effect |
| --- | --- |
| `device.registered.v1` | The device is known and its owner may read it |
| `device.removed.v1` | The device is removed, whichever event arrives first |

Any other event answers `400`, which the relay dead-letters. `device.access-granted.v1` and `device.access-revoked.v1` are not consumed because Device Service cannot share a device yet. The Inbox record and the projection commit together, so a repeated event has no second effect.

## Database

`telemetry_db`, snake_case, migrations in `PowerHub.Telemetry/Data/Migrations`.

| Table | Purpose |
| --- | --- |
| `inbox_messages` | Ids of the events already applied |
| `device_references` | Known devices and when they were removed. Projection of Device Service |
| `device_access` | Who may read a device. Projection of Device Service |

To rebuild the projections from the event log, clear them and then have the relay deliver everything again. Until it finishes, owners get `404` for their devices:

```sql
-- telemetry_db
TRUNCATE inbox_messages, device_access, device_references;
-- device_db
DELETE FROM outbox_deliveries WHERE destination = 'telemetry';
```

## Running

Configuration: `ConnectionStrings__TelemetryDb`, `Auth__JwksUrl`, `Auth__Issuer`. Run `dotnet PowerHub.Telemetry.dll migrate` as the migrator role before starting replicas; the service itself runs as `telemetry_svc`.
