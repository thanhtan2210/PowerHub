using System.Net.Http.Json;
using System.Text.Json;
using Json.Schema;
using Microsoft.EntityFrameworkCore;

namespace PowerHub.Device.Tests;

/// <summary>Holds the events the service really writes to the published schemas (contracts/events).</summary>
public sealed class EventContractTests(DeviceApp app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_event_of_a_device_lifecycle_satisfies_its_published_schema()
    {
        using var client = app.ClientFor(Guid.NewGuid());
        var created = await client.PostAsJsonAsync("/api/v1/devices", new { name = "Heater", kind = "plug" }, Ct);
        created.EnsureSuccessStatusCode();
        var deviceId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("device").GetProperty("id").GetGuid();
        var path = new Uri($"/api/v1/devices/{deviceId}", UriKind.Relative);
        using var rename = new HttpRequestMessage(HttpMethod.Patch, path) { Content = JsonContent.Create(new { name = "Boiler" }) };
        rename.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        (await client.SendAsync(rename, Ct)).EnsureSuccessStatusCode();
        (await client.DeleteAsync(path, Ct)).EnsureSuccessStatusCode();

        var events = await app.WithDbAsync(db => db.Outbox
            .Where(message => message.Subject == $"device/{deviceId}")
            .OrderBy(message => message.Id)
            .ToListAsync(Ct));

        Assert.Equal(3, events.Count);
        Assert.All(events, message =>
        {
            using var payload = JsonDocument.Parse(message.Payload);
            var result = Schemas.Value[message.EventType].Evaluate(payload.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            Assert.True(result.IsValid, $"{message.EventType}: {JsonSerializer.Serialize(result)}\n{message.Payload}");
        });
    }

    // Loaded once, envelope first: the event schemas refer to it by its $id.
    private static readonly Lazy<Dictionary<string, JsonSchema>> Schemas = new(() =>
        Directory.GetFiles(Path.Combine(RepositoryRoot(), "contracts", "events"), "*.schema.json")
            .OrderBy(path => Path.GetFileName(path).StartsWith("envelope.", StringComparison.Ordinal) ? 0 : 1)
            .ToDictionary(
                path => Path.GetFileName(path).Replace(".schema.json", "", StringComparison.Ordinal),
                path => JsonSchema.FromFile(path)));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PowerHub.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
