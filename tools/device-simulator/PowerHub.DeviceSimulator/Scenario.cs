using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerHub.DeviceSimulator;

/// <summary>One source row, in the units of the source.</summary>
internal sealed record SourceRow(int Number, DateTime Time, double ApplianceWh, double TemperatureC, double HumidityPct);

/// <summary>How many of each fault to inject. The seed decides where, so a run can be repeated exactly.</summary>
internal sealed record Faults(int Duplicates, int Malformed, int Late, int Dropped, int Disconnects, int Seed);

internal enum StepKind
{
    Reading,
    Duplicate,
    Malformed,
    Disconnect,
}

internal sealed record Step(StepKind Kind, int Index);

internal static class Scenario
{
    public const string Dataset = "uci-appliances-energy";

    /// <summary>The source reports energy per ten-minute interval.</summary>
    public const double IntervalsPerHour = 6;

    /// <summary>A late reading is sent this many readings after its turn.</summary>
    private const int LateBy = 5;

    public static IReadOnlyList<SourceRow> Read(string path) =>
        [.. File.ReadLines(path).Skip(1).Select(line =>
        {
            var cells = line.Split(',');
            return new SourceRow(
                int.Parse(cells[0], CultureInfo.InvariantCulture),
                DateTime.ParseExact(cells[1], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                double.Parse(cells[2], CultureInfo.InvariantCulture),
                double.Parse(cells[3], CultureInfo.InvariantCulture),
                double.Parse(cells[4], CultureInfo.InvariantCulture));
        })];

    /// <summary>The order in which things are sent. The same arguments always give the same plan.</summary>
    public static IReadOnlyList<Step> Plan(int rows, Faults faults)
    {
        var requested = faults.Duplicates + faults.Malformed + faults.Late + faults.Dropped + faults.Disconnects;
        if (requested > rows)
        {
            throw new ArgumentException($"{requested} faults do not fit in {rows} rows.", nameof(faults));
        }

        // Each fault gets its own row, so the expected outcome is simple arithmetic.
        // Not a security decision: a seeded generator is the point.
#pragma warning disable CA5394
        var shuffled = Enumerable.Range(0, rows).ToArray();
        new Random(faults.Seed).Shuffle(shuffled);
#pragma warning restore CA5394
        var remaining = new Queue<int>(shuffled);
        HashSet<int> Take(int count) => [.. Enumerable.Range(0, count).Select(_ => remaining.Dequeue())];
        var (duplicates, malformed, late, dropped, disconnects) =
            (Take(faults.Duplicates), Take(faults.Malformed), Take(faults.Late), Take(faults.Dropped), Take(faults.Disconnects));

        var order = Enumerable.Range(0, rows)
            .Where(index => !dropped.Contains(index))
            .OrderBy(index => late.Contains(index) ? index + LateBy + 0.5 : index);

        var steps = new List<Step>();
        foreach (var index in order)
        {
            if (disconnects.Contains(index))
            {
                steps.Add(new Step(StepKind.Disconnect, index));
            }

            if (malformed.Contains(index))
            {
                steps.Add(new Step(StepKind.Malformed, index));
            }

            steps.Add(new Step(StepKind.Reading, index));
            if (duplicates.Contains(index))
            {
                steps.Add(new Step(StepKind.Duplicate, index));
            }
        }

        return steps;
    }

    /// <summary>
    /// The message for one row. Times are shifted so the last row is observed at
    /// <paramref name="end"/>; the spacing between rows is the source's own.
    /// </summary>
    public static byte[] Message(IReadOnlyList<SourceRow> rows, int index, string run, Guid device, DateTimeOffset end)
    {
        var row = rows[index];
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            messageId = MessageId(run, device, row.Number),
            deviceId = device,
            observedAt = Timestamp(end - (rows[^1].Time - row.Time)),
            sequence = index,
            data = new
            {
                powerW = row.ApplianceWh * IntervalsPerHour,
                // A meter reports a running total. It is not affected by rows that are never sent.
                energyWh = rows.Take(index + 1).Sum(earlier => earlier.ApplianceWh),
                temperatureC = row.TemperatureC,
                humidityPct = row.HumidityPct,
            },
            provenance = new { origin = "real_replay", dataset = Dataset, sourceRow = $"row-{row.Number}" },
        });
    }

    /// <summary>Derived from the run, device, and row, so repeating a run repeats its message ids.</summary>
    public static Guid MessageId(string run, Guid device, int row)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{run}/{device:D}/{row}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80); // UUID version 8: application defined.
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    public static string Timestamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
