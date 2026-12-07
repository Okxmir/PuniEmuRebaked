using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class GlobalGlobuleCatalog
{
    public const int MapId = 3807;
    public const int FirstStage = MapId * 1000 + 1;
    public const int BossStage = FirstStage + 4;
    public const int Punikoma = 2696000;
    public const int Punijiro = 2940000;
    public const int Puninyan = 2695000;
    public const int Punifuyu = 2939000;
    public const int MegaPuninyan = 9002485;
    public const int MeganyanStage = 1010023;
    public const int SkillSecret = 28001;
    public const string BossClearsMetric = "bossClears";
    private const int FirstMissionId = 991001;
    private const int GlobalChain = 8;

    public sealed record Prize(RewardType Type, int Id, int Count, string Label);
    public sealed record Star(ConditionType Type, int Value, string Label);
    public sealed record Stage(int Id, int Youkai, string Name, int Hp, int Attack, int Seconds,
        Prize FirstReward, Star[] Stars);
    public enum Objective { Metric, Owned, Clear, Stars, AllStars, BossClears }
    public sealed record Mission(int Id, int Chain, string Name, string Description, string Metric,
        long Target, Prize Prize, Objective Objective = Objective.Metric, int Parameter = 0, bool Global = false,
        int? Prerequisite = null);

    public static readonly Stage[] Stages =
    [
        new(FirstStage, Punikoma, "Punikoma", 9815, 338, 5, Item(20504, "Mega Exporb"),
            [Score(150000), new(ConditionType.MinSize, 16, "Get a Wib Wob to Size 16 or Bigger"),
             new(ConditionType.FinishWithSoult, 0, "Finish With a Soultimate Move")]),
        new(FirstStage + 1, Punijiro, "Punijiro", 12146, 450, 6, Item(40001, "Score Charm", 5),
            [Score(200000), new(ConditionType.MinLinkSize, 15, "Link 15 or More Wib Wobs"),
             new(ConditionType.MinCombo, 21, "Get a Combo of 21 or More")]),
        new(FirstStage + 2, Puninyan, "Puninyan", 14067, 405, 5, Item(25019, "Thrill Coin"),
            [Score(250000), new(ConditionType.MaxClearTime, 110, "Finish Within 110 Seconds"),
             new(ConditionType.MinBonusBalls, 9, "Get 9 or More Bonus Balls")]),
        new(FirstStage + 3, Punifuyu, "Punifuyu", 16394, 508, 6, Item(20505, "Holy Exporb"),
            [Score(300000), new(ConditionType.MaxPuniErase, 100, "Pop 100 Wib Wobs or Less"),
             new(ConditionType.MinFeverCount, 2, "Enter Fever Time 2 Times or More")]),
        new(BossStage, MegaPuninyan, "Mega Puninyan", 44574, 526, 7, Item(20703, "Soul Secrets"),
            [Score(1000000), new(ConditionType.UsedYoukai, Punifuyu, "Clear With Punifuyu in Your Team"),
             new(ConditionType.FinishWithSpecificYoukaiSoult, 2152000, "Finish With Paws of Fury")]),
    ];

    public static readonly IReadOnlyList<Mission> Missions = BuildMissions();
    public static bool IsStage(long id) => id is >= FirstStage and <= BossStage;
    public static bool IsMission(int id) => id >= FirstMissionId && id < FirstMissionId + Missions.Count;
    public static bool IsGlobule(long id) => Stages.Any(stage => stage.Youkai == id);

    private static List<Mission> BuildMissions()
    {
        var missions = new List<Mission>();
        void Add(int chain, string name, string description, string metric, long target, Prize prize,
            Objective objective = Objective.Metric, int parameter = 0, bool global = false, int? prerequisite = null) =>
            missions.Add(new(FirstMissionId + missions.Count, chain, name, description, metric, target, prize, objective, parameter, global, prerequisite));
        void AddContribution(int globalStep, string name, string description, string metric, long target, Prize prize,
            Objective objective = Objective.Metric) =>
            Add(0, name, description, metric, target, prize, objective, prerequisite: FirstMissionId + globalStep - 1);

        Add(GlobalChain, "1/8 Global Scoring", "Score 50,000,000,000 points together. Progress is shown in millions.", "score", 50_000_000_000, Yokai(Punikoma, "Punikoma"), global: true);
        Add(GlobalChain, "2/8 Global Soultimate", "Use 50,000 Soultimates together.", "soultimates", 50_000, Yokai(Punijiro, "Punijiro"), global: true);
        Add(GlobalChain, "3/8 Global Bonus Ball", "Make 70,000 bonus balls together.", "bonusBalls", 70_000, Yokai(Puninyan, "Puninyan"), global: true);
        Add(GlobalChain, "4/8 Global Healing", "Heal 3,000,000 HP together.", "healing", 3_000_000, Yokai(Punifuyu, "Punifuyu"), global: true);
        Add(GlobalChain, "5/8 Global Damage", "Deal 300,000,000 damage together.", "damage", 300_000_000, Item(29001, "Super Soul Secrets"), global: true);
        Add(GlobalChain, "6/8 Global Tanking", "Take 2,000,000 damage together.", "tanking", 2_000_000, Item(SkillSecret, "Skill Secret"), global: true);
        Add(GlobalChain, "7/8 Global Fever", "Enter Fever Time 10,000 times together.", "fever", 10000, Item(55002, "Super Soul Secrets S"), global: true);
        Add(GlobalChain, "8/8 Final Global Quest Rush", "Beat Mega Puninyan's stage 2,000 times together.", BossClearsMetric, 2_000, Item(90051, "Croissant Coin"), Objective.BossClears, global: true);

        (int Coin, int GreatCoin, string Color, string Metric, int Goal, string Description)[] dojo =
        [
            (24005, 24013, "Green", "wibblekomaSoultimates", 10, "Use Punikoma's Soultimate 10 times."),
            (24003, 24011, "Orange", "bonusBalls", 30, "Make 30 bonus balls."),
            (24008, 24016, "Light Blue", "healing", 5000, "Heal 5,000 HP."),
            (24001, 24009, "Red", "damage", 50000, "Deal 50,000 damage."),
        ];
        for (int i = 0; i < dojo.Length; i++)
        {
            var stage = Stages[i];
            var spec = dojo[i];
            string name = stage.Name + " Dojo ";
            Add(i + 1, name + "1", $"Befriend {stage.Name}.", "", 1, Item(spec.Coin, spec.Color + " Coin"), Objective.Owned, stage.Youkai);
            Add(i + 1, name + "2", $"Beat {stage.Name}'s stage.", "", 1, Money(500 + i * 100), Objective.Clear, stage.Id);
            Add(i + 1, name + "3", spec.Description, spec.Metric, spec.Goal, Item(29003, "Small Soul Secrets"));
            Add(i + 1, name + "4", $"Get all the stars in {stage.Name}'s stage.", "", 3, Item(spec.GreatCoin, spec.Color + " Coin G"), Objective.Stars, stage.Id);
            Add(i + 1, name + "5", $"Beat Mega Puninyan's stage with {stage.Name}.", BossWith(stage.Youkai), 1, Item(20703, "Soul Secrets"));
        }

        Add(5, "Mega Puninyan Dojo 1", "Befriend Mega Puninyan.", "", 1, Item(25008, "Special Coin"), Objective.Owned, MegaPuninyan);
        Add(5, "Mega Puninyan Dojo 2", "Score 2,000,000 with Mega Puninyan in the team.", "dekaBestScore", 2000000, Item(20505, "Holy Exporb", 3));
        Add(5, "Mega Puninyan Dojo 3", "Pop 3,000 Wib Wobs.", "pops", 3000, Item(SkillSecret, "Skill Secret"));
        Add(5, "Mega Puninyan Dojo 4", "Beat Meganyan's stage with the puni team!", "meganyanPuniTeam", 1, Money(4500));
        Add(5, "Mega Puninyan Dojo 5", "Beat Mega Puninyan's stage with Mega Puninyan.", BossWith(MegaPuninyan), 1, Item(29001, "Super Soul Secrets"));
        Add(0, "Mega Puninyan Low Rank Test", "Beat Mega Puninyan with only rank D or lower.", "lowRank", 1, Item(SkillSecret, "Skill Secret"));
        Add(0, "Mega Puninyan Tribe Test", "Beat Mega Puninyan with a team from each tribe.", "tribes", 9, Item(20703, "Soul Secrets"));
        Add(0, "Everyone in a Puni World!", "Clear all five stages in order using different Yo-kai every time.", "distinctTeams", 5, Item(25007, "Five-Star Coin", 3));
        Add(0, "Mega Puninyan World - All Stars", "Collect all 15 stars in Mega Puninyan World.", "", 15, Item(SkillSecret, "Skill Secret"), Objective.AllStars);

        int[] draws = [1, 5, 10, 20, 30, 50, 100];
        Prize[] coins = [Item(90053, "Spooky Coin"), Item(90054, "Demonic Coin"), Item(90053, "Spooky Coin", 3),
            Item(90057, "Wicked Coin G"), Item(90055, "Pumpkin Coin"), Item(90054, "Demonic Coin", 3), Item(90055, "Pumpkin Coin", 2)];
        for (int i = 0; i < draws.Length; i++)
            Add(6, $"Halloween Missing... {i + 1}", $"Play {draws[i]} times in the Oni Crank-a-kai.", "oniDraws", draws[i], coins[i]);
        for (int i = 0; i < 3; i++)
        {
            int target = i * 2 + 1;
            Add(7, $"Score Attack Attempts {i + 1}", $"Play Score Attack {target} times.", "scoreAttackAttempts", target,
                Item(20503 + i, new[] { "Large Exporb", "Mega Exporb", "Holy Exporb" }[i]));
        }
        Add(0, "Solo Contribution", "Score 50,000,000 points in total.", "score", 50000000, Item(SkillSecret, "Skill Secret"));

        AddContribution(1, "Solo Soultimate Contribution", "Use 500 Soultimates.", "soultimates", 500, Item(20505, "Holy Exporb"));
        AddContribution(2, "Solo Bonus Ball Contribution", "Make 2,000 bonus balls.", "bonusBalls", 2_000, Item(40003, "Time Ball Charm", 20));
        AddContribution(3, "Solo Heal Contribution", "Heal 35,000 HP.", "healing", 35_000, Money(4_500));
        AddContribution(4, "Solo Damage Contribution", "Deal 5,000,000 damage.", "damage", 5_000_000, Item(25007, "Five-Star Coin", 2));
        AddContribution(5, "Solo Tanking Contribution", "Take 200,000 damage.", "tanking", 200_000, Item(20703, "Soul Secrets"));
        AddContribution(6, "Solo Fever Contribution", "Enter Fever Time 100 times.", "fever", 100, Item(90057, "Wicked Coin G"));
        AddContribution(7, "Solo Final Quest Contribution", "Beat Mega Puninyan's stage 20 times.", BossClearsMetric, 20, Item(SkillSecret, "Skill Secret"), Objective.BossClears);
        return missions;
    }

    public static string BossWith(long id) => $"bossWith{id}";
    private static Star Score(int value) => new(ConditionType.MinScore, value, $"Score {value:N0} Points or More");
    private static Prize Item(int id, string label, int count = 1) => new(RewardType.Item, id, count, label);
    private static Prize Yokai(int id, string label) => new(RewardType.Yokai, id, 1, label);
    private static Prize Money(int count) => new(RewardType.YMoney, 0, count, $"{count} Y-Money");
}
