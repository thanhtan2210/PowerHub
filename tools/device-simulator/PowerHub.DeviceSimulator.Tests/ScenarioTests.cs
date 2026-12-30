using System.Text.Json;
using Json.Schema;

namespace PowerHub.DeviceSimulator.Tests;

public sealed class ScenarioTests
{
    private static readonly string Root = FindRoot();
    private static readonly Guid Device = Guid.Parse("0199aaaa-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset End = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Faults SomeFaults = new(Duplicates: 5, Malformed: 4, Late: 3, Dropped: 2, Disconnects: 1, Seed: 7);

    private static readonly IReadOnlyList<SourceRow> Rows =
        Scenario.Read(Path.Combine(Root, "tools", "device-simulator", "fixtures", "uci-appliances-2016-01-12.csv"));

    [Fact]
    public void The_fixture_is_two_complete_days_at_ten_minutes()
    {
        Assert.Equal(288, Rows.Count);
        Assert.All(Rows.Zip(Rows.Skip(1)), pair => Assert.Equal(TimeSpan.FromMinutes(10), pair.Second.Time - pair.First.Time));
    }

    [Fact]
    public void Every_message_satisfies_the_published_schema()
    {
        var schema = JsonSchema.FromFile(Path.Combine(Root, "contracts", "mqtt", "telemetry.v1.schema.json"));
        for (var index = 0; index < Rows.Count; index++)
        {
            using var message = JsonDocument.Parse(Scenario.Message(Rows, index, "run", Device, End));
            Assert.True(schema.Evaluate(message.RootElement).IsValid, $"row {index}");
        }
    }

    [Fact]
    public void Units_are_converted_and_source_spacing_is_kept()
    {
        using var first = JsonDocument.Parse(Scenario.Message(Rows, 0, "run", Device, End));
        using var last = JsonDocument.Parse(Scenario.Message(Rows, Rows.Count - 1, "run", Device, End));

        Assert.Equal(Rows[0].ApplianceWh * 6, first.RootElement.GetProperty("data").GetProperty("powerW").GetDouble());
        Assert.Equal(Rows.Sum(row => row.ApplianceWh), last.RootElement.GetProperty("data").GetProperty("energyWh").GetDouble());
        Assert.Equal(End, last.RootElement.GetProperty("observedAt").GetDateTimeOffset());
        Assert.Equal(End - TimeSpan.FromMinutes(2870), first.RootElement.GetProperty("observedAt").GetDateTimeOffset());
    }

    [Fact]
    public void A_run_repeats_its_message_ids_and_another_run_does_not()
    {
        Assert.Equal(Scenario.MessageId("a", Device, 1), Scenario.MessageId("a", Device, 1));
        Assert.Equal(4, new[] { ("a", 1), ("a", 2), ("b", 1), ("b", 2) }.Select(x => Scenario.MessageId(x.Item1, Device, x.Item2)).Distinct().Count());
    }

    [Fact]
    public void A_plan_is_repeatable_and_holds_exactly_the_requested_faults()
    {
        var plan = Scenario.Plan(Rows.Count, SomeFaults);

        Assert.Equal(plan, Scenario.Plan(Rows.Count, SomeFaults));
        Assert.NotEqual(plan, Scenario.Plan(Rows.Count, SomeFaults with { Seed = 8 }));
        Assert.Equal(286, plan.Count(step => step.Kind == StepKind.Reading));
        Assert.Equal(5, plan.Count(step => step.Kind == StepKind.Duplicate));
        Assert.Equal(4, plan.Count(step => step.Kind == StepKind.Malformed));
        Assert.Single(plan, step => step.Kind == StepKind.Disconnect);

        var order = plan.Where(step => step.Kind == StepKind.Reading).Select(step => step.Index).ToList();
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.NotEqual(order.Order(), order);
    }

    [Fact]
    public void More_faults_than_rows_is_an_error() =>
        Assert.Throws<ArgumentException>(() => Scenario.Plan(10, SomeFaults));

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PowerHub.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
