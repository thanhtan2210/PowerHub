# Integration Event Schemas

Machine-readable form of the [integration event contract](../../docs/api/integration-events.md). `envelope.v1` holds the fields of every event; each event type has a schema that adds its own `data`.

| Schema | Producer | Emitted today |
| --- | --- | --- |
| [device.registered.v1](device.registered.v1.schema.json) | Device | Yes |
| [device.metadata-changed.v1](device.metadata-changed.v1.schema.json) | Device | Yes |
| [device.removed.v1](device.removed.v1.schema.json) | Device | Yes |
| [device.access-granted.v1](device.access-granted.v1.schema.json) | Device | No: sharing endpoints do not exist yet |
| [device.access-revoked.v1](device.access-revoked.v1.schema.json) | Device | No: sharing endpoints do not exist yet |
| [identity.user-deleted.v1](identity.user-deleted.v1.schema.json) | Identity | No: Identity has no Outbox yet |

`examples/valid` must be accepted and `examples/invalid` must be rejected; `tests/contract` enforces both. An example file is matched to the schema whose name its file name starts with. `PowerHub.Device.Tests` also validates the events the service really writes.

`causationId` and `tenantId` are optional and not set by any producer: Device events come from user requests, so they have no parent message, and no household boundary exists to name.

Adding an optional field is compatible. Removing a field, making an optional field required, or changing meaning requires a new event type version and a new file.
