using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobRadar.Rating;

/// <summary>
/// A <see cref="ScoreResult"/> as stored in posting_score.explanation: UTF-8 JSON, {"format": 1, ...} followed by
/// the result's members in camelCase, with fields named as in rule sets ("title", "description").
/// Members added since, those about a profile, are left out when empty, so explanations stored before them read the same.
/// </summary>
public static class ScoreExplanation
{
    public const int Format = 1;

    private static ReadOnlySpan<byte> Prefix => """{"format":1,"""u8;

    public static byte[] Encode(ScoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        // The serialized result is an object with members, so it is "{" then "name":...; the prefix takes its "{".
        var body = JsonSerializer.SerializeToUtf8Bytes(result, ScoreExplanationJsonContext.Default.ScoreResult);
        return [.. Prefix, .. body.AsSpan(1)];
    }

    /// <summary>Reads an explanation back; an unknown format or malformed JSON throws <see cref="InvalidDataException"/>.</summary>
    public static ScoreResult Decode(byte[] explanation)
    {
        ArgumentNullException.ThrowIfNull(explanation);
        try
        {
            using var json = JsonDocument.Parse(explanation);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var number) || number != Format)
            {
                throw new InvalidDataException($"The explanation isn't format {Format}.");
            }

            return json.RootElement.Deserialize(ScoreExplanationJsonContext.Default.ScoreResult)
                ?? throw new InvalidDataException("The explanation is null.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The explanation isn't valid JSON.", exception);
        }
    }

    /// <summary>The points that don't depend on time: every factor's points except age factors'.</summary>
    public static double StaticPoints(ScoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Factors.Where(f => f.Type != "age").Sum(f => f.Points);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, Converters = [typeof(TextFieldNames), typeof(TitleFitNames)])]
[JsonSerializable(typeof(ScoreResult))]
internal sealed partial class ScoreExplanationJsonContext : JsonSerializerContext;
