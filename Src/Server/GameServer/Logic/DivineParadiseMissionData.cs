using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Permanent Normal-tab missions for the seven floors of Divine Paradise.
/// Progress is owned by the server and is strictly limited to maps 2017-2023.
/// </summary>
public static class DivineParadiseMissionData
{
    public const int FirstMissionId = 971001;
    public const int LastMissionId = 971047;

    private const int FirstMapId = 2017;
    private const int LastMapId = 2023;
    private const int FirstNoContinueMarkerId = 971090;
    private const int LastNoContinueMarkerId = 971096;

    private static readonly int[] StageCounts = [17, 19, 19, 19, 21, 21, 23];
    private static readonly int[] BossStageIds =
        [2017017, 2018019, 2019019, 2020019, 2021021, 2022021, 2023023];

    private enum ObjectiveKind
    {
        ClearAllStages,
        CollectAllStars,
        FloorWins,
        ComboAndScore,
        BonusBallsAndScore,
        LinkAndScore,
        FeverAndScore,
        SoultimatesAndScore,
        BossNoContinue,
        BossSpeed,
        BossMaximumRank,
        BossSameTribe,
        BossNoContinueSameTribe,
        BossMaximumRankNoHealing,
        BossNoContinueMaximumRankNoHealing,
        AllStages,
        AllStars,
        AllBosses,
        AllBossesNoContinue,
        CompleteAllMissions,
    }

    private sealed record Reward(string Name, RewardType Type, int Id, int Count);

    private sealed record Definition(
        int MissionId,
        string Name,
        string Description,
        MissionType DisplayType,
        ObjectiveKind Objective,
        int Target,
        int MapId,
        int BossStageId,
        int FirstRequirement,
        int SecondRequirement,
        RarityType MaximumRank,
        Reward Reward);

    private static readonly IReadOnlyList<Definition> Definitions = BuildDefinitions();
    private static readonly IReadOnlyDictionary<int, Definition> DefinitionById =
        Definitions.ToDictionary(x => x.MissionId);

    public static bool IsMission(int missionId) =>
        (missionId >= FirstMissionId && missionId <= LastMissionId) ||
        (missionId >= FirstNoContinueMarkerId && missionId <= LastNoContinueMarkerId);

    public static bool IsDivineParadiseStage(int stageId)
    {
        int mapId = stageId / 1000;
        return mapId >= FirstMapId && mapId <= LastMapId;
    }

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        const string tableName = "ywp_mst_mission";
        if (!gamedataCache.TryGetValue(tableName, out string? rawJson)) return;

        var json = JsonConvert.DeserializeObject<Dictionary<string, object>>(rawJson);
        if (json == null || !json.TryGetValue("tableData", out object? tableDataValue)) return;

        var rowById = (tableDataValue?.ToString() ?? string.Empty)
            .Split('*', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(row => row.Split('|')[0], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (Definition definition in Definitions)
        {
            rowById[definition.MissionId.ToString(CultureInfo.InvariantCulture)] =
                BuildMasterRow(definition);
        }

        json["tableData"] = string.Join('*', rowById.Values.OrderBy(row =>
            int.Parse(row.Split('|')[0], CultureInfo.InvariantCulture)));
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
    }

    public static bool EnsureUserMissions(TableParser<YwpUserMission> userMission)
    {
        bool changed = false;
        foreach (Definition definition in Definitions)
        {
            changed |= EnsureMission(userMission, definition.MissionId,
                definition.Target, 1, MissionCompleteStatus.NotComplete);
        }

        // Invisible, already-acquired rows remember which guardians were
        // defeated without Continue. They never appear or create a badge.
        for (int markerId = FirstNoContinueMarkerId;
             markerId <= LastNoContinueMarkerId;
             markerId++)
        {
            changed |= EnsureMission(userMission, markerId, 1, 0,
                MissionCompleteStatus.NotComplete);
        }

        return changed;
    }

    private static bool EnsureMission(
        TableParser<YwpUserMission> userMission,
        int missionId,
        int target,
        int isAppear,
        MissionCompleteStatus initialStatus)
    {
        int seqNo = int.Parse($"1{missionId}", CultureInfo.InvariantCulture);
        YwpUserMission? existing = userMission.Items.FirstOrDefault(
            mission => mission.MissionID == missionId);
        if (existing == null)
        {
            userMission.Items.Add(new YwpUserMission
            {
                SeqNo = seqNo,
                MissionID = missionId,
                IsAppear = isAppear,
                MissionParamTarget = target,
                MissionParamProgress = 0,
                MissionCompleteStatus = initialStatus,
                NewStatus = MissionNewStatus.None,
            });
            return true;
        }

        bool changed = false;
        if (existing.SeqNo != seqNo) { existing.SeqNo = seqNo; changed = true; }
        if (existing.IsAppear != isAppear) { existing.IsAppear = isAppear; changed = true; }
        if (existing.MissionParamTarget != target)
        {
            existing.MissionParamTarget = target;
            existing.MissionParamProgress = Math.Min(existing.MissionParamProgress, target);
            changed = true;
        }
        return changed;
    }

    /// <summary>Rebuilds durable stage, star and global objectives.</summary>
    public static bool RefreshStageProgress(
        TableParser<YwpUserMission> userMission,
        TableParser<YwpUserStage> userStage)
    {
        bool changed = false;
        foreach (Definition definition in Definitions)
        {
            YwpUserMission? mission = userMission.Items.FirstOrDefault(
                row => row.MissionID == definition.MissionId);
            if (mission == null || mission.MissionCompleteStatus ==
                MissionCompleteStatus.CompleteRewardAcquired) continue;

            int? progress = definition.Objective switch
            {
                ObjectiveKind.ClearAllStages => CountClearedStages(
                    userStage, definition.MapId, StageCounts[definition.MapId - FirstMapId]),
                ObjectiveKind.CollectAllStars => CountStars(
                    userStage, definition.MapId, StageCounts[definition.MapId - FirstMapId]),
                ObjectiveKind.AllStages => StageCounts.Select((count, index) =>
                    CountClearedStages(userStage, FirstMapId + index, count)).Sum(),
                ObjectiveKind.AllStars => StageCounts.Select((count, index) =>
                    CountStars(userStage, FirstMapId + index, count)).Sum(),
                ObjectiveKind.AllBosses => BossStageIds.Count(stageId =>
                    IsStageCleared(userStage, stageId)),
                ObjectiveKind.AllBossesNoContinue => CountNoContinueMarkers(userMission),
                ObjectiveKind.CompleteAllMissions => Definitions.Count(other =>
                    other.MissionId != definition.MissionId &&
                    IsCompleted(userMission, other.MissionId)),
                _ => null,
            };

            if (progress.HasValue)
            {
                changed |= SetProgress(mission,
                    Math.Min(definition.Target, progress.Value));
            }
        }
        return changed;
    }

    public static void UpdateBattleProgress(
        TableParser<YwpUserMission> userMission,
        int stageId,
        int score,
        int combo,
        int bonusBalls,
        int maximumLink,
        int soultimates,
        int feverCount,
        int clearTimeSeconds,
        int continueCount,
        bool recoveredHp,
        IReadOnlyCollection<long> equippedYoukaiIds)
    {
        if (!IsDivineParadiseStage(stageId)) return;

        int mapId = stageId / 1000;
        IReadOnlyList<YwpMstYoukai>? equippedYoukai = null;

        // Persist the global no-Continue pilgrimage independently from the
        // individual challenge reward state.
        int bossIndex = Array.IndexOf(BossStageIds, stageId);
        if (bossIndex >= 0 && continueCount == 0)
        {
            YwpUserMission? marker = userMission.Items.FirstOrDefault(row =>
                row.MissionID == FirstNoContinueMarkerId + bossIndex);
            if (marker != null)
            {
                marker.MissionParamProgress = 1;
                marker.MissionCompleteStatus =
                    MissionCompleteStatus.CompleteRewardAcquired;
                marker.NewStatus = MissionNewStatus.None;
            }
        }

        foreach (YwpUserMission mission in userMission.Items)
        {
            if (!DefinitionById.TryGetValue(mission.MissionID, out Definition? definition) ||
                mission.MissionCompleteStatus != MissionCompleteStatus.NotComplete) continue;

            bool correctMap = definition.MapId == 0 || definition.MapId == mapId;
            bool correctBoss = definition.BossStageId == 0 || definition.BossStageId == stageId;

            switch (definition.Objective)
            {
                case ObjectiveKind.ClearAllStages:
                case ObjectiveKind.CollectAllStars:
                case ObjectiveKind.AllStages:
                case ObjectiveKind.AllStars:
                case ObjectiveKind.AllBosses:
                case ObjectiveKind.AllBossesNoContinue:
                case ObjectiveKind.CompleteAllMissions:
                    break;
                case ObjectiveKind.FloorWins:
                    if (correctMap) AddProgress(mission, 1);
                    break;
                case ObjectiveKind.ComboAndScore:
                    if (correctMap && combo >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement) Complete(mission);
                    break;
                case ObjectiveKind.BonusBallsAndScore:
                    if (correctMap && bonusBalls >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement) Complete(mission);
                    break;
                case ObjectiveKind.LinkAndScore:
                    if (correctMap && maximumLink >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement) Complete(mission);
                    break;
                case ObjectiveKind.FeverAndScore:
                    if (correctMap && feverCount >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement) Complete(mission);
                    break;
                case ObjectiveKind.SoultimatesAndScore:
                    if (correctMap && soultimates >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement) Complete(mission);
                    break;
                case ObjectiveKind.BossNoContinue:
                    if (correctBoss && continueCount == 0) Complete(mission);
                    break;
                case ObjectiveKind.BossSpeed:
                    if (correctBoss && clearTimeSeconds > 0 &&
                        clearTimeSeconds <= definition.FirstRequirement) Complete(mission);
                    break;
                case ObjectiveKind.BossMaximumRank:
                    if (correctBoss)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(equippedYoukaiIds);
                        if (HasMaximumRank(equippedYoukai, definition.MaximumRank)) Complete(mission);
                    }
                    break;
                case ObjectiveKind.BossSameTribe:
                    if (correctBoss)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(equippedYoukaiIds);
                        if (HasSameTribeTeam(equippedYoukai)) Complete(mission);
                    }
                    break;
                case ObjectiveKind.BossNoContinueSameTribe:
                    if (correctBoss && continueCount == 0)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(equippedYoukaiIds);
                        if (HasSameTribeTeam(equippedYoukai)) Complete(mission);
                    }
                    break;
                case ObjectiveKind.BossMaximumRankNoHealing:
                    if (correctBoss && !recoveredHp)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(equippedYoukaiIds);
                        if (HasMaximumRank(equippedYoukai, definition.MaximumRank)) Complete(mission);
                    }
                    break;
                case ObjectiveKind.BossNoContinueMaximumRankNoHealing:
                    if (correctBoss && continueCount == 0 && !recoveredHp)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(equippedYoukaiIds);
                        if (HasMaximumRank(equippedYoukai, definition.MaximumRank)) Complete(mission);
                    }
                    break;
            }
        }
    }

    private static int CountClearedStages(TableParser<YwpUserStage> userStage,
        int mapId, int stageCount) => userStage.Items.Count(stage =>
            stage.StageId / 1000 == mapId && stage.StageId % 1000 >= 1 &&
            stage.StageId % 1000 <= stageCount && stage.NumClear > 0);

    private static int CountStars(TableParser<YwpUserStage> userStage,
        int mapId, int stageCount) => userStage.Items.Where(stage =>
            stage.StageId / 1000 == mapId && stage.StageId % 1000 >= 1 &&
            stage.StageId % 1000 <= stageCount).Sum(stage =>
                Math.Clamp(stage.Star1, 0, 1) + Math.Clamp(stage.Star2, 0, 1) +
                Math.Clamp(stage.Star3, 0, 1));

    private static bool IsStageCleared(TableParser<YwpUserStage> userStage,
        int stageId) => userStage.Items.Any(stage =>
            stage.StageId == stageId && stage.NumClear > 0);

    private static int CountNoContinueMarkers(TableParser<YwpUserMission> userMission) =>
        userMission.Items.Count(row => row.MissionID >= FirstNoContinueMarkerId &&
            row.MissionID <= LastNoContinueMarkerId &&
            row.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired);

    private static bool IsCompleted(TableParser<YwpUserMission> userMission,
        int missionId) => userMission.Items.Any(row => row.MissionID == missionId &&
            row.MissionCompleteStatus != MissionCompleteStatus.NotComplete);

    private static IReadOnlyList<YwpMstYoukai> ResolveEquippedYoukai(
        IReadOnlyCollection<long> ids)
    {
        if (ids.Count != 5) return [];
        var master = new TableParser<YwpMstYoukai>(
            DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"]);
        var result = ids.Select(id => master.Items.FirstOrDefault(
            youkai => youkai.YoukaiId == id)).ToList();
        return result.Any(youkai => youkai == null) ? [] : result!;
    }

    private static bool HasMaximumRank(IReadOnlyList<YwpMstYoukai> team,
        RarityType maximumRank) => team.Count == 5 && team.All(youkai =>
            youkai.YoukaiRarity >= RarityType.RarityE &&
            youkai.YoukaiRarity <= maximumRank);

    private static bool HasSameTribeTeam(IReadOnlyList<YwpMstYoukai> team) =>
        team.Count == 5 && team.Select(youkai => youkai.YoukaiKind).Distinct().Count() == 1;

    private static bool SetProgress(YwpUserMission mission, int progress)
    {
        MissionCompleteStatus status = progress >= mission.MissionParamTarget
            ? MissionCompleteStatus.CompletePendingReward
            : MissionCompleteStatus.NotComplete;
        bool changed = false;
        if (mission.MissionParamProgress != progress)
        { mission.MissionParamProgress = progress; changed = true; }
        if (mission.MissionCompleteStatus != status)
        { mission.MissionCompleteStatus = status; changed = true; }
        return changed;
    }

    private static void AddProgress(YwpUserMission mission, int amount)
    {
        if (amount <= 0) return;
        mission.MissionParamProgress = Math.Min(mission.MissionParamTarget,
            mission.MissionParamProgress + amount);
        if (mission.MissionParamProgress >= mission.MissionParamTarget)
            mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }

    private static void Complete(YwpUserMission mission)
    {
        mission.MissionParamProgress = mission.MissionParamTarget;
        mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }

    private static string BuildMasterRow(Definition definition)
    {
        Reward reward = definition.Reward;
        return string.Join('|', definition.MissionId, 1, definition.Name,
            definition.Description, "", "", 1, 0, 0, 0, 0,
            (int)definition.DisplayType, 0, 0, 0, reward.Name,
            (int)reward.Type, reward.Id, reward.Count, 0);
    }

    private static IReadOnlyList<Definition> BuildDefinitions()
    {
        var result = new List<Definition>(47);
        void Add(string name, string description, MissionType displayType,
            ObjectiveKind objective, int target, int mapId, int bossStageId,
            int req1, int req2, RarityType maxRank, Reward reward) =>
            result.Add(new Definition(FirstMissionId + result.Count, name,
                description, displayType, objective, target, mapId, bossStageId,
                req1, req2, maxRank, reward));

        void Floor(int index, string boss, int money, Reward star, Reward food,
            string trialName, string trialDescription, MissionType trialType,
            ObjectiveKind trialObjective, int req1, int req2, Reward trialReward,
            string challengeDescription, ObjectiveKind challengeObjective,
            int challengeReq, Reward challengeReward, string masteryDescription,
            ObjectiveKind masteryObjective, RarityType masteryRank, Reward masteryReward)
        {
            int floor = index + 1, mapId = FirstMapId + index;
            int stages = StageCounts[index], bossStage = BossStageIds[index];
            Add($"Divine {floor}F Conqueror", $"Clear <R>all stages</R> on Divine Paradise {floor}F.",
                MissionType.CompleteStageInSeconds, ObjectiveKind.ClearAllStages,
                stages, mapId, 0, 0, 0, RarityType.RarityNone, Money(money));
            Add($"Divine {floor}F Star Hunter", $"Collect <R>all stars</R> on Divine Paradise {floor}F.",
                MissionType.CollectStarsInMap, ObjectiveKind.CollectAllStars,
                stages * 3, mapId, 0, 0, 0, RarityType.RarityNone, star);
            Add($"Divine {floor}F Provision Run", $"Win <R>10 battles</R> on Divine Paradise {floor}F.",
                MissionType.CompleteStageInSeconds, ObjectiveKind.FloorWins,
                10, mapId, 0, 0, 0, RarityType.RarityNone, food);
            Add(trialName, trialDescription, trialType, trialObjective, 1, mapId,
                0, req1, req2, RarityType.RarityNone, trialReward);
            Add($"{boss} Challenge", challengeDescription,
                MissionType.CompleteStageInSeconds, challengeObjective, 1, mapId,
                bossStage, challengeReq, 0, RarityType.RarityNone, challengeReward);
            Add($"{boss} Mastery", masteryDescription,
                masteryObjective is ObjectiveKind.BossSameTribe or
                    ObjectiveKind.BossNoContinueSameTribe
                    ? MissionType.DefeatBossWithTribe : MissionType.ClearStageWithRank,
                masteryObjective, 1, mapId, bossStage, 0, 0, masteryRank, masteryReward);
        }

        Floor(0, "Unfairy", 800, Item("Medium Exporb", 20502, 2),
            Item("Choice Tuna", 11304, 2), "Divine 1F Combo Trial",
            "Perform a <R>20 combo</R> and score <R>225,000</R> in one 1F battle.",
            MissionType.MinimumComboInStage, ObjectiveKind.ComboAndScore, 20, 225000,
            Item("Mini Soul Secrets", 29002),
            "Defeat <R>Unfairy</R> without using a Continue.", ObjectiveKind.BossNoContinue,
            0, Item("Purple Coin", 24007),
            "Defeat <R>Unfairy</R> using only Rank C, D, or E Yo-kai.",
            ObjectiveKind.BossMaximumRank, RarityType.RarityC,
            Item("One-Star Coin", 25010, 2));

        Floor(1, "Unkaind", 1000, Item("Large Exporb", 20503, 2),
            Item("Nom Burger", 10504, 2), "Divine 2F Bonus Trial",
            "Create <R>8 Bonus Balls</R> and score <R>270,000</R> in one 2F battle.",
            MissionType.CreateTotalBonusBalls, ObjectiveKind.BonusBallsAndScore, 8, 270000,
            Item("Mini Soul Secrets", 29002),
            "Defeat <R>Unkaind</R> in <R>120 seconds</R> or less.", ObjectiveKind.BossSpeed,
            120, Item("Pink Coin", 24004),
            "Defeat <R>Unkaind</R> with five Yo-kai from the same tribe.",
            ObjectiveKind.BossSameTribe, RarityType.RarityNone,
            Item("Mystery Coin", 25009));

        Floor(2, "Untidy", 1200, Item("Holy Exporb", 20505),
            Item("Everything Ramen", 10704, 2), "Divine 3F Link Trial",
            "Link <R>25 Wib Wobs</R> and score <R>300,000</R> in one 3F battle.",
            MissionType.PopTotalPuni, ObjectiveKind.LinkAndScore, 25, 300000,
            Item("Mini Soul Secrets", 29002, 2),
            "Defeat <R>Untidy</R> without using a Continue.", ObjectiveKind.BossNoContinue,
            0, Item("Orange Coin", 24003),
            "Defeat <R>Untidy</R> using only Rank B or lower Yo-kai.",
            ObjectiveKind.BossMaximumRank, RarityType.RarityB,
            Item("Five-Star Coin", 25007));

        Floor(3, "Cap'n Rex", 1500, Item("Holy Exporb", 20505),
            Item("Choice Tuna", 11304, 2), "Divine 4F Fever Trial",
            "Enter Fever Time <R>3 times</R> and score <R>325,000</R> in one 4F battle.",
            MissionType.EnterFeverTimeTotalTimes, ObjectiveKind.FeverAndScore, 3, 325000,
            Item("Mini Soul Secrets", 29002, 2),
            "Defeat <R>Cap'n Rex</R> in <R>100 seconds</R> or less.", ObjectiveKind.BossSpeed,
            100, Item("Blue Coin", 24006),
            "Defeat <R>Cap'n Rex</R> without a Continue using five Yo-kai from the same tribe.",
            ObjectiveKind.BossNoContinueSameTribe, RarityType.RarityNone,
            Item("Five-Star Coin", 25007));

        Floor(4, "Flippa", 1800, Item("Holy Exporb", 20505, 2),
            Item("Beef Tongue", 11203, 2), "Divine 5F Soultimate Trial",
            "Use <R>5 Soultimate Moves</R> and score <R>350,000</R> in one 5F battle.",
            MissionType.DoTotalSoults, ObjectiveKind.SoultimatesAndScore, 5, 350000,
            Item("Mini Soul Secrets", 29002, 2),
            "Defeat <R>Flippa</R> without using a Continue.", ObjectiveKind.BossNoContinue,
            0, Item("Green Coin", 24005),
            "Defeat <R>Flippa</R> using only Rank A or lower Yo-kai without recovering HP.",
            ObjectiveKind.BossMaximumRankNoHealing, RarityType.RarityA,
            Item("Mystery Coin", 25009));

        Floor(5, "Dame Dredful", 2100, Item("Mystery Coin", 25009),
            Item("Choice Tuna", 11304, 2), "Divine 6F Combo Trial",
            "Perform a <R>30 combo</R> and score <R>380,000</R> in one 6F battle.",
            MissionType.MinimumComboInStage, ObjectiveKind.ComboAndScore, 30, 380000,
            Item("Mini Soul Secrets", 29002, 2),
            "Defeat <R>Dame Dredful</R> in <R>80 seconds</R> or less.", ObjectiveKind.BossSpeed,
            80, Item("Purple Coin", 24007),
            "Defeat <R>Dame Dredful</R> without a Continue using five Yo-kai from the same tribe.",
            ObjectiveKind.BossNoContinueSameTribe, RarityType.RarityNone,
            Item("Five-Star Coin", 25007, 2));

        Floor(6, "Kat Kraydel", 2500, Item("Five-Star Coin", 25007),
            Item("Choice Tuna", 11304, 3), "Divine 7F Fever Trial",
            "Enter Fever Time <R>4 times</R> and score <R>420,000</R> in one 7F battle.",
            MissionType.EnterFeverTimeTotalTimes, ObjectiveKind.FeverAndScore, 4, 420000,
            Item("Soul Secrets", 20703),
            "Defeat <R>Kat Kraydel</R> in <R>75 seconds</R> or less.", ObjectiveKind.BossSpeed,
            75, Item("Light-Blue Coin G", 24016),
            "Defeat <R>Kat Kraydel</R> without a Continue or HP recovery using only Rank A or lower Yo-kai.",
            ObjectiveKind.BossNoContinueMaximumRankNoHealing, RarityType.RarityA,
            Item("Five-Star Coin", 25007, 2));

        int totalStages = StageCounts.Sum();
        Add("Divine Paradise Conqueror", "Clear <R>all stages</R> on all seven Divine Paradise floors.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.AllStages, totalStages,
            0, 0, 0, 0, RarityType.RarityNone, Money(3000));
        Add("Divine Paradise Star Sovereign", "Collect <R>all stars</R> in Divine Paradise.",
            MissionType.CollectTotalStars, ObjectiveKind.AllStars, totalStages * 3,
            0, 0, 0, 0, RarityType.RarityNone, Item("Five-Star Coin", 25007, 2));
        Add("Seven Guardians", "Defeat <R>all seven Divine Paradise bosses</R>.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.AllBosses, 7,
            0, 0, 0, 0, RarityType.RarityNone, Item("Cheerful Coin", 25037, 2));
        Add("Perfect Pilgrimage", "Defeat <R>all seven Divine Paradise bosses</R> without using a Continue.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.AllBossesNoContinue, 7,
            0, 0, 0, 0, RarityType.RarityNone, Item("Soul Secrets", 20703));
        Add("Divine Paradise Master", "Complete <R>all other Divine Paradise missions</R>.",
            MissionType.CollectTotalScore, ObjectiveKind.CompleteAllMissions, 46,
            0, 0, 0, 0, RarityType.RarityNone, Item("Special Coin", 25008));

        if (result.Count != 47)
            throw new InvalidOperationException($"Divine Paradise mission set must contain exactly 47 missions, found {result.Count}.");
        return result;
    }

    private static Reward Money(int count) => new("Y-Money", RewardType.YMoney, 0, count);
    private static Reward Item(string name, int id, int count = 1) =>
        new(name, RewardType.Item, id, count);
}
