using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Magent.Esi;

public sealed class EsiClient(HttpClient httpClient, ILogger<EsiClient> logger) : IEsiClient
{
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<long?> ResolveCharacterIdAsync(string name, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://esi.evetech.net/latest/universe/ids/");
        req.Content = new StringContent(JsonSerializer.Serialize(new[] { name }), Encoding.UTF8, "application/json");
        using var response = await SendWithRetryAsync(req, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(payload);
        if (!doc.RootElement.TryGetProperty("characters", out var chars) || chars.GetArrayLength() == 0)
        {
            return null;
        }

        return chars[0].GetProperty("id").GetInt64();
    }

    public async Task<EsiCharacterPublic?> GetCharacterPublicAsync(long characterId, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://esi.evetech.net/latest/characters/{characterId}/");
        using var response = await SendWithRetryAsync(req, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(payload);
        var corp = doc.RootElement.GetProperty("corporation_id").GetInt64();
        long? alliance = doc.RootElement.TryGetProperty("alliance_id", out var allianceEl) ? allianceEl.GetInt64() : null;
        double? sec = doc.RootElement.TryGetProperty("security_status", out var secEl) ? secEl.GetDouble() : null;
        return new EsiCharacterPublic(characterId, corp, alliance, sec);
    }

    public async Task<string?> GetCorporationNameAsync(long corporationId, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://esi.evetech.net/latest/corporations/{corporationId}/");
        using var response = await SendWithRetryAsync(req, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return doc.RootElement.TryGetProperty("name", out var name) ? name.GetString() : null;
    }

    public async Task<string?> GetAllianceNameAsync(long allianceId, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://esi.evetech.net/latest/alliances/{allianceId}/");
        using var response = await SendWithRetryAsync(req, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return doc.RootElement.TryGetProperty("name", out var name) ? name.GetString() : null;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(HttpRequestMessage req, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var clone = await CloneAsync(req, cancellationToken);
            var response = await httpClient.SendAsync(clone, cancellationToken);
            if ((int)response.StatusCode < 500 && response.StatusCode != (System.Net.HttpStatusCode)429)
            {
                return response;
            }

            var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
            response.Dispose();
            logger.LogWarning("ESI transient error {StatusCode}, retrying in {DelaySeconds}s", (int)response.StatusCode, delay.TotalSeconds);
            await Task.Delay(delay, cancellationToken);
        }

        throw new HttpRequestException("ESI request failed after retries.");
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage req, CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(req.Method, req.RequestUri);
        foreach (var header in req.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (req.Content is not null)
        {
            var bytes = await req.Content.ReadAsByteArrayAsync(cancellationToken);
            clone.Content = new ByteArrayContent(bytes);
            foreach (var h in req.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
        }

        return clone;
    }
}
