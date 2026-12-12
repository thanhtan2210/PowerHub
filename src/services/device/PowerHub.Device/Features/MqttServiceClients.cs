using System.Security.Cryptography;

namespace PowerHub.Device.Features;

/// <summary>Services that may connect to the broker, each with its own topic allow-list (ADR 0016).</summary>
public sealed class MqttServiceClientOptions
{
    public const string Section = "Mqtt";

    /// <summary>A device id is a UUID, so a username with this prefix can never be a device.</summary>
    public const string UsernamePrefix = "svc:";

    /// <summary>By client id, without the username prefix.</summary>
    public IDictionary<string, MqttServiceClient> ServiceClients { get; } = new Dictionary<string, MqttServiceClient>(StringComparer.Ordinal);

    public MqttServiceClient? Find(string? username) =>
        username is not null
        && username.StartsWith(UsernamePrefix, StringComparison.Ordinal)
        && ServiceClients.TryGetValue(username[UsernamePrefix.Length..], out var client)
            ? client
            : null;

    public static bool IsValid(MqttServiceClientOptions options) =>
        options.ServiceClients.Values.All(client =>
            client.Subscriptions.Count > 0
            && client.SecretHashes.All(hash => hash.Length == 64 && hash.All(char.IsAsciiHexDigit)));
}

public sealed class MqttServiceClient
{
    /// <summary>Hex SHA-256 digests of the accepted secrets: two while a secret is rotated.</summary>
    public IList<string> SecretHashes { get; } = [];

    /// <summary>Topic filters this service may subscribe to. It may never publish.</summary>
    public IList<string> Subscriptions { get; } = [];

    /// <summary>Every digest is compared, in constant time, whether or not one already matched.</summary>
    public bool Accepts(byte[] presentedHash)
    {
        var matched = false;
        foreach (var stored in SecretHashes)
        {
            matched |= CryptographicOperations.FixedTimeEquals(Convert.FromHexString(stored), presentedHash);
        }

        return matched;
    }

    public bool IsAllowed(string? topic, int access) => topic is not null && access switch
    {
        MqttAccess.Subscribe => Subscriptions.Contains(WithoutShare(topic), StringComparer.Ordinal),
        MqttAccess.Read => Subscriptions.Any(filter => Matches(filter, topic)),
        _ => false,
    };

    /// <summary><c>$share/{group}/{filter}</c> lets replicas split a stream; the filter decides access.</summary>
    private static string WithoutShare(string topic) =>
        topic.Split('/', 3) is ["$share", { Length: > 0 }, var filter] ? filter : topic;

    /// <summary>Single-level wildcards only, which is all the allow-list needs.</summary>
    private static bool Matches(string filter, string topic)
    {
        var expected = filter.Split('/');
        var actual = topic.Split('/');
        return expected.Length == actual.Length
            && expected.Zip(actual).All(pair => pair.First == "+" ? pair.Second is not ("" or "+" or "#") : pair.First == pair.Second);
    }
}
