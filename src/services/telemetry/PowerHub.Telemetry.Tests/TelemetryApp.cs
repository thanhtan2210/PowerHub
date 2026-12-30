using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using PowerHub.Telemetry.Data;

[assembly: AssemblyFixture(typeof(PowerHub.Telemetry.Tests.TelemetryApp))]

namespace PowerHub.Telemetry.Tests;

/// <summary>
/// Boots the real service against a throwaway PostgreSQL database. The fixture plays the
/// role of Identity Service: it owns a signing key and publishes only the public half.
/// </summary>
public sealed class TelemetryApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Issuer = "https://identity.test";

    private readonly string _server =
        Environment.GetEnvironmentVariable("POWERHUB_TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private readonly string _database = $"telemetry_test_{Guid.NewGuid():N}";
    private readonly ECDsa _identityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public async ValueTask InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TelemetryDb>().Database.MigrateAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _identityKey.Dispose();

        await using var connection = new NpgsqlConnection(_server);
        await connection.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", connection);
        await drop.ExecuteNonQueryAsync();
    }

    public async Task<T> WithDbAsync<T>(Func<TelemetryDb, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TelemetryDb>());
    }

    /// <summary>Puts a device in the projection, as if its events had arrived.</summary>
    public Task<Guid> AddDeviceAsync(Guid? owner = null, bool removed = false) => WithDbAsync(async db =>
    {
        var device = Guid.NewGuid();
        db.Devices.Add(new DeviceReference { Id = device, RemovedAt = removed ? DateTimeOffset.UtcNow : null });
        db.Access.Add(new DeviceAccess { DeviceId = device, UserId = owner ?? Guid.NewGuid(), Permission = DevicePermission.Manage });
        await db.SaveChangesAsync();
        return device;
    });

    /// <summary>A client authenticated with a token Identity would sign.</summary>
    public HttpClient ClientWith(string subject, string audience)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(subject, audience));
        return client;
    }

    /// <summary>A client holding a service token, as the Device Service relay does (ADR 0015).</summary>
    public HttpClient ServiceClient(string clientId = "device-service", string audience = "telemetry-service")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(clientId, audience, clientId));
        return client;
    }

    public string Token(string subject, string audience, string? clientId = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = clientId is null
                ? new Dictionary<string, object> { ["sub"] = subject }
                : new Dictionary<string, object> { ["sub"] = subject, ["client_id"] = clientId },
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(_identityKey) { KeyId = "test-key" }, SecurityAlgorithms.EcdsaSha256),
        });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:TelemetryDb", $"{_server};Database={_database}");
        builder.UseSetting("Auth:JwksUrl", "https://identity.test/.well-known/jwks.json");
        builder.UseSetting("Auth:Issuer", Issuer);

        // Stands in for the JWKS download: the service receives the public key only.
        var published = new OpenIdConnectConfiguration();
        published.SigningKeys.Add(new ECDsaSecurityKey(ECDsa.Create(_identityKey.ExportParameters(includePrivateParameters: false))) { KeyId = "test-key" });
        builder.ConfigureServices(services => services.PostConfigureAll<JwtBearerOptions>(
            options => options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(published)));
    }
}
