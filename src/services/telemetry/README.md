# Telemetry Service

Stores the measurements devices publish over MQTT and answers queries from users who may view the device. See [service boundaries](../../../docs/architecture/service-boundaries.md).

Not built: thresholds, reported state, retention and partitioning of old readings, and precomputed aggregates.

## API

The generated contract is [`contracts/openapi/telemetry.json`](../../../contracts/openapi/telemetry.json).

| Method | Path | Notes |
| --- | --- | --- |
| `GET` | `/api/v1/telemetry/devices/{deviceId}/latest` | Newest observation. `isStale` when it is older than 15 minutes |
| `GET` | `/api/v1/telemetry/devices/{deviceId}/readings` | `measurement`, `from`, `to`, `interval` (`5m`, `1h`, `1d`). Average, minimum, maximum, and count per interval; at most 31 days and 1,000 points |

An interval without readings is left out, never reported as zero. Without access, and for an unknown or removed device, the answer is the same `404`. Access is read from this service's own projection, so a query never calls Device Service.

## MQTT ingestion

The service signs in to the broker as `svc:telemetry` and consumes `powerhub/v1/devices/+/telemetry` as a shared subscription at QoS 1. A message is acknowledged only after it is stored or refused; a database failure is retried, not skipped. Validation follows the [MQTT contract](../../../docs/api/mqtt-contract.md). The primary key `(device_id, message_id)` makes a repeated message harmless.

| Metric | Meaning |
| --- | --- |
| `powerhub.telemetry.accepted`, `.duplicate` | Messages stored, and messages already stored |
| `powerhub.telemetry.rejected` | Messages refused, tagged by `reason` |
| `powerhub.mqtt.connected` | 1 while connected to the broker |

A device publishing before its registration event has arrived is refused as unknown. The relay normally delivers the event within seconds.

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
| `device_references` | Known devices and when they were removed. Projection of `device.registered.v1` and `device.removed.v1` |
| `device_access` | Who may read a device. Projection of `device.registered.v1` |
| `readings` | One row per message: observation and ingestion time, measurements, provenance. Indexed by device and observation time |

To rebuild the projections from the event log, clear them and then have the relay deliver everything again. Until it finishes, owners get `404` for their devices:

```sql
-- telemetry_db
TRUNCATE inbox_messages, device_access, device_references;
-- device_db
DELETE FROM outbox_deliveries WHERE destination = 'telemetry';
```

## Running

| Key | Purpose |
| --- | --- |
| `ConnectionStrings:TelemetryDb` | Npgsql connection string |
| `Auth:JwksUrl`, `Auth:Issuer` | Where to fetch Identity's signing keys, and the issuer to expect |
| `Mqtt:Host`, `Mqtt:Port` | Broker address. Without a host the consumer stays idle, as on staging today |
| `Mqtt:ClientId` | Broker session, unique per replica |
| `Mqtt:Username`, `Mqtt:Password` | Service identity at the broker |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Enables trace and metric export |

Run `dotnet PowerHub.Telemetry.dll migrate` as the migrator role before starting replicas; the service itself runs as `telemetry_svc`.

`tests/integration/telemetry-flow.sh` checks the whole path, from a simulated device to the public API, against the Compose stack.
