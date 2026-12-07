namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>
/// Original US values where recovered; remaining rows are the Rebaked balance
/// authorized on 30 Oct 2026. See Origin for per-row provenance. The balanced
/// rows are not a reconstruction of unpublished historical server values.
/// The legacy expanded tables also apply the current Scramble Y-Money uplift.
/// </summary>
public static class ScrambleChristmasRewards
{
    public const int RankingYMoneyMultiplier = 5;
    public const string Source = "https://www.youtube.com/watch?v=mHcINjrLTyA";
    public const string RoundTwoSource = "https://www.youtube.com/watch?v=Sj1XcUUhBVg";
    public const string RoundThreeSource = "https://www.youtube.com/watch?v=Ov4GpRb2J6I";

    public static IReadOnlyList<ScrambleReward> ContributionAll() => Enumerable.Range(1, 5)
        .SelectMany(round => ContributionRoundOne().Select(reward =>
        {
            ScrambleGrant grant = reward.Grants.Single();
            if (round == 2) grant = reward.RewardNo switch {
                1 => Money(300), 2 => Item(20502), 4 => Item(40002),
                8 => Item(24005), _ => grant };
            if (round == 3) grant = reward.RewardNo switch {
                5 => Item(40003), 8 => Item(24002), _ => grant };
            if (round == 4) grant = reward.RewardNo switch {
                1 => Money(300), 2 => Item(20502), 5 => Item(40002),
                8 => Item(24006), _ => grant };
            if (round == 5) grant = reward.RewardNo switch {
                5 => Item(40003), 8 => Item(24007), 22 => Item(29001), _ => grant };
            // Preserve every recovered US threshold. Later undocumented rounds
            // ask for sustained play, with four days for rounds four and five.
            long target = round switch {
                2 when reward.RewardNo > 4 => reward.RequiredContribution * 110 / 100,
                4 => reward.RequiredContribution * 120 / 100,
                5 => reward.RequiredContribution * 140 / 100,
                _ => reward.RequiredContribution };
            return reward with { Round = round, RequiredContribution = target, Grants = new[] { ScrambleYMoney.Boost(grant) } };
        })).ToArray();

    public static IReadOnlyList<ScrambleRankingReward> RankingAll() => Enumerable.Range(1, 5)
        .SelectMany(round => RankingRoundOne().Select(reward =>
        {
            // Same brackets for all three teams. Cross-team equivalence in later
            // rounds is a Rebaked choice; only the shown Blue R2 / Red R3 tables
            // establish the original values for those particular teams.
            int greatCoin = new[] { 24012, 24013, 24010, 24014, 24015 }[round - 1];
            int coin = new[] { 24004, 24005, 24002, 24006, 24007 }[round - 1];
            var grants = reward.Grants.Select(g => g.Type == 1 && g.Id == 24012 ? g with { Id = greatCoin } :
                g.Type == 1 && g.Id == 24004 ? g with { Id = coin } :
                g.Type == 2 && g.Id == 2536000 && round is 2 or 4 ? g with { Id = 2589000 } : g).ToArray();
            if (round is 3 or 5 && reward.Kind == ScrambleRankingKind.Individual && reward.MinimumRank == 1)
                grants = [Money(5000), Youkai(9000084), Item(greatCoin, 3), Item(29001)];
            grants = grants.Select(g => g.Type == 3
                ? ScrambleYMoney.Boost(g with { Count = checked(g.Count * RankingYMoneyMultiplier) }) : g).ToArray();
            return reward with { Round = round, Grants = grants };
        })).ToArray();

    public static string Origin(int round, int rewardNo, bool ranking, int team = 0)
    {
        if (round == 1) return Source;
        if (!ranking && round == 2 && rewardNo <= 4) return RoundTwoSource;
        if (!ranking && round == 3) return RoundThreeSource;
        if (ranking && round == 2 && team == 2 && (rewardNo is 1 or 2 or 102)) return RoundTwoSource;
        if (ranking && round == 3 && team == 1 && rewardNo is >= 1 and <= 8) return RoundThreeSource;
        return "Rebaked balance — authorized 2026-10-30";
    }

    public static IReadOnlyList<ScrambleReward> ContributionRoundOne() =>
    [
        Reward(1, 50, Item(20502)), Reward(2, 100, Money(300)),
        Reward(3, 200, Item(25010)), Reward(4, 350, Item(20503)),
        Reward(5, 600, Item(40001)), Reward(6, 900, Money(500)),
        Reward(7, 1300, Item(20503, 2)), Reward(8, 2000, Item(24004)),
        Reward(9, 2800, Money(700)), Reward(10, 3600, Item(25019)),
        Reward(11, 4500, Item(20504)), Reward(12, 5500, Money(900)),
        Reward(13, 6500, Item(25037)), Reward(14, 7500, Item(20505)),
        Reward(15, 8750, Item(25007)), Reward(16, 10000, Youkai(2179000)),
        Reward(17, 12500, Item(20505, 2)), Reward(18, 15000, Money(1300)),
        Reward(19, 17500, Item(20505, 3)), Reward(20, 20000, Item(25008)),
        Reward(21, 22500, Youkai(2274010)), Reward(22, 25000, Item(20703))
    ];

    public static IReadOnlyList<ScrambleRankingReward> RankingRoundOne() =>
    [
        Individual(1, 1, 5, Money(5000), Youkai(9000084), Item(24012, 3), Item(27019, 2)),
        Individual(2, 6, 15, Money(4500), Youkai(2536000), Item(24012, 3), Item(27019)),
        Individual(3, 16, 25, Money(4000), Youkai(2536000), Item(24012, 3), Item(20703)),
        Individual(4, 26, 35, Money(3000), Youkai(2536000), Item(24012, 2), Item(20703)),
        Individual(5, 36, 50, Money(2000), Youkai(2531000), Item(24012, 2), Item(20703)),
        Individual(6, 51, 75, Money(1500), Youkai(2531000), Item(24012, 2), Item(20505)),
        Individual(7, 76, 100, Money(1500), Youkai(2531000), Item(24012), Item(20505)),
        Individual(8, 101, 150, Money(1000), Youkai(2531000), Item(25007), Item(20505)),
        Individual(9, 151, 250, Money(1000), Item(25007), Item(20505)),
        Individual(10, 251, 500, Money(1000), Item(25007), Item(20504)),
        Individual(11, 501, 1000, Money(900), Item(25009), Item(20504)),
        Individual(12, 1001, 2500, Money(800), Item(25009), Item(20503)),
        Individual(13, 2501, 5000, Money(700), Item(25010), Item(20503)),
        Individual(14, 5001, 10000, Money(600), Item(25010), Item(20502)),
        Individual(15, 10001, 25000, Money(500), Item(24004), Item(20502)),
        Individual(16, 25001, 50000, Money(300), Item(24004), Item(20501)),
        new(1, 101, ScrambleRankingKind.Team, 1, 1, [Money(5000)]),
        new(1, 102, ScrambleRankingKind.Team, 2, 2, [Money(2500)]),
        new(1, 103, ScrambleRankingKind.Team, 3, 3, [Money(1000)])
    ];

    private static ScrambleReward Reward(int number, long target, params ScrambleGrant[] grants) => new(1, number, target, grants);
    private static ScrambleRankingReward Individual(int number, int min, int max, params ScrambleGrant[] grants) =>
        new(1, number, ScrambleRankingKind.Individual, min, max, grants);
    private static ScrambleGrant Item(long id, int count = 1) => new(1, id, count);
    private static ScrambleGrant Money(int count) => new(3, 0, count);
    private static ScrambleGrant Youkai(long id) => new(2, id, 1);
}
