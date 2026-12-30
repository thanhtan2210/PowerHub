using System.Buffers;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace PowerHub.Telemetry.Features;

public sealed class MqttOptions
{
    public const string Section = "Mqtt";

    /// <summary>Broker host name. Empty means this deployment does not ingest.</summary>
    public string Host { get; set; } = "";

    [Range(1, 65535)]
    public int Port { get; set; } = 1883;

    /// <summary>
    /// Names the broker session, which holds unacknowledged messages while this replica is
    /// away. It must be unique per replica and survive a restart of that replica.
    /// </summary>
    public string ClientId { get; set; } = "";

    public string Username { get; set; } = "";

    public string Password { get; set; } = "";

    public static bool IsComplete(MqttOptions options) =>
        options.Host.Length == 0 || (options.ClientId.Length > 0 && options.Username.Length > 0 && options.Password.Length > 0);
}

/// <summary>
/// Receives device telemetry from the broker (ADR 0016). A message is acknowledged only
/// after it is stored or refused, so one that was in progress during a failure comes again.
/// </summary>
public sealed class MqttConsumer(
    TelemetryIngestor ingestor, TelemetryMetrics metrics, IOptions<MqttOptions> options, ILogger<MqttConsumer> logger)
    : BackgroundService
{
    /// <summary>Shared, so replicas split the stream instead of each receiving all of it.</summary>
    public const string Subscription = "$share/telemetry/powerhub/v1/devices/+/telemetry";

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (settings.Host.Length == 0)
        {
            logger.LogInformation("MQTT ingestion is idle: no broker is configured");
            return;
        }

        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += args => HandleAsync(args, stoppingToken);

        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSessionAsync(client, settings, () => failures = 0, stoppingToken);
                logger.LogWarning("Connection to the MQTT broker was lost");
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Connection to the MQTT broker failed: {Error}", exception.Message);
            }
            finally
            {
                metrics.Connected(false);
            }

            await Task.Delay(Backoff(++failures), stoppingToken);
        }
    }

    /// <summary>Connects and subscribes, then returns when the connection ends.</summary>
    private async Task RunSessionAsync(IMqttClient client, MqttOptions settings, Action connected, CancellationToken stoppingToken)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task OnDisconnected(MqttClientDisconnectedEventArgs args)
        {
            ended.TrySetResult();
            return Task.CompletedTask;
        }

        client.DisconnectedAsync += OnDisconnected;
        try
        {
            var result = await client.ConnectAsync(
                new MqttClientOptionsBuilder()
                    .WithProtocolVersion(MqttProtocolVersion.V500)
                    .WithTcpServer(settings.Host, settings.Port)
                    .WithClientId(settings.ClientId)
                    .WithCredentials(settings.Username, settings.Password)
                    .WithCleanStart(false)
                    .WithSessionExpiryInterval((uint)SessionLifetime.TotalSeconds)
                    .Build(),
                stoppingToken);
            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                throw new InvalidOperationException($"the broker answered {result.ResultCode}");
            }

            var subscribed = await client.SubscribeAsync(Subscription, MqttQualityOfServiceLevel.AtLeastOnce, stoppingToken);
            if (subscribed.Items.Any(item => item.ResultCode > MqttClientSubscribeResultCode.GrantedQoS2))
            {
                throw new InvalidOperationException("the broker refused the subscription");
            }

            connected();
            metrics.Connected(true);
            logger.LogInformation("Receiving telemetry from the MQTT broker");
            await ended.Task.WaitAsync(stoppingToken);
        }
        finally
        {
            client.DisconnectedAsync -= OnDisconnected;
            if (client.IsConnected)
            {
                // The session stays at the broker and keeps collecting messages.
                await client.DisconnectAsync(cancellationToken: CancellationToken.None);
            }
        }
    }

    private async Task HandleAsync(MqttApplicationMessageReceivedEventArgs args, CancellationToken stoppingToken)
    {
        args.AutoAcknowledge = false;
        var topic = args.ApplicationMessage.Topic;
        var payload = args.ApplicationMessage.Payload.ToArray();
        for (var failures = 0; ;)
        {
            try
            {
                var result = await ingestor.IngestAsync(topic, payload, stoppingToken);
                if (result.Rejection is { } reason)
                {
                    // The payload is never logged: it is whatever the device chose to send.
                    logger.LogWarning("Rejected a message on {Topic}: {Reason}", topic, reason);
                }

                break;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // The broker stops sending once enough messages are unacknowledged, so waiting here is the backpressure.
                logger.LogError(exception, "Storing a message failed; it will be retried");
                await Task.Delay(Backoff(++failures), stoppingToken);
            }
        }

        await args.AcknowledgeAsync(stoppingToken);
    }

    /// <summary>Exponential from one second, capped at a minute, with ±20 % jitter.</summary>
    private static TimeSpan Backoff(int failures)
    {
        var exponential = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(failures - 1, 10)));
        return (exponential < LongestDelay ? exponential : LongestDelay) * (RandomNumberGenerator.GetInt32(80, 121) / 100.0);
    }
}
