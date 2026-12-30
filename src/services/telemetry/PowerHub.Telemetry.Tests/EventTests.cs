using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PowerHub.Telemetry.Data;

namespace PowerHub.Telemetry.Tests;

public sealed class EventTests(TelemetryApp app)
{
    private static readonly Uri Events = new("/internal/v1/events", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registration_gives_the_owner_access()
    {
        var (device, owner) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(Registered(device, owner)));

        var access = await app.WithDbAsync(db => db.Access.SingleAsync(a => a.DeviceId == device, Ct));
        Assert.Equal(owner, access.UserId);
        Assert.Equal(DevicePermission.Manage, access.Permission);
    }

    [Fact]
    public async Task A_repeated_event_succeeds_without_a_second_effect()
    {
        var (device, eventId) = (Guid.NewGuid(), Guid.NewGuid());
        var message = Registered(device, Guid.NewGuid(), eventId);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(message)));

        Assert.All(answers, status => Assert.Equal(HttpStatusCode.NoContent, status));
        Assert.Equal(1, await app.WithDbAsync(db => db.Inbox.CountAsync(i => i.EventId == eventId, Ct)));
        Assert.Equal(1, await app.WithDbAsync(db => db.Access.CountAsync(a => a.DeviceId == device, Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_removed_device_stays_removed_in_either_order(bool removalFirst)
    {
        var device = Guid.NewGuid();
        object[] messages = [Registered(device, Guid.NewGuid()), Removed(device)];
        foreach (var message in removalFirst ? messages.Reverse() : messages)
        {
            Assert.Equal(HttpStatusCode.NoContent, await SendAsync(message));
        }

        var reference = await app.WithDbAsync(db => db.Devices.SingleAsync(d => d.Id == device, Ct));
        Assert.NotNull(reference.RemovedAt);
    }

    [Fact]
    public async Task Published_examples_are_accepted_or_rejected_as_labelled()
    {
        foreach (var type in new[] { "device.registered.v1", "device.removed.v1" })
        {
            Assert.Equal(HttpStatusCode.NoContent, await SendFileAsync($"valid/{type}.minimal.json"));
            Assert.Equal(HttpStatusCode.BadRequest, await SendFileAsync($"invalid/{type}.incomplete-data.json"));
        }

        Assert.Equal(HttpStatusCode.BadRequest, await SendFileAsync("invalid/envelope.v1.missing-event-id.json"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendFileAsync("valid/identity.user-deleted.v1.minimal.json"));
    }

    [Fact]
    public async Task Only_a_device_service_token_for_this_service_is_accepted()
    {
        var message = Registered(Guid.NewGuid(), Guid.NewGuid());

        using var anonymous = app.CreateClient();
        using var user = app.ClientWith(Guid.NewGuid().ToString(), "powerhub-api");
        using var otherAudience = app.ServiceClient(audience: "notification-service");
        using var otherCaller = app.ServiceClient(clientId: "notification-service");

        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(anonymous, message));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(user, message));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(otherAudience, message));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(otherCaller, message));
    }

    private static object Registered(Guid device, Guid owner, Guid? eventId = null) =>
        Envelope("device.registered.v1", device, new { deviceId = device, ownerUserId = owner, kind = "meter" }, 1, eventId);

    private static object Removed(Guid device) => Envelope("device.removed.v1", device, new { deviceId = device }, 2, null);

    private static object Envelope(string eventType, Guid device, object data, int subjectRevision, Guid? eventId) => new
    {
        eventId = eventId ?? Guid.NewGuid(),
        eventType,
        schemaVersion = 1,
        occurredAt = DateTimeOffset.UtcNow,
        producer = "device-service",
        subject = $"device/{device}",
        subjectRevision,
        correlationId = "test",
        data,
    };

    private async Task<HttpStatusCode> SendAsync(object message)
    {
        using var client = app.ServiceClient();
        return await PostAsync(client, message);
    }

    private async Task<HttpStatusCode> SendFileAsync(string name)
    {
        using var client = app.ServiceClient();
        var path = Path.Combine(Repository.Root, "contracts", "events", "examples", name);
        using var content = new StringContent(await File.ReadAllTextAsync(path, Ct), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Events, content, Ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, object message)
    {
        using var response = await client.PostAsJsonAsync(Events, message, Ct);
        return response.StatusCode;
    }
}
