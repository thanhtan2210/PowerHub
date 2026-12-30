# ADR 0017: Outbox Delivery per Destination

- Status: Accepted
- Accepted: 2026-11-01 by @thanhtan2210
- Date: 2026-10-19

## Context

ADR 0003 fixes the Outbox pattern and at-least-once delivery over internal HTTP but not how a publisher tracks delivery when one event has several consumers, how replicas share the work, or what happens to events produced before a consumer exists. Device Service has been writing Outbox records since its first release, and Telemetry, their first consumer, does not exist yet. Notification will consume the same events later.

## Decision

1. **`outbox_messages` is the publisher's event log.** A row holds the complete versioned envelope and is written in the business transaction, as before. It carries no delivery state.
2. **Delivery state is kept per destination** in `outbox_deliveries`, keyed by destination and event id: attempts, next attempt time, lease expiry, delivery time, dead-letter time, and the last error.
3. **Destinations are configuration.** Each names the receiving service's internal base URL, the token audience (ADR 0015), and the event types it subscribes to. The relay creates delivery rows for every matching event that has none, oldest first. A destination added later therefore receives the full history still retained in the log.
4. **Replicas share work through leases, and destinations are served independently.** Each pass handles every destination concurrently, so a slow one cannot hold up the others. A relay claims a destination's due rows with `FOR UPDATE SKIP LOCKED` and sets a lease expiry in the same transaction, then delivers outside it. It starts a delivery only if the lease can cover the longest time that delivery can take, twice the request timeout, and hands back what it did not attempt. A row whose lease still expires, after a crash, is claimed again, which can deliver an event twice; consumers already deduplicate on `eventId`.
5. **Each event is a `POST` of its envelope to `<destination>/internal/v1/events`** with a service token, a request timeout, and W3C trace context that continues the trace of the change that produced the event, stored with the Outbox row. A `2xx` response marks the delivery done.
6. **Failures are classified by what they say about the event.**
   - The destination is unavailable: a network error, a failed token request, or `401`, `403`, `404`, `405`, `408`, `429`, `502`, `503`, `504`. This says nothing about the event, so it costs no attempt. The replica stops the pass for that destination and pauses it, exponentially with jitter from 1 second up to 10 minutes, then probes with one event.
   - The event is rejected: `400`, `410`, `413`, `415`, `422`. It cannot succeed on retry and dead-letters at once.
   - Any other response counts as an attempt and backs off the same way per delivery; the delivery dead-letters after 20 attempts, about two hours of retrying.
7. **Dead-lettered deliveries stay in the table** for an operator to inspect and, after the cause is fixed, to reset. Backlog size, oldest pending age, deliveries, failures, and dead letters are exported as metrics.

## Consequences

- Adding a consumer is a configuration change, and it starts from a complete history without a separate backfill.
- Events produced before this change, and before Telemetry exists, are delivered once Telemetry is configured.
- Ordering is per attempt, not guaranteed: a retried event can arrive after a later one. Device events carry `subjectRevision`, and consumers that care about order compare it, as the integration event contract states.
- An outage of any length does not dead-letter events, so a misconfigured destination shows up as growing backlog age rather than as dead letters. Detecting such an incident therefore depends on an alert on `powerhub.outbox.oldest_pending_age`; the rule is in [`deploy/observability/alerts.yaml`](../../deploy/observability/alerts.yaml) together with one for a missing metric. It is evaluated only where a Prometheus loads it, today the optional Compose profile, and it notifies nobody until an Alertmanager or hosted equivalent is attached.
- Pause state is held per replica in memory, so each replica probes separately and a restart probes at once. This costs a few extra requests and needs no new table.
- Retention of the log needs a policy before production (INT-010); until then it grows with every change.
- An unknown destination in a delivery row, for example after one is removed from configuration, is left untouched rather than failed.

## Alternatives considered

- **One Outbox row per destination, written in the business transaction:** simpler to deliver, but the writer must know every consumer, and a consumer added later never receives earlier events.
- **Delivery state on the Outbox row:** sufficient for exactly one consumer, which is not the event catalogue.
- **A message broker:** deferred by ADR 0003.

## Review triggers

Review when the fan-out query or the log size measurably slows delivery, when a consumer needs strict ordering, or when replay must be self-service.
