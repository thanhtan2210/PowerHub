using System.Globalization;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using PowerHub.DeviceSimulator;

const string Usage = """
    Replays measured appliance data as one PowerHub device.

    Environment:
      POWERHUB_DEVICE_ID, POWERHUB_DEVICE_CREDENTIAL   the registered device (required)
      POWERHUB_ACCESS_TOKEN                            its owner's token, to check what was stored
    Options (defaults in brackets):
      --fixture <csv>        source rows (required)
      --broker <host[:port]> [localhost:1883]
      --api <url>            [http://localhost:8080]
      --run <id>             repeating a run id repeats its message ids [a new id]
      --speed <factor>       replay speed; 0 sends without waiting [6000]
      --duplicates, --malformed, --late, --dropped, --disconnects <n>   faults to inject [0]
      --seed <n>             where the faults fall [1]
      --report <json>        write the run summary here
    """;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    stop.Cancel();
};

try
{
    return await RunAsync(Options.Parse(args), stop.Token);
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine($"{exception.Message}\n\n{Usage}");
    return 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Stopped. Repeat the same --run to finish it; what was stored is not stored twice.");
    return 130;
}

static async Task<int> RunAsync(Options options, CancellationToken cancellationToken)
{
    var rows = Scenario.Read(options.Fixture);
    var plan = Scenario.Plan(rows.Count, options.Faults);
    var started = DateTimeOffset.UtcNow;
    var (from, to) = (started.AddDays(-5), started.AddDays(1));

    using var platform = options.AccessToken is { } token ? new Platform(options.Api, token, options.Device) : null;
    long? storedBefore = null;
    if (platform is not null)
    {
        await platform.WaitUntilKnownAsync(TimeSpan.FromMinutes(1), cancellationToken);
        storedBefore = await platform.CountAsync(from, to, cancellationToken);
    }

    var (sent, acknowledged) = await PublishAsync(options, rows, plan, started, cancellationToken);

    var unique = plan.Count(step => step.Kind == StepKind.Reading);
    long? storedAfter = null;
    if (platform is not null)
    {
        storedAfter = await SettledCountAsync(platform, from, to, storedBefore!.Value + unique, cancellationToken);
    }

    var report = JsonSerializer.Serialize(
        new
        {
            run = options.Run,
            dataset = Scenario.Dataset,
            startedAt = started,
            durationSeconds = Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 1),
            speed = options.Speed,
            faults = options.Faults,
            sourceRows = rows.Count,
            uniqueReadingsSent = unique,
            messagesSent = sent,
            acknowledgedByBroker = acknowledged,
            storedBefore,
            storedAfter,
            newlyStored = storedAfter - storedBefore,
        },
        new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    Console.WriteLine(report);
    if (options.Report is { } path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, report + "\n", cancellationToken);
    }

    return 0;
}

static async Task<(int Sent, int Acknowledged)> PublishAsync(
    Options options, IReadOnlyList<SourceRow> rows, IReadOnlyList<Step> plan, DateTimeOffset end, CancellationToken cancellationToken)
{
    using var client = new MqttClientFactory().CreateMqttClient();
    var connection = new MqttClientOptionsBuilder()
        .WithProtocolVersion(MqttProtocolVersion.V500)
        .WithTcpServer(options.BrokerHost, options.BrokerPort)
        .WithClientId($"simulator-{options.Device:N}")
        .WithCredentials(options.Device.ToString("D"), options.Credential)
        .Build();
    var topic = $"powerhub/v1/devices/{options.Device:D}/telemetry";
    var pause = options.Speed == 0 ? TimeSpan.Zero : TimeSpan.FromMinutes(10) / options.Speed;

    var (sent, acknowledged) = (0, 0);
    await client.ConnectAsync(connection, cancellationToken);
    foreach (var step in plan)
    {
        if (step.Kind == StepKind.Disconnect)
        {
            await client.DisconnectAsync(cancellationToken: cancellationToken);
            await client.ConnectAsync(connection, cancellationToken);
            continue;
        }

        var message = Scenario.Message(rows, step.Index, options.Run, options.Device, end);
        // Cut short, so it is not JSON any more.
        var payload = step.Kind == StepKind.Malformed ? message[..(message.Length / 2)] : message;
        var result = await client.PublishBinaryAsync(topic, payload, MqttQualityOfServiceLevel.AtLeastOnce, retain: false, cancellationToken);
        sent++;
        acknowledged += result.IsSuccess ? 1 : 0;

        if (step.Kind == StepKind.Reading && pause > TimeSpan.Zero)
        {
            await Task.Delay(pause, cancellationToken);
        }
    }

    await client.DisconnectAsync(cancellationToken: cancellationToken);
    return (sent, acknowledged);
}

// Storing is asynchronous to publishing. Stops at the expected count, or once it has not moved for ten seconds.
static async Task<long> SettledCountAsync(Platform platform, DateTimeOffset from, DateTimeOffset to, long expected, CancellationToken cancellationToken)
{
    var (count, unchanged) = (-1L, 0);
    while (unchanged < 10)
    {
        var current = await platform.CountAsync(from, to, cancellationToken);
        if (current >= expected)
        {
            return current;
        }

        unchanged = current == count ? unchanged + 1 : 0;
        count = current;
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    }

    return count;
}

internal sealed record Options(
    Guid Device, string Credential, string? AccessToken, string Fixture, string BrokerHost, int BrokerPort, string Api, string Run, double Speed, Faults Faults, string? Report)
{
    private static readonly string[] Names =
        ["fixture", "broker", "api", "run", "speed", "duplicates", "malformed", "late", "dropped", "disconnects", "seed", "report"];

    public static Options Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || !Names.Contains(args[i][2..], StringComparer.Ordinal) || i + 1 == args.Length)
            {
                throw new ArgumentException($"Unknown option or missing value: {args[i]}");
            }

            values[args[i][2..]] = args[i + 1];
        }

        int Count(string name, int fallback = 0) => (int)Number(name, fallback);
        double Number(string name, double fallback) =>
            !values.TryGetValue(name, out var text) ? fallback
            : double.TryParse(text, CultureInfo.InvariantCulture, out var number) && number >= 0 ? number
            : throw new ArgumentException($"--{name} must be a number that is not negative.");

        var broker = values.GetValueOrDefault("broker", "localhost:1883").Split(':');
        return new Options(
            Guid.TryParse(Environment.GetEnvironmentVariable("POWERHUB_DEVICE_ID"), out var device)
                ? device : throw new ArgumentException("POWERHUB_DEVICE_ID must be a device id."),
            Environment.GetEnvironmentVariable("POWERHUB_DEVICE_CREDENTIAL") is { Length: > 0 } credential
                ? credential : throw new ArgumentException("POWERHUB_DEVICE_CREDENTIAL is required."),
            Environment.GetEnvironmentVariable("POWERHUB_ACCESS_TOKEN") is { Length: > 0 } token ? token : null,
            values.GetValueOrDefault("fixture") ?? throw new ArgumentException("--fixture is required."),
            broker[0],
            broker.Length > 1 ? int.Parse(broker[1], CultureInfo.InvariantCulture) : 1883,
            values.GetValueOrDefault("api", "http://localhost:8080"),
            values.GetValueOrDefault("run") ?? Guid.CreateVersion7().ToString(),
            Number("speed", 6000),
            new Faults(Count("duplicates"), Count("malformed"), Count("late"), Count("dropped"), Count("disconnects"), Count("seed", 1)),
            values.GetValueOrDefault("report"));
    }
}
