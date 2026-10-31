using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PowerHub.Device.Features;

namespace PowerHub.Device.Tests;

[CollectionDefinition(nameof(WholeDatabaseCounts), DisableParallelization = true)]
public sealed class WholeDatabaseCounts;

/// <summary>
/// Counts every row in the database the test classes share, so nothing else may write meanwhile.
/// </summary>
[Collection(nameof(WholeDatabaseCounts))]
public sealed class RejectedRequestTests(DeviceApp app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rejected_request_leaves_no_audit_or_outbox_record()
    {
        using var client = app.ClientFor(Guid.NewGuid());
        var before = await app.WithDbAsync(async db => (await db.AuditEvents.CountAsync(Ct), await db.Outbox.CountAsync(Ct)));

        var tooLong = await client.PostAsJsonAsync("/api/v1/devices", new { name = new string('x', 101), kind = "plug" }, Ct);
        var missing = await client.PostAsJsonAsync("/api/v1/devices", new { kind = "plug" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<DevicePage>("/api/v1/devices", Ct))!.Items);
        Assert.Equal(before, await app.WithDbAsync(async db => (await db.AuditEvents.CountAsync(Ct), await db.Outbox.CountAsync(Ct))));
    }
}
