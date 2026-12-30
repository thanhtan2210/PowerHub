namespace PowerHub.Telemetry.Tests;

public sealed class HealthTests(TelemetryApp app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_endpoints_need_no_token_and_see_the_database()
    {
        using var client = app.CreateClient();

        Assert.Equal("Healthy", await client.GetStringAsync(new Uri("/health/live", UriKind.Relative), Ct));
        Assert.Equal("Healthy", await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), Ct));
    }
}
