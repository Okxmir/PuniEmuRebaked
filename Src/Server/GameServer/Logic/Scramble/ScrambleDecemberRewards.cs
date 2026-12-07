namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>December player event: explicit amounts, not the historical ×5 table.</summary>
public static class ScrambleDecemberRewards
{
    private const int FiveStar = 25007, Special = 25008, Soul = 20703, Skill = 28001;
    private const int Jibanyan = 9000084, Komasan = 9000085;
    private const int KomajiroSanta = (int)ScrambleDecemberMissions.Komajiro;
    private const int HolySoul = ScrambleChristmasItems.HolySoulSecret;

    public static IReadOnlyList<ScrambleReward> Contributions() => Enumerable.Range(1, 5).SelectMany(round =>
    {
        (int normalOne, int normalTwo, int greatOne, int greatTwo, int rare) = round switch
        {
            1 => (24001, 24003, 24009, 24011, 20914),
            2 => (24002, 24008, 24010, 24016, 20935),
            3 => (24005, 24004, 24013, 24012, 20102),
            4 => (24007, 24006, 24015, 24014, 20101),
            _ => (90056, 25019, FiveStar, 90057, 20940),
        };
        (int Target, ScrambleGrant Grant)[] rows =
        [
            (50, Item(20502)), (100, Money(500)), (200, Item(25010)), (350, Item(20503)),
            (600, Item(normalOne)), (900, Item(normalTwo)), (1300, Item(20503, 2)), (2000, Item(29002)),
            (2800, Money(1000)), (3600, Item(25009)), (4500, Item(20504)), (5500, Money(2000)),
            (6500, Item(25037)), (7500, Item(round is 1 or 3 ? 29003 : Skill)), (8750, Item(20505)),
            (10000, Item(greatOne)), (12000, Item(greatTwo)), (14000, Money(3000)), (16500, Item(rare)),
            (19000, Money(4500)), (22000, Youkai(round == 5 ? 2134020 : 2221020)), (25000, Item(Soul)),
        ];
        if (round == 5) rows = [..rows, (30000, Item(Skill)), (35000, Item(ScrambleChristmasItems.ParadiseExporb)), (40000, Item(90051))];
        return rows.Select((r, i) => new ScrambleReward(round, i + 1, r.Target, [r.Grant]));
    }).ToArray();

    public static IReadOnlyList<ScrambleRankingReward> Rankings() => Enumerable.Range(1, 5).SelectMany(round =>
    {
        bool firstTable = round is 1 or 3, fullTeamRewards = round is 1 or 3 or 5;
        ScrambleRankingReward Solo(int no, int min, int max, params ScrambleGrant[] grants) => new(round, no, ScrambleRankingKind.Individual, min, max, grants);
        ScrambleRankingReward Team(int rank, params ScrambleGrant[] grants) => new(round, 100 + rank, ScrambleRankingKind.Team, rank, rank, grants);
        // Boundaries written twice in the brief (25, 50, 100, 150, 200) go to
        // the higher bracket, so each player receives exactly one solo prize.
        return new[] {
            firstTable ? Solo(1, 1, 5, Money(30000), Youkai(Jibanyan), Item(FiveStar, 5), Item(HolySoul)) :
                Solo(1, 1, 5, Money(60000), Youkai(Jibanyan), Item(Special, 3), Item(HolySoul), Item(ScrambleChristmasItems.Cigatana)),
            firstTable ? Solo(2, 6, 15, Money(25000), Youkai(Komasan), Item(FiveStar, 5), Item(Soul, 4)) :
                Solo(2, 6, 15, Money(50000), Youkai(Jibanyan), Item(Special, 2), Item(HolySoul)),
            firstTable ? Solo(3, 16, 25, Money(20000), Youkai(KomajiroSanta), Item(FiveStar, 4), Item(Soul, 3)) :
                Solo(3, 16, 25, Money(40000), Youkai(KomajiroSanta), Item(Special, 2), Item(Soul, 4)),
            firstTable ? Solo(4, 26, 50, Money(15000), Youkai(KomajiroSanta), Item(FiveStar, 3), Item(Soul, 2)) :
                Solo(4, 26, 50, Money(30000), Youkai(KomajiroSanta), Item(Special), Item(Soul, 3)),
            firstTable ? Solo(5, 51, 100, Money(10000), Item(FiveStar, 2), Item(Soul, 2)) :
                Solo(5, 51, 100, Money(20000), Item(FiveStar, 3), Item(Soul, 3)),
            firstTable ? Solo(6, 101, 150, Money(9000), Item(FiveStar), Item(Soul)) :
                Solo(6, 101, 150, Money(15000), Item(FiveStar, 2), Item(Soul, 2)),
            firstTable ? Solo(7, 151, 200, Money(8000), Item(FiveStar)) :
                Solo(7, 151, 200, Money(10000), Item(FiveStar), Item(Soul)),
            Solo(8, 201, 500, Money(5000)),
            fullTeamRewards ? Team(1, Item(ScrambleChristmasItems.ParadiseExporb), Item(Skill), Money(20000)) :
                Team(1, Item(ScrambleChristmasItems.ParadiseExporb), Money(10000)),
            fullTeamRewards ? Team(2, Item(20505), Item(Skill), Money(10000)) : Team(2, Item(20505), Money(5000)),
            Team(3, Item(20503), Money(fullTeamRewards ? 3000 : 2000)),
        };
    }).ToArray();

    private static ScrambleGrant Item(int id, int count = 1) => new(1, id, count);
    private static ScrambleGrant Money(int count) => ScrambleYMoney.Reward(count);
    private static ScrambleGrant Youkai(int id) => new(2, id, 1);
}
