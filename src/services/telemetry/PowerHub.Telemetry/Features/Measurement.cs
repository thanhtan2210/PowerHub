namespace PowerHub.Telemetry.Features;

/// <summary>A measurement a device may report, with its unit and plausible range.</summary>
public sealed record Measurement(string Name, string Unit, double Minimum, double Maximum)
{
    public static IReadOnlyDictionary<string, Measurement> All { get; } = new Measurement[]
    {
        new("powerW", "W", 0, 100_000),
        new("energyWh", "Wh", 0, 1_000_000_000),
        new("voltageV", "V", 0, 1_000),
        new("temperatureC", "°C", -60, 100),
        new("humidityPct", "%", 0, 100),
    }.ToDictionary(measurement => measurement.Name, StringComparer.Ordinal);
}
