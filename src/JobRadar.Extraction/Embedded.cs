namespace JobRadar.Extraction;

/// <summary>The data files embedded in this assembly, such as Packs/en.json.</summary>
internal static class Embedded
{
    /// <summary>Reads a file by its name under JobRadar.Extraction, such as "Packs.en.json".</summary>
    public static byte[] Read(string name)
    {
        using var stream = typeof(Embedded).Assembly.GetManifestResourceStream($"JobRadar.Extraction.{name}")
            ?? throw new InvalidOperationException($"The embedded file {name} couldn't be read.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
