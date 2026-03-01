namespace Magent.Core;

public sealed class PilotThreatScorer
{
    public PilotThreatScoreResult Score(PilotIntel intel, IReadOnlyList<DenylistEntry> denylist, DateTimeOffset now)
    {
        var score = 0;
        var reasons = new List<string>();

        var kills = intel.RecentKills7d > 0 ? intel.RecentKills7d : intel.RecentKills30d;
        if (intel.ActivePvpKills is { } activeKills && activeKills > 0)
        {
            if (activeKills >= 30) { score += 20; reasons.Add($"Very active PvP profile ({activeKills} recent active kills)."); }
            else if (activeKills >= 10) { score += 12; reasons.Add($"Active PvP profile ({activeKills} recent active kills)."); }
            else { score += 6; reasons.Add($"Some current PvP activity ({activeKills} active kills)."); }
        }
        else
        {
            reasons.Add("Active PvP summary unavailable.");
        }

        if (kills >= 30) { score += 30; reasons.Add($"Heavy recent PvP activity ({kills} kills)."); }
        else if (kills >= 10) { score += 18; reasons.Add($"Moderate recent PvP activity ({kills} kills)."); }
        else if (kills > 0) { score += 8; reasons.Add($"Some recent PvP activity ({kills} kills)."); }
        else reasons.Add("Recent PvP activity unknown or none.");

        if (intel.LowsecKillRatio is { } lowsec)
        {
            if (lowsec >= 0.7) { score += 18; reasons.Add("Kills are mostly in lowsec."); }
            else if (lowsec >= 0.4) { score += 10; reasons.Add("Notable lowsec activity share."); }
        }
        else reasons.Add("Lowsec focus ratio unknown.");

        if (intel.LastPvpAt is { } last)
        {
            var age = now - last;
            if (age <= TimeSpan.FromHours(2)) { score += 20; reasons.Add("PvP activity within last 2h."); }
            else if (age <= TimeSpan.FromHours(24)) { score += 10; reasons.Add("PvP activity within last 24h."); }
        }
        else reasons.Add("Recent activity recency unknown.");

        if (intel.HunterShipSeen)
        {
            score += 12;
            reasons.Add($"Hunter ships detected ({string.Join(", ", intel.HunterShips.Take(3))}).");
        }

        if (intel.DangerRatio is { } danger)
        {
            if (danger >= 85) { score += 16; reasons.Add($"Very high danger ratio ({danger}%)."); }
            else if (danger >= 70) { score += 10; reasons.Add($"High danger ratio ({danger}%)."); }
            else if (danger >= 55) { score += 5; reasons.Add($"Elevated danger ratio ({danger}%)."); }
        }

        if (intel.GangRatio is { } gang && gang >= 80)
        {
            score += 4;
            reasons.Add($"Frequently operates in gangs ({gang}% gang ratio).");
        }

        if (intel.SecurityStatus is { } sec)
        {
            if (sec < -5) { score += 10; reasons.Add($"Very low security status ({sec:0.0})."); }
            else if (sec < -2) { score += 6; reasons.Add($"Low security status ({sec:0.0})."); }
        }
        else reasons.Add("Security status unknown.");

        foreach (var entry in denylist)
        {
            if (MatchesDenylist(entry, intel.Name, intel.CorporationName, intel.AllianceName))
            {
                score += Math.Max(1, entry.Weight);
                reasons.Add($"Denylist match: {entry.Type} {entry.Pattern}.");
            }
        }

        score = Math.Clamp(score, 0, 100);
        return new PilotThreatScoreResult(intel.Name, score, ThreatBanding.FromScore(score), reasons, intel);
    }

    private static bool MatchesDenylist(DenylistEntry entry, string name, string? corp, string? alliance)
    {
        var target = entry.Type.ToLowerInvariant() switch
        {
            "corp" => corp,
            "alliance" => alliance,
            _ => name
        };

        return !string.IsNullOrWhiteSpace(target)
            && target.Contains(entry.Pattern, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class AlertCooldownGate
{
    private readonly Dictionary<string, (ThreatBand Band, DateTimeOffset At)> _state = new(StringComparer.OrdinalIgnoreCase);

    public bool ShouldAlert(string key, ThreatBand band, DateTimeOffset now, TimeSpan cooldown)
    {
        if (!_state.TryGetValue(key, out var last))
        {
            _state[key] = (band, now);
            return true;
        }

        if (band > last.Band || now - last.At >= cooldown)
        {
            _state[key] = (band, now);
            return true;
        }

        return false;
    }
}
