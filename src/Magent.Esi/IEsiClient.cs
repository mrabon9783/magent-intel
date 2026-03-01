using Magent.Core;

namespace Magent.Esi;

public interface IEsiClient
{
    Task<long?> ResolveCharacterIdAsync(string name, CancellationToken cancellationToken);
    Task<EsiCharacterPublic?> GetCharacterPublicAsync(long characterId, CancellationToken cancellationToken);
    Task<string?> GetCorporationNameAsync(long corporationId, CancellationToken cancellationToken);
    Task<string?> GetAllianceNameAsync(long allianceId, CancellationToken cancellationToken);
}
