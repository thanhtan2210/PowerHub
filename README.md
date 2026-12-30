# PowerHub

PowerHub lets a household see how much power its devices use, and makes sure that only the owner can see it.

There is no public demo. The screenshot shows measured data from a public dataset, replayed by a simulated device.

![Power history of one device over 24 hours](docs/images/device-power.png)

## Problem, Approach, Results

**Problem.** Energy meters send small messages all day over connections that drop, repeat messages, and deliver them late. Each reading must be kept exactly once and shown only to its owner.

**Approach.** A device signs in to an MQTT broker with its own credential. Three services, each with its own database, handle accounts, devices, and measurements. They share no tables: Device Service tells Telemetry Service about new and removed devices through an Outbox, so nothing is lost when a service is away.

**Results.** In a replay with injected faults, all 282 unique valid readings were stored once, although 300 messages were sent. Another user's request for the same device gets `404`.

## Results

Produced by [`tests/integration/telemetry-flow.sh`](tests/integration/telemetry-flow.sh) and saved in [`reports/simulator-run.json`](reports/simulator-run.json):

| Replay of 288 source rows | Count |
| --- | --- |
| Left out on purpose, to make gaps | 6 |
| Unique valid readings sent | 282 |
| Extra messages: duplicates / malformed | 10 / 8 |
| Messages sent / acknowledged by the broker | 300 / 300 |
| Readings stored | 282 |

The connection was also cut twice and 12 readings arrived late. The same script fails unless:

- repeating the run stores nothing new;
- the owner can read the data, another user gets `404`, and a request without a token gets `401`;
- after Telemetry Service has been stopped, the registration and the 288 readings sent meanwhile all arrive.

These are correctness checks on one device, not a load test.

## How It Works

```text
Simulator -> MQTT broker -> Telemetry Service -> PostgreSQL -> HTTP API -> Web app
                 |                  ^
            may it connect?         | device registered / removed (Outbox)
                 +--> Device Service
```

| Concern | Technology |
| --- | --- |
| Services | ASP.NET Core (.NET 10): [Identity](src/services/identity/README.md), [Device](src/services/device/README.md), [Telemetry](src/services/telemetry/README.md) |
| Storage | PostgreSQL, one database and role per service |
| Device messages | MQTT (Mosquitto) |
| Web app | React and TypeScript |
| Running it | Docker Compose locally, Kubernetes on an interim staging cluster |
| Monitoring | OpenTelemetry, with Prometheus alert rules |

The reasons behind the design are in the [architecture decisions](docs/adr/README.md).

## How to Run

Docker is the only prerequisite.

```sh
cd deploy/compose
cp .env.example .env
docker compose up --build
```

Open <http://localhost:8080> and register. The confirmation email appears at <http://localhost:8025>. Add a device, then replay data into it with the [simulator](tools/device-simulator/README.md), which needs the .NET SDK.

<details>
<summary>Administrator account, tests, and alerts</summary>

Create an administrator, from `deploy/compose`:

```sh
docker compose exec -e POWERHUB_ADMIN_PASSWORD='<at least 12 characters>' identity \
  dotnet PowerHub.Identity.dll create-admin admin@example.test
```

Run the backend tests without installing an SDK, from the repository root:

```sh
POWERHUB_DOCKER_NETWORK=powerhub_default \
POWERHUB_TEST_POSTGRES="Host=postgres;Username=postgres;Password=postgres_local" \
  scripts/dotnet.sh test --solution PowerHub.slnx
```

Evaluate the [alert rules](deploy/observability/alerts.yaml) against the running stack: set `OTEL_EXPORTER_OTLP_ENDPOINT` in `.env` as its comment says, then run `docker compose --profile observability up -d` and open <http://localhost:9090/alerts>.

</details>

## Limitations

- **No real hardware.** The data was measured in one Belgian house and replayed by software. This says nothing about sensors, firmware, radio, or electrical safety.
- **Scope stops at Telemetry.** Notification, thresholds, device commands, schedules, and device sharing are not built. The requirements and target architecture in `docs/` still describe them.
- **Telemetry runs on Compose only.** The staging cluster has no MQTT broker yet, so nothing is ingested there. Phases 1 and 2 also lack some [staging evidence](docs/operations/staging-evidence.md).
- **A broker restart can lose messages** that Telemetry Service has not received yet, because the broker keeps its queue in memory.
- **Readings are never deleted.** Retention and partitioning are open, and throughput has not been measured.
- **Alerts notify nobody.** Prometheus shows them; no Alertmanager is attached.

## Repository and Documentation

| Path | Content |
| --- | --- |
| `src/services/` | The three services and their tests |
| `src/building-blocks/` | Shared logging, OpenTelemetry, Problem Details, health, and token verification |
| `src/frontend/` | Web application |
| `tools/device-simulator/` | [Simulator](tools/device-simulator/README.md) and its fixture |
| `contracts/` | OpenAPI documents, and schemas for [MQTT messages](contracts/mqtt/README.md) and events |
| `tests/` | Contract tests and the end-to-end checks |
| `deploy/` | Compose, [Kubernetes](deploy/kubernetes/README.md), and alert rules |
| `docs/` | [Documentation portal](docs/README.md): requirements, architecture, decisions, runbooks |
| `legacy/` | The [original prototype](docs/product/legacy-prototype-gallery.md). Not built or deployed |

The [backlog](docs/roadmap/backlog.md) lists the open work and the [traceability register](docs/requirements/traceability-register.csv) records which requirements have evidence. Changes follow the [delivery conventions](docs/roadmap/delivery-conventions.md).
