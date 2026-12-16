namespace JobRadar.Sources;

/// <summary>The definitions that ship with the app, embedded as Definitions/&lt;id&gt;.json.</summary>
public static class BuiltInDefinitions
{
    private const string ResourcePrefix = "JobRadar.Sources.Definitions.";

    /// <summary>
    /// Loads and compiles every built-in definition, keyed by id. Built-ins are part of the app, so an
    /// invalid one, a duplicate id or a file not named &lt;id&gt;.json is a programming error and throws.
    /// </summary>
    public static IReadOnlyDictionary<string, CompiledDefinition> Load()
    {
        var assembly = typeof(BuiltInDefinitions).Assembly;
        return Load(assembly.GetManifestResourceNames()
            .Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(r => (r[ResourcePrefix.Length..], (Func<Stream>)(() => assembly.GetManifestResourceStream(r)
                ?? throw new InvalidOperationException($"Built-in definition {r} couldn't be read.")))));
    }

    internal static IReadOnlyDictionary<string, CompiledDefinition> Load(IEnumerable<(string File, Func<Stream> Open)> files)
    {
        var definitions = new Dictionary<string, CompiledDefinition>(StringComparer.Ordinal);
        foreach (var (file, open) in files)
        {
            DefinitionLoadResult result;
            using (var stream = open())
            {
                result = DefinitionLoader.Load(stream);
            }

            if (!result.IsValid || result.Definition?.Id is not { } id)
            {
                var errors = string.Join("; ", result.Errors.Select(e => $"{e.Location}: {e.Message}"));
                throw new InvalidOperationException($"Built-in definition {file} isn't valid: {errors}");
            }

            if (file != $"{id}.json")
            {
                throw new InvalidOperationException($"Built-in definition {file} must be named {id}.json.");
            }

            if (!definitions.TryAdd(id, CompiledDefinition.Compile(result.Definition)))
            {
                throw new InvalidOperationException($"Built-in definition {file} repeats the id {id}.");
            }
        }

        return definitions;
    }
}
