using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Permanent Normal-tab missions for the eight circles of Infinite Inferno.
/// Their progression is server-owned so every condition can be restricted to
/// the correct circle and, where required, to one successful battle.
/// </summary>
public static class InfiniteInfernoMissionData
{
    public const int FirstMissionId = 970001;
    public const int LastMissionId = 970042;

    private const int FirstMapId = 2009;
    private const int LastMapId = 2016;
    private const long BababouEnemyParamId = 920900103;

    private static readonly int[] StageCounts =
        [13, 13, 13, 15, 15, 15, 17, 17];

    private static readonly int[] BossStageIds =
    [
        2009013,
        2010013,
        2011013,
        2012015,
        2013015,
        2014015,
        2015017,
        2016017,
    ];

    private enum ObjectiveKind
    {
        ClearAllStages,
        CollectAllStars,
        ComboAndScore,
        BonusBallsAndScore,
        LinkAndScore,
        FeverAndScore,
        SoultimatesAndScore,
        BossNoContinue,
        BossSpeed,
        BossMaximumRank,
        BossSameTribe,
        BossNoContinueMaximumRank,
        BossNoContinueSameTribe,
        FindBababou,
        TotalInfernoFever,
    }

    private sealed record Reward(
        string Name,
        RewardType Type,
        int Id,
        int Count);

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

    private static readonly IReadOnlyList<Definition> Definitions =
        BuildDefinitions();

    private static readonly IReadOnlyDictionary<int, Definition>
        DefinitionById = Definitions.ToDictionary(x => x.MissionId);

    public static bool IsMission(int missionId) =>
        missionId >= FirstMissionId && missionId <= LastMissionId;

    public static bool IsInfiniteInfernoStage(int stageId)
    {
        int mapId = stageId / 1000;
        return mapId >= FirstMapId && mapId <= LastMapId;
    }

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        const string tableName = "ywp_mst_mission";
        if (!gamedataCache.TryGetValue(tableName, out string? rawJson))
        {
            return;
        }

        var json = JsonConvert.DeserializeObject<Dictionary<string, object>>(
            rawJson);
        if (json == null ||
            !json.TryGetValue("tableData", out object? tableDataValue))
        {
            return;
        }

        var rowById = (tableDataValue?.ToString() ?? string.Empty)
            .Split('*', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(row => row.Split('|')[0], StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.Ordinal);

        foreach (Definition definition in Definitions)
        {
            rowById[definition.MissionId.ToString(
                CultureInfo.InvariantCulture)] = BuildMasterRow(definition);
        }

        json["tableData"] = string.Join('*', rowById.Values.OrderBy(row =>
            int.Parse(row.Split('|')[0], CultureInfo.InvariantCulture)));
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
    }

    /// <summary>
    /// Exposes all Inferno missions together in the Normal tab. Existing
    /// claimed rewards stay claimed and repeated calls never duplicate rows.
    /// </summary>
    public static bool EnsureUserMissions(
        TableParser<YwpUserMission> userMission)
    {
        bool changed = false;

        foreach (Definition definition in Definitions)
        {
            int seqNo = int.Parse(
                $"1{definition.MissionId}",
                CultureInfo.InvariantCulture);
            YwpUserMission? existing = userMission.Items.FirstOrDefault(
                mission => mission.MissionID == definition.MissionId);

            if (existing == null)
            {
                userMission.Items.Add(new YwpUserMission
                {
                    SeqNo = seqNo,
                    MissionID = definition.MissionId,
                    IsAppear = 1,
                    MissionParamTarget = definition.Target,
                    MissionParamProgress = 0,
                    MissionCompleteStatus =
                        MissionCompleteStatus.NotComplete,
                    NewStatus = MissionNewStatus.None,
                });
                changed = true;
                continue;
            }

            if (existing.MissionCompleteStatus ==
                MissionCompleteStatus.CompleteRewardAcquired)
            {
                continue;
            }

            if (existing.SeqNo != seqNo)
            {
                existing.SeqNo = seqNo;
                changed = true;
            }

            if (existing.IsAppear != 1)
            {
                existing.IsAppear = 1;
                changed = true;
            }

            if (existing.MissionParamTarget != definition.Target)
            {
                existing.MissionParamTarget = definition.Target;
                existing.MissionParamProgress = Math.Min(
                    existing.MissionParamProgress,
                    definition.Target);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Rebuilds clear and star objectives from ywp_user_stage. This grants
    /// legitimate progress to existing saves and cannot double-count replays.
    /// </summary>
    public static bool RefreshStageProgress(
        TableParser<YwpUserMission> userMission,
        TableParser<YwpUserStage> userStage)
    {
        bool changed = false;

        foreach (YwpUserMission mission in userMission.Items)
        {
            if (!DefinitionById.TryGetValue(
                    mission.MissionID,
                    out Definition? definition) ||
                mission.MissionCompleteStatus ==
                    MissionCompleteStatus.CompleteRewardAcquired ||
                definition.Objective is not (
                    ObjectiveKind.ClearAllStages or
                    ObjectiveKind.CollectAllStars))
            {
                continue;
            }

            int progress = definition.Objective ==
                ObjectiveKind.ClearAllStages
                ? CountClearedStages(
                    userStage,
                    definition.MapId,
                    definition.Target)
                : CountStars(
                    userStage,
                    definition.MapId,
                    definition.Target / 3);
            progress = Math.Min(definition.Target, progress);
            MissionCompleteStatus status = progress >= definition.Target
                ? MissionCompleteStatus.CompletePendingReward
                : MissionCompleteStatus.NotComplete;

            if (mission.MissionParamTarget != definition.Target)
            {
                mission.MissionParamTarget = definition.Target;
                changed = true;
            }

            if (mission.MissionParamProgress != progress)
            {
                mission.MissionParamProgress = progress;
                changed = true;
            }

            if (mission.MissionCompleteStatus != status)
            {
                mission.MissionCompleteStatus = status;
                changed = true;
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
        IReadOnlyCollection<long> equippedYoukaiIds,
        IReadOnlyCollection<long> enemyParamIds)
    {
        if (!IsInfiniteInfernoStage(stageId))
        {
            return;
        }

        int mapId = stageId / 1000;
        IReadOnlyList<YwpMstYoukai>? equippedYoukai = null;

        foreach (YwpUserMission mission in userMission.Items)
        {
            if (!DefinitionById.TryGetValue(
                    mission.MissionID,
                    out Definition? definition) ||
                mission.MissionCompleteStatus !=
                    MissionCompleteStatus.NotComplete)
            {
                continue;
            }

            bool correctMap = definition.MapId == 0 ||
                definition.MapId == mapId;
            bool correctBoss = definition.BossStageId == 0 ||
                definition.BossStageId == stageId;

            switch (definition.Objective)
            {
                case ObjectiveKind.ClearAllStages:
                case ObjectiveKind.CollectAllStars:
                    // Rebuilt after the updated stage row has been saved.
                    break;

                case ObjectiveKind.ComboAndScore:
                    if (correctMap &&
                        combo >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.BonusBallsAndScore:
                    if (correctMap &&
                        bonusBalls >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.LinkAndScore:
                    if (correctMap &&
                        maximumLink >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.FeverAndScore:
                    if (correctMap &&
                        feverCount >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.SoultimatesAndScore:
                    if (correctMap &&
                        soultimates >= definition.FirstRequirement &&
                        score >= definition.SecondRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.BossNoContinue:
                    if (correctBoss && continueCount == 0)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.BossSpeed:
                    if (correctBoss &&
                        clearTimeSeconds > 0 &&
                        clearTimeSeconds <= definition.FirstRequirement)
                    {
                        Complete(mission);
                    }
                    break;

                case ObjectiveKind.BossMaximumRank:
                    if (correctBoss)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(
                            equippedYoukaiIds);
                        if (HasMaximumRank(
                                equippedYoukai,
                                definition.MaximumRank))
                        {
                            Complete(mission);
                        }
                    }
                    break;

                case ObjectiveKind.BossSameTribe:
                    if (correctBoss)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(
                            equippedYoukaiIds);
                        if (HasSameTribeTeam(equippedYoukai))
                        {
                            Complete(mission);
                        }
                    }
                    break;

                case ObjectiveKind.BossNoContinueMaximumRank:
                    if (correctBoss && continueCount == 0)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(
                            equippedYoukaiIds);
                        if (HasMaximumRank(
                                equippedYoukai,
                                definition.MaximumRank))
                        {
                            Complete(mission);
                        }
                    }
                    break;

                case ObjectiveKind.BossNoContinueSameTribe:
                    if (correctBoss && continueCount == 0)
                    {
                        equippedYoukai ??= ResolveEquippedYoukai(
                            equippedYoukaiIds);
                        if (HasSameTribeTeam(equippedYoukai))
                        {
                            Complete(mission);
                        }
                    }
                    break;

                case ObjectiveKind.FindBababou:
                    if (enemyParamIds.Contains(BababouEnemyParamId))
                    {
                        AddProgress(mission, 1);
                    }
                    break;

                case ObjectiveKind.TotalInfernoFever:
                    AddProgress(mission, Math.Max(0, feverCount));
                    break;
            }
        }
    }

    private static int CountClearedStages(
        TableParser<YwpUserStage> userStage,
        int mapId,
        int stageCount)
    {
        return userStage.Items.Count(stage =>
            stage.StageId / 1000 == mapId &&
            stage.StageId % 1000 >= 1 &&
            stage.StageId % 1000 <= stageCount &&
            stage.NumClear > 0);
    }

    private static int CountStars(
        TableParser<YwpUserStage> userStage,
        int mapId,
        int stageCount)
    {
        return userStage.Items
            .Where(stage =>
                stage.StageId / 1000 == mapId &&
                stage.StageId % 1000 >= 1 &&
                stage.StageId % 1000 <= stageCount)
            .Sum(stage =>
                Math.Clamp(stage.Star1, 0, 1) +
                Math.Clamp(stage.Star2, 0, 1) +
                Math.Clamp(stage.Star3, 0, 1));
    }

    private static IReadOnlyList<YwpMstYoukai> ResolveEquippedYoukai(
        IReadOnlyCollection<long> ids)
    {
        if (ids.Count != 5)
        {
            return [];
        }

        var master = new TableParser<YwpMstYoukai>(
            DataManager.Logic.DataManager.GameDataManager
                .GamedataCache["ywp_mst_youkai"]);
        var result = ids
            .Select(id => master.Items.FirstOrDefault(
                youkai => youkai.YoukaiId == id))
            .ToList();
        return result.Any(youkai => youkai == null)
            ? []
            : result!;
    }

    private static bool HasMaximumRank(
        IReadOnlyList<YwpMstYoukai> equippedYoukai,
        RarityType maximumRank)
    {
        return equippedYoukai.Count == 5 &&
            equippedYoukai.All(youkai =>
                youkai.YoukaiRarity >= RarityType.RarityE &&
                youkai.YoukaiRarity <= maximumRank);
    }

    private static bool HasSameTribeTeam(
        IReadOnlyList<YwpMstYoukai> equippedYoukai)
    {
        return equippedYoukai.Count == 5 &&
            equippedYoukai.Select(youkai => youkai.YoukaiKind)
                .Distinct()
                .Count() == 1;
    }

    private static void AddProgress(YwpUserMission mission, int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        mission.MissionParamProgress = Math.Min(
            mission.MissionParamTarget,
            mission.MissionParamProgress + amount);
        if (mission.MissionParamProgress >= mission.MissionParamTarget)
        {
            mission.MissionCompleteStatus =
                MissionCompleteStatus.CompletePendingReward;
        }
    }

    private static void Complete(YwpUserMission mission)
    {
        mission.MissionParamProgress = mission.MissionParamTarget;
        mission.MissionCompleteStatus =
            MissionCompleteStatus.CompletePendingReward;
    }

    private static string BuildMasterRow(Definition definition)
    {
        Reward reward = definition.Reward;
        return string.Join('|',
            definition.MissionId,
            1,
            definition.Name,
            definition.Description,
            "",
            "",
            1,
            0,
            0,
            0,
            0,
            (int)definition.DisplayType,
            0,
            0,
            0,
            reward.Name,
            (int)reward.Type,
            reward.Id,
            reward.Count,
            0);
    }

    private static IReadOnlyList<Definition> BuildDefinitions()
    {
        var result = new List<Definition>(42);

        void Add(
            string name,
            string description,
            MissionType displayType,
            ObjectiveKind objective,
            int target,
            int mapId,
            int bossStageId,
            int firstRequirement,
            int secondRequirement,
            RarityType maximumRank,
            Reward reward)
        {
            result.Add(new Definition(
                FirstMissionId + result.Count,
                name,
                description,
                displayType,
                objective,
                target,
                mapId,
                bossStageId,
                firstRequirement,
                secondRequirement,
                maximumRank,
                reward));
        }

        void AddCircleProgress(
            int circleIndex,
            string ordinal,
            int yMoney,
            Reward starReward)
        {
            int mapId = FirstMapId + circleIndex;
            int stageCount = StageCounts[circleIndex];
            Add(
                $"{ordinal} Circle Conqueror",
                $"Clear <R>all stages</R> in the {ordinal.ToLowerInvariant()} Circle.",
                MissionType.CompleteStageInSeconds,
                ObjectiveKind.ClearAllStages,
                stageCount,
                mapId,
                0,
                0,
                0,
                RarityType.RarityNone,
                Money(yMoney));
            Add(
                $"{ordinal} Circle Star Hunter",
                $"Collect <R>all stars</R> in the {ordinal.ToLowerInvariant()} Circle.",
                MissionType.CollectStarsInMap,
                ObjectiveKind.CollectAllStars,
                stageCount * 3,
                mapId,
                0,
                0,
                0,
                RarityType.RarityNone,
                starReward);
        }

        AddCircleProgress(0, "First", 800, Item("Medium Exporb", 20502, 2));
        Add("First Circle Combo Trial",
            "Perform a <R>20 combo</R> and score <R>225,000</R> in one First Circle battle.",
            MissionType.MinimumComboInStage, ObjectiveKind.ComboAndScore,
            1, 2009, 0, 20, 225000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002));
        Add("Hydreux Challenge", "Defeat <R>Hydreux</R> without using a Continue.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossNoContinue,
            1, 2009, BossStageIds[0], 0, 0, RarityType.RarityNone,
            Item("Red Coin G", 24009));
        Add("Hydreux Mastery", "Defeat <R>Hydreux</R> using only Rank C, D, or E Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.BossMaximumRank,
            1, 2009, BossStageIds[0], 0, 0, RarityType.RarityC,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(1, "Second", 1000, Item("Large Exporb", 20503, 2));
        Add("Second Circle Bonus Trial",
            "Create <R>8 Bonus Balls</R> and score <R>270,000</R> in one Second Circle battle.",
            MissionType.CreateTotalBonusBalls, ObjectiveKind.BonusBallsAndScore,
            1, 2010, 0, 8, 270000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002));
        Add("Porcinator Challenge", "Defeat <R>Porcinator</R> in <R>120 seconds</R> or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossSpeed,
            1, 2010, BossStageIds[1], 120, 0, RarityType.RarityNone,
            Item("Yellow Coin G", 24010));
        Add("Porcinator Mastery", "Defeat <R>Porcinator</R> with five Yo-kai from the same tribe.",
            MissionType.DefeatBossWithTribe, ObjectiveKind.BossSameTribe,
            1, 2010, BossStageIds[1], 0, 0, RarityType.RarityNone,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(2, "Third", 1200, Item("Orange Coin G", 24011));
        Add("Third Circle Link Trial",
            "Link <R>25 Wib Wobs</R> and score <R>300,000</R> in one Third Circle battle.",
            MissionType.PopTotalPuni, ObjectiveKind.LinkAndScore,
            1, 2011, 0, 25, 300000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 2));
        Add("Third Guardian Challenge", "Defeat the Third Circle guardian without using a Continue.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossNoContinue,
            1, 2011, BossStageIds[2], 0, 0, RarityType.RarityNone,
            Item("Large Exporb", 20503));
        Add("Third Guardian Mastery", "Defeat the Third Circle guardian using only Rank B or lower Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.BossMaximumRank,
            1, 2011, BossStageIds[2], 0, 0, RarityType.RarityB,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(3, "Fourth", 1500, Item("Pink Coin G", 24012));
        Add("Fourth Circle Fever Trial",
            "Enter Fever Time <R>3 times</R> and score <R>325,000</R> in one Fourth Circle battle.",
            MissionType.EnterFeverTimeTotalTimes, ObjectiveKind.FeverAndScore,
            1, 2012, 0, 3, 325000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 4));
        Add("Fourth Guardian Challenge", "Defeat the Fourth Circle guardian in <R>100 seconds</R> or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossSpeed,
            1, 2012, BossStageIds[3], 100, 0, RarityType.RarityNone,
            Item("Holy Exporb", 20505));
        Add("Fourth Guardian Mastery", "Defeat the Fourth Circle guardian with five Yo-kai from the same tribe.",
            MissionType.DefeatBossWithTribe, ObjectiveKind.BossSameTribe,
            1, 2012, BossStageIds[3], 0, 0, RarityType.RarityNone,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(4, "Fifth", 1800, Item("Green Coin G", 24013));
        Add("Fifth Circle Soultimate Trial",
            "Use <R>5 Soultimate Moves</R> and score <R>350,000</R> in one Fifth Circle battle.",
            MissionType.DoTotalSoults, ObjectiveKind.SoultimatesAndScore,
            1, 2013, 0, 5, 350000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 2));
        Add("Fifth Guardian Challenge", "Defeat the Fifth Circle guardian without using a Continue.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossNoContinue,
            1, 2013, BossStageIds[4], 0, 0, RarityType.RarityNone,
            Item("Holy Exporb", 20505));
        Add("Fifth Guardian Mastery", "Defeat the Fifth Circle guardian using only Rank A or lower Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.BossMaximumRank,
            1, 2013, BossStageIds[4], 0, 0, RarityType.RarityA,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(5, "Sixth", 2100, Item("Blue Coin G", 24014));
        Add("Sixth Circle Combo Trial",
            "Perform a <R>30 combo</R> and score <R>380,000</R> in one Sixth Circle battle.",
            MissionType.MinimumComboInStage, ObjectiveKind.ComboAndScore,
            1, 2014, 0, 30, 380000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 2));
        Add("Sixth Guardian Challenge", "Defeat the Sixth Circle guardian in <R>80 seconds</R> or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossSpeed,
            1, 2014, BossStageIds[5], 80, 0, RarityType.RarityNone,
            Item("Mystery Coin", 25009));
        Add("Sixth Guardian Mastery", "Defeat the Sixth Circle guardian with five Yo-kai from the same tribe.",
            MissionType.DefeatBossWithTribe, ObjectiveKind.BossSameTribe,
            1, 2014, BossStageIds[5], 0, 0, RarityType.RarityNone,
            Item("Five-Star Coin", 25007, 2));

        AddCircleProgress(6, "Seventh", 2500, Item("Purple Coin G", 24015));
        Add("Seventh Circle Fever Trial",
            "Enter Fever Time <R>4 times</R> and score <R>420,000</R> in one Seventh Circle battle.",
            MissionType.EnterFeverTimeTotalTimes, ObjectiveKind.FeverAndScore,
            1, 2015, 0, 4, 420000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 2));
        Add("Seventh Guardian Challenge", "Defeat the Seventh Circle guardian in <R>75 seconds</R> or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossSpeed,
            1, 2015, BossStageIds[6], 75, 0, RarityType.RarityNone,
            Item("Mystery Coin", 25009));
        Add("Seventh Guardian Mastery",
            "Defeat the Seventh Circle guardian without a Continue using only Rank A or lower Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.BossNoContinueMaximumRank,
            1, 2015, BossStageIds[6], 0, 0, RarityType.RarityA,
            Item("Five-Star Coin", 25007, 3));

        AddCircleProgress(7, "Eighth", 3000, Item("Light Blue Coin G", 24016));
        Add("Eighth Circle Link Trial",
            "Link <R>30 Wib Wobs</R> and score <R>465,000</R> in one Eighth Circle battle.",
            MissionType.PopTotalPuni, ObjectiveKind.LinkAndScore,
            1, 2016, 0, 30, 465000, RarityType.RarityNone,
            Item("Mini Soul Secrets", 29002, 2));
        Add("Potofeu Challenge", "Defeat <R>Potofeu</R> in <R>70 seconds</R> or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.BossSpeed,
            1, 2016, BossStageIds[7], 70, 0, RarityType.RarityNone,
            Item("Five-Star Coin", 25007));
        Add("Potofeu Mastery",
            "Defeat <R>Potofeu</R> without a Continue using five Yo-kai from the same tribe.",
            MissionType.DefeatBossWithTribe, ObjectiveKind.BossNoContinueSameTribe,
            1, 2016, BossStageIds[7], 0, 0, RarityType.RarityNone,
            Item("Soul Secrets", 20703));

        Add("Find Bababou", "Defeat <R>Bababou 5 times</R> in Infinite Inferno.",
            MissionType.CollectTotalScore, ObjectiveKind.FindBababou,
            5, 0, 0, 0, 0, RarityType.RarityNone,
            Item("Mystery Coin", 25009));
        Add("Inferno Fever Master", "Enter Fever Time <R>150 times</R> in Infinite Inferno.",
            MissionType.EnterFeverTimeTotalTimes, ObjectiveKind.TotalInfernoFever,
            150, 0, 0, 0, 0, RarityType.RarityNone,
            Money(3000));

        if (result.Count != 42)
        {
            throw new InvalidOperationException(
                $"Infinite Inferno mission set must contain exactly 42 missions, found {result.Count}.");
        }

        return result;
    }

    private static Reward Money(int count) =>
        new("Y-Money", RewardType.YMoney, 0, count);

    private static Reward Item(string name, int id, int count = 1) =>
        new(name, RewardType.Item, id, count);
}
