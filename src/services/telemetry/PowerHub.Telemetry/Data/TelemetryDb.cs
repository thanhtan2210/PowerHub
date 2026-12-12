using Microsoft.EntityFrameworkCore;

namespace PowerHub.Telemetry.Data;

public sealed class TelemetryDb(DbContextOptions<TelemetryDb> options) : DbContext(options);
