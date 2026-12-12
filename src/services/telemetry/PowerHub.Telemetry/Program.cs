using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PowerHub.ServiceDefaults;
using PowerHub.Telemetry.Data;
using PowerHub.Telemetry.Features;

var builder = WebApplication.CreateBuilder(args);

// The build-time OpenAPI generator starts the host without real configuration.
var generatingOpenApi = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

builder.AddPowerHubServiceDefaults("telemetry-service", tracing => tracing.AddNpgsql(), metrics => metrics.AddMeter("Npgsql").AddMeter(TelemetryMetrics.MeterName));
builder.AddPowerHubJwtBearer(validateOnStart: !generatingOpenApi);
builder.AddPowerHubServiceBearer(audience: "telemetry-service", callerClientId: DeviceEvent.Producer);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TelemetryMetrics>();
builder.Services.AddSingleton<TelemetryIngestor>();
builder.Services.AddOptions<MqttOptions>()
    .BindConfiguration(MqttOptions.Section)
    .ValidateDataAnnotations()
    .Validate(MqttOptions.IsComplete, "Mqtt needs ClientId, Username, and Password when Host is set.")
    .ValidateOnStart();
builder.Services.AddHostedService<MqttConsumer>();

builder.Services.AddDbContext<TelemetryDb>(options => options
    .UseNpgsql(builder.Configuration.GetConnectionString("TelemetryDb"))
    .UseSnakeCaseNamingConvention());
builder.Services.AddHealthChecks().AddDbContextCheck<TelemetryDb>(tags: [ServiceDefaultsExtensions.ReadyTag]);

// Strict numbers keep the published contract free of "integer or string" unions.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict);
builder.Services.AddValidation();
builder.Services.AddOpenApi();

var app = builder.Build();

// Run as a release step or Kubernetes Job, never by serving replicas (INF-MIG-002).
if (args is ["migrate"])
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TelemetryDb>().Database.MigrateAsync();
    return 0;
}

app.UsePowerHubErrorHandling();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    await next(context);
});
app.UseAuthentication();
app.UseAuthorization();

app.MapPowerHubHealthEndpoints();
app.MapEventEndpoints();
app.MapQueryEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

await app.RunAsync();
return 0;

public partial class Program;
