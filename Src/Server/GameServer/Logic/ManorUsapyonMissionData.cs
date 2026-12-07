using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Normal missions. Each journey advances only after claiming its current reward.</summary>
public static class ManorUsapyonMissionData
{
    public const int UsapyonId = 2597000;
    public const int UsapyonBlasterId = 2471000;
    public const int DidgeaiStageId = 1800013;
    public const int CorptainStageId = 1800015;
    private static readonly long[] Banquet = [2198000, 2220000, 2171010, 2168000, 2206000, 2158000];
    private static readonly long[] BusterTeam = [UsapyonId, 2238000, 2152000, 2133000, 2177000];
    private enum Objective { Banquet, Stars, Wicked, RankA, Mastery, Clear, Uses, Level, Finish, Score, Shady, Damage, BusterTeam, Final }
    private sealed record Reward(string Name, RewardType Type, int Id, int Count = 1);
    private sealed record Definition(int Id, string Name, string Description, Objective Kind,
        Reward Reward, int Target = 1, int Stage = 0, int Youkai = UsapyonId, int Chain = 0);

    private static Reward Item(string name, int id, int count = 1) => new(name, RewardType.Item, id, count);
    private static Reward Money(int count) => new("Y-Money", RewardType.YMoney, 0, count);
    private static Reward Youkai(string name, int id) => new(name, RewardType.Yokai, id);
    private static Definition Journey(int step, string title, string text, Objective kind, Reward reward, int target = 1, int stage = 0) =>
        new(974100 + step, "The epic journey of Usapyon - " + title, text, kind, reward, target, stage, Chain: 1);
    private static Definition Blaster(int step, string text, int stage) =>
        new(974200 + step, "Usapyon Blaster " + step, text, Objective.Clear,
            Youkai("Usapyon Blaster", UsapyonBlasterId), Stage: stage, Youkai: UsapyonBlasterId, Chain: 2);

    private static readonly Definition[] Definitions =
    [
        new(974001, "The Banquet", "Defeat <R>Chirpster</R> with five members of the banquet.", Objective.Banquet, Item("Special Coin", 25008)),
        new(974002, "Old Mansion - all stars", "Collect <R>all 45 stars</R> in Old Mansion - Interior, including the hidden stages.", Objective.Stars, Youkai("Slacka-slash", 2107010), 45),
        new(974003, "Corptain tribe challenge", "Defeat <R>Corptain</R> with a full team of <R>Wicked</R> Yo-kai.", Objective.Wicked, Item("Mega Exporb", 20504, 4)),
        new(974004, "Corptain rank challenge", "Defeat <R>Corptain</R> with a full team of <R>Rank A</R> Yo-kai.", Objective.RankA, Item("Mystery Coin", 25009, 4)),
        new(974005, "Corptain mastery", "Defeat <R>Corptain</R> with five Yo-kai of the <R>same tribe</R>, all <R>Rank A or lower</R>, without continuing.", Objective.Mastery, Item("Super Soul Secrets", 29001)),
        Journey(1, "Training", "Clear <R>Stage 16</R> with <R>Usapyon</R> on your team.", Objective.Clear, Item("Double Burger", 10503), stage: 1002001),
        Journey(2, "Pew pew", "Use <R>Usapyon's Soultimate Move 10 times</R>.", Objective.Uses, Money(400), 10),
        Journey(3, "Starter", "Raise <R>Usapyon to Level 10</R>.", Objective.Level, Item("Blue Coin", 24006), 10),
        Journey(4, "Finisher", "Finish a stage with <R>Usapyon's Soultimate Move</R>.", Objective.Finish, Item("Medium Exporb", 20502)),
        Journey(5, "A little score", "Score <R>100,000 or more</R> in one stage with <R>Usapyon</R> on your team.", Objective.Score, Item("Score Charm", 40001), 100000),
        Journey(6, "Workout", "Raise <R>Usapyon to Level 20</R>.", Objective.Level, Item("Thrill Coin", 25019), 20),
        Journey(7, "Synergy", "Clear a stage with a full team of <R>Shady</R> Yo-kai, including <R>Usapyon</R>.", Objective.Shady, Item("Medium Exporb", 20502)),
        Journey(8, "Nice shot", "Deal a total of <R>2,500 damage or more</R> with <R>Usapyon</R> in a single battle.", Objective.Damage, Item("Mini Soul Secrets", 29002), 2500),
        Journey(9, "Stats up", "Raise <R>Usapyon to Level 30</R>.", Objective.Level, Item("Mystery Coin", 25009), 30),
        Journey(10, "Arena fight", "Clear <R>Hidden Stage 15 in Yo-kai World</R> with <R>Usapyon</R> on your team.", Objective.Clear, Money(800), stage: 1008025),
        Journey(11, "Mid score", "Score <R>600,000 or more</R> in one stage with <R>Usapyon</R> on your team.", Objective.Score, Item("Mini Soul Secrets", 29002), 600000),
        Journey(12, "Buster team", "Defeat <R>Sproink</R> with <R>Usapyon, Sgt. Burly, Jibanyan, Blizzaria, and Happierre</R>, without continuing.", Objective.BusterTeam, Item("Five-Star Coin", 25007), stage: 1003025),
        Journey(13, "I'm good now", "Raise <R>Usapyon to Level 40</R>.", Objective.Level, Item("Cheerful Coin", 25037), 40),
        Journey(14, "Headshot", "Deal a total of <R>6,000 damage or more</R> with <R>Usapyon</R> in a single battle.", Objective.Damage, Item("Small Soul Secrets", 29003), 6000),
        Journey(15, "Super training", "Finish <R>Stage 330</R> with <R>Usapyon's Soultimate Move</R>.", Objective.Finish, Item("Mega Exporb", 20504), stage: 1014018),
        Journey(16, "High score", "Score <R>1,200,000 or more</R> in one stage with <R>Usapyon</R> on your team.", Objective.Score, Item("Cosmic donut", 12104, 2), 1200000),
        Journey(17, "Full potential", "Raise <R>Usapyon to Level 50</R>.", Objective.Level, Item("Blue Coin G", 24014), 50),
        Journey(18, "Keep an eye on", "Clear <R>Hidden Stage 33</R> with <R>Usapyon</R> on your team.", Objective.Clear, Item("Holy Exporb", 20505), stage: 1015030),
        Journey(19, "Killshot", "Deal a total of <R>10,000 damage or more</R> with <R>Usapyon</R> in a single battle.", Objective.Damage, Money(2000), 10000),
        Journey(20, "Best score", "Score <R>2,000,000 or more</R> in one stage with <R>Usapyon</R> on your team.", Objective.Score, Item("Soul Secrets", 20703), 2000000),
        Journey(21, "Gun final fight", "Finish <R>Yopple-Bot</R> with <R>Usapyon's Soultimate Move</R>, without continuing.", Objective.Final, Youkai("Komajiro Blaster", 2456010), stage: 1015028),
        Blaster(1, "Eliminate the hot-spring menace with <R>Usapyon Blaster</R>.", 1003025),
        Blaster(2, "Eliminate the source of the sewer breeze with <R>Usapyon Blaster</R>.", 2005009),
        Blaster(3, "Eliminate the menace of the great tower with <R>Usapyon Blaster</R>.", 1007025),
        Blaster(4, "Stop the conflict between the clans with <R>Usapyon Blaster</R>.", 1011028),
        Blaster(5, "Eliminate the Yo-kai Watch thieves with <R>Usapyon Blaster</R>.", 1012013),
        Blaster(6, "Eliminate the one hiding in the rubble with <R>Usapyon Blaster</R>.", 1013023),
        Blaster(7, "Put an end to Yopple's madness with <R>Usapyon Blaster</R>.", 1015028),
    ];
    private static readonly IReadOnlyDictionary<int, Definition> ById = Definitions.ToDictionary(d => d.Id);
    private static readonly Lazy<IReadOnlyDictionary<long, YwpMstYoukai>> YoukaiMaster = new(() =>
        new TableParser<YwpMstYoukai>(JObject.Parse(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"])["tableData"]!.ToString())
            .Items.GroupBy(y => y.YoukaiId).ToDictionary(g => (long)g.Key, g => g.First()));
    public static bool IsMission(int id) => ById.ContainsKey(id);

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var json = JObject.Parse(cache["ywp_mst_mission"]);
        var rows = json["tableData"]!.ToString().Split('*', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(r => r.Split('|')[0]).ToDictionary(g => g.Key, g => g.First());
        foreach (var d in Definitions)
        {
            MissionType type = d.Kind switch
            {
                Objective.Stars => MissionType.CollectStarsInMap,
                Objective.Level => MissionType.GetSpecificYokaiToLevel,
                Objective.Uses => MissionType.DoTotalSoults,
                Objective.Score => MissionType.CollectTotalScore,
                Objective.Wicked or Objective.Shady => MissionType.DefeatBossWithTribe,
                Objective.RankA or Objective.Mastery => MissionType.ClearStageWithRank,
                _ => MissionType.CompleteStageInSeconds,
            };
            rows[d.Id.ToString()] = string.Join('|', d.Id, 1, d.Name, d.Description,
                "", "", 1, 0, 0, 0, 0, (int)type, 0, 0, 0,
                d.Reward.Name, (int)d.Reward.Type, d.Reward.Id, d.Reward.Count, 0);
        }
        json["tableData"] = string.Join('*', rows.Values.OrderBy(r => int.Parse(r.Split('|')[0])));
        cache["ywp_mst_mission"] = json.ToString(Newtonsoft.Json.Formatting.None);
    }

    public static bool EnsureUserMissions(TableParser<YwpUserMission> missions)
    {
        bool changed = false;
        foreach (var group in Definitions.GroupBy(d => d.Chain))
        {
            bool blocked = false;
            foreach (var d in group)
            {
                var row = missions.Items.FirstOrDefault(m => m.MissionID == d.Id);
                bool acquired = row?.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired;
                int appear = !acquired && (d.Chain == 0 || !blocked) ? 1 : 0;
                if (row == null && appear == 1)
                {
                    row = new YwpUserMission { MissionID = d.Id, SeqNo = 1000000 + d.Id,
                        IsAppear = 1, MissionParamTarget = d.Target, NewStatus = MissionNewStatus.None };
                    missions.Items.Add(row);
                    changed = true;
                }
                if (row != null)
                {
                    if (row.IsAppear != appear || row.MissionParamTarget != d.Target || row.SeqNo != 1000000 + d.Id)
                    {
                        row.IsAppear = appear;
                        row.MissionParamTarget = d.Target;
                        row.SeqNo = 1000000 + d.Id;
                        changed = true;
                    }
                }
                if (!acquired) blocked = true;
            }
        }
        return changed;
    }

    public static void RefreshOwnedProgress(TableParser<YwpUserMission> missions, TableParser<YwpUserYoukai> owned)
    {
        UpdateLevelProgress(missions, UsapyonId, owned.Items.FirstOrDefault(y => y.YoukaiId == UsapyonId)?.Level ?? 0);
        var sewer = missions.Items.FirstOrDefault(m => m.MissionID == 973008 && m.IsAppear == 1
            && m.MissionCompleteStatus == MissionCompleteStatus.NotComplete);
        if (sewer != null && owned.Items.Any(y => y.YoukaiId == 2199020)) SetMaximum(sewer, 1);
    }

    public static void UpdateLevelProgress(TableParser<YwpUserMission> missions, long youkaiId, int level)
    {
        if (youkaiId != UsapyonId) return;
        foreach (var row in Active(missions))
            if (ById[row.MissionID].Kind == Objective.Level) SetMaximum(row, level);
    }

    public static void RefreshStarProgress(TableParser<YwpUserMission> missions, TableParser<YwpUserStage> stages)
    {
        var row = Active(missions).FirstOrDefault(m => m.MissionID == 974002);
        if (row == null) return;
        int stars = stages.Items.Where(s => s.StageId >= 1800001 && s.StageId <= 1800015)
            .GroupBy(s => s.StageId).Sum(g => g.Max(s => Math.Clamp(s.Star1, 0, 1) + Math.Clamp(s.Star2, 0, 1) + Math.Clamp(s.Star3, 0, 1)));
        SetMaximum(row, stars);
    }

    public static void UpdateBattleProgress(TableParser<YwpUserMission> missions, GameEndRequest battle, bool won, int continues)
    {
        var results = battle.UserYoukaiResultList ?? [];
        var ids = results.Select(y => y.YoukaiId).ToHashSet();
        bool fullTeam = results.Count == 5 && ids.Count == 5;
        var team = ids.Select(id => YoukaiMaster.Value.GetValueOrDefault(id)).ToList();
        bool knownTeam = fullTeam && team.All(y => y != null);
        bool OnlyTribe(int tribe) => knownTeam && team.All(y => y!.YoukaiKind == tribe);
        foreach (var row in Active(missions))
        {
            var d = ById[row.MissionID];
            bool hasYoukai = ids.Contains(d.Youkai);
            bool stageMatches = d.Stage == 0 || battle.StageId == d.Stage;
            var result = results.FirstOrDefault(y => y.YoukaiId == d.Youkai);
            bool completed = d.Kind switch
            {
                Objective.Banquet => won && battle.StageId == DidgeaiStageId && fullTeam && ids.All(Banquet.Contains),
                Objective.Wicked => won && battle.StageId == CorptainStageId && OnlyTribe(10),
                Objective.RankA => won && battle.StageId == CorptainStageId && knownTeam && team.All(y => y!.YoukaiRarity == RarityType.RarityA),
                Objective.Mastery => won && battle.StageId == CorptainStageId && continues == 0 && knownTeam
                    && team.All(y => y!.YoukaiRarity >= RarityType.RarityE && y.YoukaiRarity <= RarityType.RarityA)
                    && team.Select(y => y!.YoukaiKind).Distinct().Count() == 1,
                Objective.Clear => won && stageMatches && hasYoukai,
                Objective.Finish => won && stageMatches && hasYoukai && FinishedWith(battle, d.Youkai),
                Objective.Final => won && stageMatches && hasYoukai && continues == 0 && FinishedWith(battle, d.Youkai),
                Objective.Shady => won && hasYoukai && OnlyTribe(6),
                Objective.BusterTeam => won && stageMatches && continues == 0 && fullTeam && ids.SetEquals(BusterTeam),
                _ => false,
            };
            if (completed) SetMaximum(row, d.Target);
            if (!hasYoukai) continue;
            if (d.Kind == Objective.Uses)
                SetMaximum(row, (int)Math.Min(d.Target, (long)row.MissionParamProgress + Math.Max(0, result!.SkillUseNum)));
            if (d.Kind == Objective.Score) SetMaximum(row, battle.Score);
            // Count only Usapyon's total for this battle, never totals across battles or teammates.
            if (d.Kind == Objective.Damage) SetMaximum(row, result!.DamageTotal);
        }
    }

    private static bool FinishedWith(GameEndRequest battle, int youkaiId)
    {
        var enemies = battle.EnemyYoukaiResultList;
        if (enemies == null || enemies.Count == 0) return false;
        var last = enemies.OrderByDescending(e => e.DeadEndOrder).First();
        return last.DeadEndType == youkaiId;
    }

    private static IEnumerable<YwpUserMission> Active(TableParser<YwpUserMission> missions) =>
        missions.Items.Where(m => IsMission(m.MissionID) && m.IsAppear == 1 && m.MissionCompleteStatus == MissionCompleteStatus.NotComplete);
    private static void SetMaximum(YwpUserMission row, int value)
    {
        row.MissionParamProgress = Math.Clamp(Math.Max(row.MissionParamProgress, value), 0, row.MissionParamTarget);
        if (row.MissionParamProgress >= row.MissionParamTarget)
            row.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }
}
