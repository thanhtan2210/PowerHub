# Telemetry Service

Will ingest device messages and answer authorised telemetry queries. See [service boundaries](../../../docs/architecture/service-boundaries.md).

## Running

Configuration: `ConnectionStrings__TelemetryDb`, `Auth__JwksUrl`, `Auth__Issuer`. Run `dotnet PowerHub.Telemetry.dll migrate` as the migrator role before starting replicas; the service itself runs as `telemetry_svc`.

Database: `telemetry_db`, snake_case, migrations in `PowerHub.Telemetry/Data/Migrations`.
