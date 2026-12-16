using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace JobRadar.Data;

/// <summary>
/// One numbered migration: its SQL and the SHA-256 of its exact bytes. Production code creates
/// these only in <see cref="LoadEmbedded"/>, from the Migrations/NNNN_name.sql resources; tests
/// reach the internal constructor to supply synthetic scripts.
/// </summary>
internal sealed class MigrationScript
{
    private const string ResourcePrefix = "JobRadar.Data.Migrations.";

    internal MigrationScript(int version, string name, byte[] bytes)
    {
        Version = version;
        Name = name;
        Sql = Encoding.UTF8.GetString(bytes);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public int Version { get; }

    public string Name { get; }

    public string Sql { get; }

    public string Sha256 { get; }

    /// <summary>Loads every embedded migration, ordered by its NNNN prefix.</summary>
    internal static List<MigrationScript> LoadEmbedded()
    {
        var assembly = typeof(MigrationScript).Assembly;
        var scripts = new List<MigrationScript>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                !resource.EndsWith(".sql", StringComparison.Ordinal))
            {
                continue;
            }

            var file = resource[ResourcePrefix.Length..^".sql".Length];
            var separator = file.IndexOf('_', StringComparison.Ordinal);
            if (separator != 4 || !int.TryParse(file.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            {
                throw new InvalidOperationException($"Migration resource '{resource}' isn't named NNNN_name.sql.");
            }

            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Migration resource '{resource}' couldn't be read.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            scripts.Add(new MigrationScript(version, file[(separator + 1)..], buffer.ToArray()));
        }

        return [.. scripts.OrderBy(s => s.Version)];
    }
}
