using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PowerHub.DeviceSimulator;

/// <summary>
/// Reads what the platform kept through the public API, as the device's owner. The
/// simulator never touches an internal endpoint or a database (TDS-002).
/// </summary>
internal sealed class Platform(string baseUrl, string accessToken, Guid device) : IDisposable
{
    private readonly HttpClient _http = new()
    {
        BaseAddress = new Uri($"{baseUrl.TrimEnd('/')}/api/v1/telemetry/devices/{device}/"),
        DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", accessToken) },
    };

    /// <summary>Telemetry learns about a new device from an event, so it can lag the registration briefly.</summary>
    public async Task WaitUntilKnownAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            using var response = await _http.GetAsync(new Uri("latest", UriKind.Relative), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            if (response.StatusCode != HttpStatusCode.NotFound || DateTimeOffset.UtcNow > deadline)
            {
                throw new InvalidOperationException($"The telemetry API answered {(int)response.StatusCode} for this device.");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    public async Task<long> CountAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var query = $"readings?measurement=powerW&interval=1h&from={Scenario.Timestamp(from)}&to={Scenario.Timestamp(to)}";
        using var document = JsonDocument.Parse(await _http.GetStringAsync(new Uri(query, UriKind.Relative), cancellationToken));
        return document.RootElement.GetProperty("points").EnumerateArray().Sum(point => point.GetProperty("count").GetInt64());
    }

    public void Dispose() => _http.Dispose();
}
