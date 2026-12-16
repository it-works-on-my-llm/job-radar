using System.Text.Json;
using JobRadar.Sources.Transforms;

namespace JobRadar.Sources;

/// <summary>One field's compiled paths, read in order, and transforms.</summary>
public sealed record CompiledField(FieldTarget Target, IReadOnlyList<JsonPath> Paths, TransformPipeline Transforms)
{
    /// <summary>The nodes of every path, concatenated in order.</summary>
    public IReadOnlyList<JsonElement> Evaluate(JsonElement record) => [.. Paths.SelectMany(p => p.Evaluate(record))];

    public string PathText => string.Join(", ", Paths.Select(p => p.Text));
}

/// <summary>A validated definition with its paths and transforms compiled once.</summary>
public sealed class CompiledDefinition
{
    private CompiledDefinition(SourceDefinition definition, JsonPath records, int maxRecords, IReadOnlyList<CompiledField> fields) =>
        (Definition, Records, MaxRecords, Fields) = (definition, records, maxRecords, fields);

    public SourceDefinition Definition { get; }

    public JsonPath Records { get; }

    public int MaxRecords { get; }

    public IReadOnlyList<CompiledField> Fields { get; }

    /// <summary>Throws only for a definition that doesn't validate, which is a programming error.</summary>
    public static CompiledDefinition Compile(SourceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (DefinitionValidator.Validate(definition) is [var first, ..])
        {
            throw new ArgumentException($"The definition isn't valid: {first.Location}: {first.Message}", nameof(definition));
        }

        var fields = (definition.Fields ?? throw Invalid())
            .Select(f => new CompiledField(Enum.Parse<FieldTarget>(f.Key, ignoreCase: true), Paths(f.Value), TransformPipeline.Compile(f.Value.Transforms)))
            .OrderBy(f => f.Target)
            .ToList();
        return new(definition, Path(definition.List?.Records), definition.Limits?.MaxRecords ?? throw Invalid(), fields);
    }

    private static List<JsonPath> Paths(FieldMapping mapping) => mapping.Path is { } one ? [Path(one)] : [.. (mapping.Paths ?? throw Invalid()).Select(Path)];

    private static JsonPath Path(string? text) =>
        JsonPath.TryParse(text, out var path, out _) && path is not null ? path : throw Invalid();

    private static InvalidOperationException Invalid() => new("A validated definition is missing a member.");
}
