using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magent.Core;

[JsonConverter(typeof(ThreatBandJsonConverter))]
public enum ThreatBand
{
    Low,
    Med,
    High,
    Extreme
}

public sealed record IntelPasteConfig(
    int PilotScoreTtlMinutes = 10,
    IReadOnlyList<DenylistEntry>? Denylist = null);

public sealed record DenylistEntry(string Type, string Pattern, int Weight, string? Note);

public sealed record PilotIntel(
    string Name,
    long? CharacterId,
    long? CorporationId,
    string? CorporationName,
    long? AllianceId,
    string? AllianceName,
    double? SecurityStatus,
    int RecentKills7d,
    int RecentKills30d,
    int? ActivePvpKills,
    double? LowsecKillRatio,
    int? DangerRatio,
    int? GangRatio,
    DateTimeOffset? LastPvpAt,
    bool HunterShipSeen,
    IReadOnlyList<string> HunterShips,
    IReadOnlyList<string> Notes);

public sealed record PilotThreatScoreResult(string Name, int Score, ThreatBand Band, IReadOnlyList<string> Reasons, PilotIntel Intel);

public interface IPilotIntelSource
{
    Task<PilotIntel> ResolvePilotAsync(string name, CancellationToken cancellationToken);
}

public static class ThreatBanding
{
    public static ThreatBand FromScore(int score) => score switch
    {
        >= 80 => ThreatBand.Extreme,
        >= 60 => ThreatBand.High,
        >= 30 => ThreatBand.Med,
        _ => ThreatBand.Low
    };
}

internal sealed class ThreatBandJsonConverter : JsonConverter<ThreatBand>
{
    public override ThreatBand Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new JsonException("Threat band cannot be empty.");
            }

            return value.ToLowerInvariant() switch
            {
                "low" => ThreatBand.Low,
                "med" or "medium" => ThreatBand.Med,
                "high" => ThreatBand.High,
                "extreme" => ThreatBand.Extreme,
                _ => throw new JsonException($"Unsupported threat band '{value}'.")
            };
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var numericBand)
            && Enum.IsDefined(typeof(ThreatBand), numericBand))
        {
            return (ThreatBand)numericBand;
        }

        throw new JsonException("Threat band must be a string or a valid enum number.");
    }

    public override void Write(Utf8JsonWriter writer, ThreatBand value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
