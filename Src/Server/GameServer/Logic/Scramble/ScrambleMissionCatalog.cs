namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Rebaked challenges, not recovered historical US mission values.</summary>
public static class ScrambleMissionCatalog
{
    public static bool IsLegacyMission(int id) => id is >= 990101 and <= 990510 && id % 100 is >= 1 and <= 10;
    public static bool IsMission(int id) => IsLegacyMission(id) || ScrambleDecemberMissions.IsMission(id);
    public static int RoundOf(int id) => IsLegacyMission(id) ? (id - 990000) / 100 : throw new ScrambleException("Unknown Christmas mission.");
    public static IReadOnlyList<ScrambleMission> All() => Enumerable.Range(1, 5).SelectMany(round =>
    {
        int factor = round >= 4 ? 4 : 3;
        ScrambleMission Make(int n, ScrambleMetric metric, long target, ScrambleGrant grant) => new(round, 990000 + round * 100 + n, metric, target, [grant]);
        return new[] {
            Make(1, ScrambleMetric.Wins, factor * 5, new(3, 0, 200)),
            Make(2, ScrambleMetric.Wins, factor * 15, new(3, 0, 400)),
            Make(3, ScrambleMetric.Wins, factor * 30, new(1, 20503, 2)),
            Make(4, ScrambleMetric.Defenses, 5, new(3, 0, 300)),
            Make(5, ScrambleMetric.Defenses, 15, new(1, 20504, 1)),
            Make(6, ScrambleMetric.Captures, 5, new(1, 20502, 2)),
            Make(7, ScrambleMetric.Captures, 15, new(3, 0, 500)),
            Make(8, ScrambleMetric.Plunders, 3, new(1, 25010, 1)),
            Make(9, ScrambleMetric.ClearedStages, 24, new(1, 20503, 1)),
            Make(10, ScrambleMetric.Contribution, round >= 4 ? 30000 : 25000, new(1, 20505, 1)) };
    }).ToArray();

    public static string Description(ScrambleMission mission) => mission.Metric switch {
        ScrambleMetric.Wins => $"Win {mission.Target} Christmas battles in round {mission.Round}.",
        ScrambleMetric.Defenses => $"Defend your team's map {mission.Target} times in round {mission.Round}.",
        ScrambleMetric.Captures => $"Collect {mission.Target} completed captures in round {mission.Round}.",
        ScrambleMetric.Plunders => $"Collect {mission.Target} completed plunders on the last day of round {mission.Round}.",
        ScrambleMetric.ClearedStages => $"Clear {mission.Target} different Christmas stages in round {mission.Round}.",
        _ => $"Earn {mission.Target.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} contribution in round {mission.Round}." };
}
