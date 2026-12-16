using System.Text.Json;

namespace JobRadar.Sources;

/// <summary>One problem in a definition, at a JSON-Pointer-style location such as /list/request/urlTemplate.</summary>
public sealed record DefinitionError(string Location, string Message);

public sealed record DefinitionLoadResult(SourceDefinition? Definition, IReadOnlyList<DefinitionError> Errors)
{
    public bool IsValid => Definition is not null && Errors.Count == 0;
}

public static class DefinitionLoader
{
    /// <summary>Reads a definition and validates it. Unknown members or enum values stop the read.</summary>
    public static DefinitionLoadResult Load(Stream json)
    {
        SourceDefinition? definition;
        try
        {
            definition = JsonSerializer.Deserialize(json, DefinitionJsonContext.Default.SourceDefinition);
        }
        catch (JsonException exception)
        {
            return new(null, [new(ToPointer(exception.Path), exception.Message)]);
        }

        return definition is null
            ? new(null, [new("", "The definition is empty.")])
            : new(definition, DefinitionValidator.Validate(definition));
    }

    /// <summary>Turns System.Text.Json's $.a.b[0] path into /a/b/0.</summary>
    internal static string ToPointer(string? path) =>
        (path ?? "$").TrimStart('$').Replace("['", "/", StringComparison.Ordinal).Replace("']", "", StringComparison.Ordinal)
            .Replace('.', '/').Replace('[', '/').Replace("]", "", StringComparison.Ordinal);
}
