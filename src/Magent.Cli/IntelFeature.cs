using System.Text.Json;
using Magent.Core;
using Magent.Esi;
using Microsoft.Extensions.Logging;

namespace Magent.Cli;

internal sealed class IntelRunner(ILogger logger, IEsiClient esi)
{
    private readonly PilotThreatScorer _pilotScorer = new();
    private readonly Dictionary<string, (PilotThreatScoreResult Result, DateTimeOffset ExpiresAt)> _scoreCache
        = new(StringComparer.OrdinalIgnoreCase);

    public async Task<int> PasteAsync(IntelPasteConfig config, IReadOnlyList<string> names, CancellationToken ct)
    {
        var denylist = config.Denylist ?? [];
        var pilotSource = new CompositePilotIntelSource(esi, logger);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await ResolveAndPrintPilotAsync(name, pilotSource, denylist, config, seen, ct);
        }

        logger.LogInformation("Paste mode active. Monitoring clipboard for pilot names (Ctrl+C to stop).");
        var lastClipboardText = string.Empty;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var clipboardText = await TryReadClipboardTextAsync(ct);
                if (!string.IsNullOrWhiteSpace(clipboardText) && !string.Equals(lastClipboardText, clipboardText, StringComparison.Ordinal))
                {
                    foreach (var pilot in ExtractPotentialPilotNames(clipboardText))
                    {
                        await ResolveAndPrintPilotAsync(pilot, pilotSource, denylist, config, seen, ct);
                    }

                    lastClipboardText = clipboardText;
                }

                await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Paste monitoring stopped.");
        }

        return 0;
    }

    private async Task ResolveAndPrintPilotAsync(
        string pilot,
        IPilotIntelSource pilotSource,
        IReadOnlyList<DenylistEntry> denylist,
        IntelPasteConfig config,
        HashSet<string> seen,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pilot) || !seen.Add(pilot))
        {
            return;
        }

        var scored = await ResolvePilotScoreAsync(pilot, pilotSource, denylist, config, ct);
        PrintPilot(scored);
    }

    private async Task<PilotThreatScoreResult> ResolvePilotScoreAsync(
        string pilot,
        IPilotIntelSource source,
        IReadOnlyList<DenylistEntry> denylist,
        IntelPasteConfig config,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (_scoreCache.TryGetValue(pilot, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Result;
        }

        var intel = await source.ResolvePilotAsync(pilot, ct);
        var scored = _pilotScorer.Score(intel, denylist, now);
        _scoreCache[pilot] = (scored, now.AddMinutes(config.PilotScoreTtlMinutes));
        return scored;
    }

    private static IEnumerable<string> ExtractPotentialPilotNames(string clipboardText)
    {
        var separators = new[] { '\n', '\r', ',', ';', '\t' };
        return clipboardText.Split(separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<string?> TryReadClipboardTextAsync(CancellationToken ct)
    {
        var commands = new[]
        {
            "pbpaste",
            "xclip -selection clipboard -o",
            "powershell -NoProfile -Command \"Get-Clipboard -Raw\""
        };

        foreach (var command in commands)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "cmd" : "/bin/bash",
                    Arguments = OperatingSystem.IsWindows() ? $"/c {command}" : $"-lc \"{command}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = System.Diagnostics.Process.Start(psi);
                if (process is null) continue;
                var output = await process.StandardOutput.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output)) return output.Trim();
            }
            catch
            {
                // Try next clipboard command.
            }
        }

        return null;
    }

    private void PrintPilot(PilotThreatScoreResult r)
    {
        var band = r.Band.ToString().ToUpperInvariant();
        var corp = r.Intel.CorporationName ?? "Unknown";
        var alliance = r.Intel.AllianceName ?? "Unknown";

        var originalColor = Console.ForegroundColor;
        Console.ForegroundColor = GetBandColor(r.Band);
        Console.WriteLine($"THREAT: {band} ({r.Score}/100)  {r.Name}");
        Console.ForegroundColor = originalColor;

        foreach (var reason in r.Reasons.Take(2))
            Console.WriteLine($"  - {reason}");

        Console.WriteLine($"CORP/ALLIANCE: {corp} / {alliance}");
        Console.WriteLine();
    }

    private static ConsoleColor GetBandColor(ThreatBand band) => band switch
    {
        ThreatBand.Low => ConsoleColor.Green,
        ThreatBand.Med => ConsoleColor.Yellow,
        ThreatBand.High => ConsoleColor.Red,
        ThreatBand.Extreme => ConsoleColor.Magenta,
        _ => ConsoleColor.White
    };
}

internal sealed class CompositePilotIntelSource(IEsiClient esi, ILogger logger) : IPilotIntelSource
{
    private static readonly HashSet<string> HunterShips = ["Astero", "Stratios", "Loki", "Proteus", "Hecate", "Sabre", "Rapier", "Arazu"];

    public async Task<PilotIntel> ResolvePilotAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var charId = await esi.ResolveCharacterIdAsync(name, cancellationToken);
            if (charId is null) return EmptyIntel(name);

            var character = await esi.GetCharacterPublicAsync(charId.Value, cancellationToken);
            var corpName = character is null ? null : await esi.GetCorporationNameAsync(character.CorporationId, cancellationToken);
            var allianceName = character?.AllianceId is null ? null : await esi.GetAllianceNameAsync(character.AllianceId.Value, cancellationToken);

            var zkb = await ResolveZkillAsync(charId.Value, cancellationToken);
            return new PilotIntel(name, charId, character?.CorporationId, corpName, character?.AllianceId, allianceName,
                character?.SecurityStatus, zkb.Kills7d, zkb.Kills30d, zkb.ActivePvpKills, zkb.LowsecRatio,
                zkb.DangerRatio, zkb.GangRatio, zkb.LastPvpAt, zkb.HunterSeen, zkb.HunterShips, zkb.Notes);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed pilot intel lookup for {Pilot}", name);
            return EmptyIntel(name);
        }
    }

    private static PilotIntel EmptyIntel(string name) =>
        new(name, null, null, null, null, null, null, 0, 0, null, null, null, null, null, false, [], []);

    private static async Task<(int Kills7d, int Kills30d, int? ActivePvpKills, double? LowsecRatio, int? DangerRatio, int? GangRatio, DateTimeOffset? LastPvpAt, bool HunterSeen, IReadOnlyList<string> HunterShips, IReadOnlyList<string> Notes)> ResolveZkillAsync(long charId, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "magent-intel/1.0");

        var url = $"https://zkillboard.com/api/stats/characterID/{charId}/";
        using var resp = await client.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return (0, 0, null, null, null, null, null, false, [], ["zKillboard stats unavailable."]);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return (0, 0, null, null, null, null, null, false, [], ["zKillboard stats payload unexpected."]);

        var root = doc.RootElement;
        var now = DateTimeOffset.UtcNow;
        var kills7d = 0;
        var kills30 = 0;
        DateTimeOffset? last = null;

        if (root.TryGetProperty("months", out var months) && months.ValueKind == JsonValueKind.Object)
        {
            foreach (var month in months.EnumerateObject())
            {
                if (month.Value.ValueKind != JsonValueKind.Object) continue;
                if (!month.Value.TryGetProperty("year", out var y) || !y.TryGetInt32(out var year)) continue;
                if (!month.Value.TryGetProperty("month", out var m) || !m.TryGetInt32(out var monthNum)) continue;
                if (year <= 0 || monthNum is < 1 or > 12) continue;

                var destroyed = month.Value.TryGetProperty("shipsDestroyed", out var sd) && sd.TryGetInt32(out var v) ? v : 0;
                var monthStart = new DateTimeOffset(year, monthNum, 1, 0, 0, 0, TimeSpan.Zero);
                var nextMonth = monthStart.AddMonths(1);
                if (nextMonth >= now.AddDays(-30)) kills30 += destroyed;
                if (nextMonth >= now.AddDays(-7)) kills7d += destroyed;
                if (destroyed > 0) last = last is null || monthStart > last ? monthStart : last;
            }
        }

        var lowsecRatio = root.TryGetProperty("labels", out var labels)
            && labels.ValueKind == JsonValueKind.Object
            && labels.TryGetProperty("loc:lowsec", out var lowsecObj)
            && lowsecObj.ValueKind == JsonValueKind.Object
            && lowsecObj.TryGetProperty("shipsDestroyed", out var lowsecKills)
            && lowsecKills.TryGetInt32(out var lowsecDestroyed)
            && root.TryGetProperty("shipsDestroyed", out var totalShips)
            && totalShips.TryGetInt32(out var totalDestroyed)
            && totalDestroyed > 0
            ? (double)lowsecDestroyed / totalDestroyed
            : 99;

        var hunterShips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("topLists", out var topLists) && topLists.ValueKind == JsonValueKind.Array)
        {
            foreach (var list in topLists.EnumerateArray())
            {
                if (!list.TryGetProperty("type", out var t) || !string.Equals(t.GetString(), "shipType", StringComparison.OrdinalIgnoreCase)) continue;
                if (!list.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) continue;
                foreach (var ship in values.EnumerateArray())
                {
                    if (!ship.TryGetProperty("shipName", out var nameProp)) continue;
                    var shipName = nameProp.GetString();
                    if (!string.IsNullOrWhiteSpace(shipName) && HunterShips.Contains(shipName)) hunterShips.Add(shipName);
                }
            }
        }

        int? activePvpKills = null;
        if (root.TryGetProperty("activepvp", out var activePvp) && activePvp.ValueKind == JsonValueKind.Object
            && activePvp.TryGetProperty("kills", out var killsObj) && killsObj.ValueKind == JsonValueKind.Object
            && killsObj.TryGetProperty("count", out var count) && count.TryGetInt32(out var c))
        {
            activePvpKills = c;
        }

        var dangerRatio = root.TryGetProperty("dangerRatio", out var dr) && dr.TryGetInt32(out var danger) ? danger : 1;
        var gangRatio = root.TryGetProperty("gangRatio", out var gr) && gr.TryGetInt32(out var gang) ? gang : 1;

        return (kills7d, kills30, activePvpKills, lowsecRatio, dangerRatio, gangRatio, last, hunterShips.Count > 0, hunterShips.ToList(), []);
    }
}
