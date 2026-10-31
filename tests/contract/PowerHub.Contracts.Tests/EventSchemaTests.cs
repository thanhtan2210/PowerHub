using System.Text.Json;
using Json.Schema;

namespace PowerHub.Contracts.Tests;

/// <summary>
/// Keeps the published event schemas honest: every documented valid event must pass and
/// every documented invalid event must fail.
/// </summary>
public sealed class EventSchemaTests
{
    private const string SchemaSuffix = ".schema.json";

    private static readonly string Root = Path.Combine(RepositoryRoot(), "contracts", "events");

    public static TheoryData<string> Examples(string kind) => [.. FileNames(kind)];

    [Theory]
    [MemberData(nameof(Examples), "valid")]
    public void Valid_example_is_accepted(string file) =>
        Assert.True(Evaluate("valid", file), $"{file} should satisfy its schema.");

    [Theory]
    [MemberData(nameof(Examples), "invalid")]
    public void Invalid_example_is_rejected(string file) =>
        Assert.False(Evaluate("invalid", file), $"{file} should be rejected by its schema.");

    [Fact]
    public void Every_schema_has_valid_and_invalid_examples()
    {
        foreach (var name in Schemas.Value.Keys)
        {
            Assert.Contains(FileNames("valid"), file => file.StartsWith(name + ".", StringComparison.Ordinal));
            Assert.Contains(FileNames("invalid"), file => file.StartsWith(name + ".", StringComparison.Ordinal));
        }
    }

    private static string[] FileNames(string kind) =>
        [.. Directory.GetFiles(Path.Combine(Root, "examples", kind), "*.json").Select(path => Path.GetFileName(path)).Order()];

    private static bool Evaluate(string kind, string file)
    {
        var schema = Schemas.Value.Single(pair => file.StartsWith(pair.Key + ".", StringComparison.Ordinal)).Value;
        using var payload = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "examples", kind, file)));
        return schema.Evaluate(payload.RootElement).IsValid;
    }

    // Loaded once, envelope first: the event schemas refer to it by its $id.
    private static readonly Lazy<Dictionary<string, JsonSchema>> Schemas = new(() =>
        Directory.GetFiles(Root, "*" + SchemaSuffix)
            .OrderBy(path => Path.GetFileName(path).StartsWith("envelope.", StringComparison.Ordinal) ? 0 : 1)
            .ToDictionary(
                path => Path.GetFileName(path).Replace(SchemaSuffix, "", StringComparison.Ordinal),
                path => JsonSchema.FromFile(path)));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PowerHub.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
