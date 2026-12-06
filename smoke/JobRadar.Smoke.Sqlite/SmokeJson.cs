using System.Text.Json.Serialization;

namespace JobRadar.Smoke.Sqlite;

internal sealed record PostingRow(long Id, string SourceKey, string Title, string Company, long UpdatedAt);

[JsonSerializable(typeof(List<PostingRow>))]
internal sealed partial class SmokeJsonContext : JsonSerializerContext;
