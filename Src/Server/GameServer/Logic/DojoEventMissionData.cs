using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.DataClasses.Mission.CustomMissionCfg;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Four permanent, sequential mission chains displayed in the Event tab.
/// Only the first unclaimed step of each chain is visible. Claiming a reward
/// unlocks the following step through MissionManager's normal series flow.
/// </summary>
public static class DojoEventMissionData
{
    public const int FirstMissionId = 972001;
    public const int LastMissionId = 972018;

    private const int EventCategory = 3;
    private const int CadinId = 2149000;
    private const int BuhuId = 2151000;
    private const int LieInId = 2231000;
    private const int CharmingTribe = 4;
    private const int EerieTribe = 7;

    private const int Stage5Id = 1001005;
    private const int Stage46Id = 1003011;
    private const int Stage50Id = 1003015;
    private const int Stage147Id = 1007012;
    private const int SewerFStage10Id = 2006010;
    private const int McKrakenStageId = 1008023;
    private const int DameDedtimeStageId = 1012032;
    private const int WobblewokStageId = 2016017;
    private const int KatKraydelStageId = 2023023;

    private enum ObjectiveKind
    {
        PopWibWobs,
        ClearWithYoukai,
        ClearStageWithTribe,
        FinishStageWithSpecificSoultimate,
        DefeatStageWithYoukai,
        ClearStage,
        UseStunnerSoultimates,
        SoultimateDamage,
        ClearStageUnderSeconds,
        DefeatStageWithSiblingTeamAndMaxContinues,
    }

    private sealed record Reward(string Name, RewardType Type, int Id, int Count);

    private sealed record Definition(
        int MissionId,
        int Chain,
        int Step,
        string Name,
        string Description,
        MissionType DisplayType,
        ObjectiveKind Objective,
        int Target,
        int StageId,
        int Param,
        Reward Reward);

    private static readonly IReadOnlyList<Definition> Definitions = BuildDefinitions();
    private static readonly IReadOnlyDictionary<int, Definition> DefinitionById =
        Definitions.ToDictionary(definition => definition.MissionId);

    public static bool IsMission(int missionId) =>
        missionId >= FirstMissionId && missionId <= LastMissionId;

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        const string tableName = "ywp_mst_daily_event_mission";
        if (!gamedataCache.TryGetValue(tableName, out string? rawJson)) return;

        var json = JsonConvert.DeserializeObject<Dictionary<string, object>>(rawJson);
        if (json == null || !json.TryGetValue("tableData", out object? tableDataValue))
            return;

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
        json["version"] = "2";
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
    }

    public static void AppendToMissionConfig(List<SeriesCfgItem> seriesConfig)
    {
        string[] seriesNames =
            ["Cadin Dojo", "Buhu Dojo", "Lie-in Dojo", "Sibling Rivalry"];
        for (int chain = 0; chain < seriesNames.Length; chain++)
        {
            int seriesId = 93 + chain;
            SeriesCfgItem? series = seriesConfig.FirstOrDefault(item =>
                item.SeriesID == seriesId);
            if (series == null)
            {
                series = new SeriesCfgItem
                {
                    SeriesID = seriesId,
                    SeriesName = seriesNames[chain],
                    Missions = [],
                };
                seriesConfig.Add(series);
            }

            series.Missions ??= [];
            foreach (Definition definition in Definitions.Where(definition =>
                         definition.Chain == chain))
            {
                if (series.Missions.Any(mission =>
                        mission.MissionID == definition.MissionId)) continue;

                series.Missions.Add(new MissionCfgItem
                {
                    MissionID = definition.MissionId,
                    MissionName = definition.Name,
                    MissionType = definition.DisplayType,
                    Params = [definition.Target],
                });
            }
        }
    }

    /// <summary>
    /// Seeds only mission 1 of each dojo on a fresh save and repairs existing
    /// chains without ever exposing two steps from the same dojo together.
    /// </summary>
    public static bool EnsureUserMissions(TableParser<YwpUserMission> userMission)
    {
        if (!MissionManager.EventMissionsEnabled)
            return userMission.Items.RemoveAll(m => IsMission(m.MissionID)) > 0;
        bool changed = false;
        foreach (IGrouping<int, Definition> chain in Definitions.GroupBy(x => x.Chain))
        {
            List<Definition> steps = chain.OrderBy(x => x.Step).ToList();
            int currentIndex = -1;

            for (int index = 0; index < steps.Count; index++)
            {
                YwpUserMission? row = userMission.Items.FirstOrDefault(mission =>
                    mission.MissionID == steps[index].MissionId);
                if (row == null || row.MissionCompleteStatus !=
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    currentIndex = index;
                    break;
                }

                if (row.IsAppear != 0)
                {
                    row.IsAppear = 0;
                    changed = true;
                }
            }

            if (currentIndex < 0) continue;

            Definition current = steps[currentIndex];
            YwpUserMission? active = userMission.Items.FirstOrDefault(mission =>
                mission.MissionID == current.MissionId);
            if (active == null)
            {
                active = new YwpUserMission
                {
                    SeqNo = BuildSequenceNumber(current.MissionId),
                    MissionID = current.MissionId,
                    IsAppear = EventCategory,
                    MissionParamTarget = current.Target,
                    MissionParamProgress = 0,
                    MissionCompleteStatus = MissionCompleteStatus.NotComplete,
                    NewStatus = MissionNewStatus.None,
                };
                userMission.Items.Add(active);
                changed = true;
            }
            else
            {
                int seqNo = BuildSequenceNumber(current.MissionId);
                if (active.SeqNo != seqNo) { active.SeqNo = seqNo; changed = true; }
                if (active.IsAppear != EventCategory)
                { active.IsAppear = EventCategory; changed = true; }
                if (active.MissionParamTarget != current.Target)
                {
                    active.MissionParamTarget = current.Target;
                    active.MissionParamProgress = Math.Min(
                        active.MissionParamProgress, current.Target);
                    changed = true;
                }
            }

            // Old or partially migrated saves must not show a later step in
            // parallel. Keep its progress dormant until it becomes current.
            for (int index = currentIndex + 1; index < steps.Count; index++)
            {
                YwpUserMission? later = userMission.Items.FirstOrDefault(mission =>
                    mission.MissionID == steps[index].MissionId);
                if (later != null && later.MissionCompleteStatus !=
                    MissionCompleteStatus.CompleteRewardAcquired && later.IsAppear != 0)
                {
                    later.IsAppear = 0;
                    changed = true;
                }
            }
        }

        return changed;
    }

    public static void UpdateBattleProgress(
        TableParser<YwpUserMission> userMission,
        int stageId,
        int clearTimeSeconds,
        int erasedWibWobs,
        int continueCount,
        IReadOnlyCollection<UserYoukaiResultListReq> youkaiResults,
        IReadOnlyCollection<EnemyYoukaiResultList> enemyResults)
    {
        foreach (YwpUserMission mission in userMission.Items)
        {
            if (!DefinitionById.TryGetValue(mission.MissionID,
                    out Definition? definition) ||
                mission.IsAppear != EventCategory ||
                mission.MissionCompleteStatus != MissionCompleteStatus.NotComplete)
            {
                continue;
            }

            switch (definition.Objective)
            {
                case ObjectiveKind.PopWibWobs:
                    AddProgress(mission, Math.Max(0, erasedWibWobs));
                    break;

                case ObjectiveKind.ClearWithYoukai:
                    if (HasYoukai(youkaiResults, definition.Param)) Complete(mission);
                    break;

                case ObjectiveKind.ClearStageWithTribe:
                    if (stageId == definition.StageId &&
                        HasOnlyTribe(youkaiResults, definition.Param)) Complete(mission);
                    break;

                case ObjectiveKind.FinishStageWithSpecificSoultimate:
                    if (stageId == definition.StageId &&
                        FinishedWithSoultimate(enemyResults, definition.Param))
                        Complete(mission);
                    break;

                case ObjectiveKind.DefeatStageWithYoukai:
                    if (stageId == definition.StageId &&
                        HasYoukai(youkaiResults, definition.Param)) Complete(mission);
                    break;

                case ObjectiveKind.ClearStage:
                    if (stageId == definition.StageId) Complete(mission);
                    break;

                case ObjectiveKind.UseStunnerSoultimates:
                    AddProgress(mission, CountStunnerSoultimates(youkaiResults));
                    break;

                case ObjectiveKind.SoultimateDamage:
                    SetMaximum(mission, GetMaximumSoultimateDamage(youkaiResults));
                    break;

                case ObjectiveKind.ClearStageUnderSeconds:
                    if (stageId == definition.StageId && clearTimeSeconds > 0 &&
                        clearTimeSeconds <= definition.Param) Complete(mission);
                    break;

                case ObjectiveKind.DefeatStageWithSiblingTeamAndMaxContinues:
                    if (stageId == definition.StageId &&
                        continueCount >= 0 &&
                        continueCount <= definition.Param &&
                        HasSiblingTeam(youkaiResults))
                    {
                        Complete(mission);
                    }
                    break;
            }
        }
    }

    private static bool HasYoukai(
        IReadOnlyCollection<UserYoukaiResultListReq> results, long youkaiId) =>
        results.Any(result => result.YoukaiId == youkaiId);

    private static bool HasSiblingTeam(
        IReadOnlyCollection<UserYoukaiResultListReq> results) =>
        HasYoukai(results, LieInId) &&
        HasYoukai(results, CadinId) &&
        HasYoukai(results, BuhuId);

    private static bool HasOnlyTribe(
        IReadOnlyCollection<UserYoukaiResultListReq> results, int tribe)
    {
        if (results.Count != 5) return false;
        var master = new TableParser<YwpMstYoukai>(
            JsonConvert.DeserializeObject<Dictionary<string, string>>(
                DataManager.Logic.DataManager.GameDataManager
                    .GamedataCache["ywp_mst_youkai"])!["tableData"]);

        return results.All(result => master.Items.FirstOrDefault(youkai =>
            youkai.YoukaiId == result.YoukaiId)?.YoukaiKind == tribe);
    }

    private static bool FinishedWithSoultimate(
        IReadOnlyCollection<EnemyYoukaiResultList> enemies, int youkaiId)
    {
        if (enemies.Count == 0) return false;
        int lastOrder = enemies.Max(enemy => enemy.DeadEndOrder);
        EnemyYoukaiResultList? lastEnemy = enemies.FirstOrDefault(enemy =>
            enemy.DeadEndOrder == lastOrder);
        return lastEnemy?.DeadEndType == youkaiId;
    }

    private static int CountStunnerSoultimates(
        IReadOnlyCollection<UserYoukaiResultListReq> results) =>
        results.Where(result =>
                MstSkillManager.GetSkillObj(result.YoukaiId)?.SoultType ==
                    SoultType.Stunner)
            .Sum(result => Math.Max(0, result.SkillUseNum));

    private static int GetMaximumSoultimateDamage(
        IReadOnlyCollection<UserYoukaiResultListReq> results) =>
        results.Where(result => result.SkillUseNum > 0)
            .Select(result => Math.Max(0, result.DamageMax))
            .DefaultIfEmpty(0)
            .Max();

    private static void AddProgress(YwpUserMission mission, int amount)
    {
        if (amount <= 0) return;
        mission.MissionParamProgress = Math.Min(mission.MissionParamTarget,
            mission.MissionParamProgress + amount);
        if (mission.MissionParamProgress >= mission.MissionParamTarget)
            mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }

    private static void SetMaximum(YwpUserMission mission, int value)
    {
        mission.MissionParamProgress = Math.Min(mission.MissionParamTarget,
            Math.Max(mission.MissionParamProgress, value));
        if (mission.MissionParamProgress >= mission.MissionParamTarget)
            mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }

    private static void Complete(YwpUserMission mission)
    {
        mission.MissionParamProgress = mission.MissionParamTarget;
        mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }

    private static int BuildSequenceNumber(int missionId) =>
        int.Parse($"{EventCategory}{missionId}", CultureInfo.InvariantCulture);

    private static string BuildMasterRow(Definition definition)
    {
        Reward reward = definition.Reward;
        return string.Join('|', definition.MissionId, EventCategory,
            definition.Name, definition.Description, "", "", 1, 0, 0, 0, 0,
            (int)definition.DisplayType, 0, 0, 0, reward.Name,
            (int)reward.Type, reward.Id, reward.Count, 0);
    }

    private static IReadOnlyList<Definition> BuildDefinitions()
    {
        var result = new List<Definition>(18);

        void Add(int chain, int step, string name, string description,
            MissionType displayType, ObjectiveKind objective, int target,
            int stageId, int param, Reward reward) =>
            result.Add(new Definition(FirstMissionId + result.Count, chain, step,
                name, description, displayType, objective, target, stageId,
                param, reward));

        Add(0, 1, "Cadin Dojo 1", "Pop <R>1,500 Wib Wobs</R>.",
            MissionType.PopTotalPuni, ObjectiveKind.PopWibWobs, 1500, 0, 0,
            Yokai("Cadin", CadinId));
        Add(0, 2, "Cadin Dojo 2", "Clear any stage with <R>Cadin</R> on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.ClearWithYoukai,
            1, 0, CadinId, Item("Pink Coin", 24004));
        Add(0, 3, "Cadin Dojo 3", "Clear <R>Stage 46</R> using only Charming Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.ClearStageWithTribe,
            1, Stage46Id, CharmingTribe, Item("Large Exporb", 20503));
        Add(0, 4, "Cadin Dojo 4",
            "Clear <R>Sewer F Stage 10</R> with Cadin's Soultimate Move.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.FinishStageWithSpecificSoultimate, 1,
            SewerFStage10Id, CadinId, Item("Pink Coin G", 24012));
        Add(0, 5, "Cadin Dojo 5", "Defeat <R>McKraken</R> with Cadin on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.DefeatStageWithYoukai,
            1, McKrakenStageId, CadinId, Item("Small Soul Secrets", 29003));

        Add(1, 1, "Buhu Dojo 1", "Clear <R>Stage 5</R>.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.ClearStage,
            1, Stage5Id, 0, Yokai("Buhu", BuhuId));
        Add(1, 2, "Buhu Dojo 2", "Clear any stage with <R>Buhu</R> on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.ClearWithYoukai,
            1, 0, BuhuId, Item("Purple Coin", 24007));
        Add(1, 3, "Buhu Dojo 3", "Use <R>20 stun Soultimate Moves</R>.",
            MissionType.DoTotalSoults, ObjectiveKind.UseStunnerSoultimates,
            20, 0, 0, Item("Extension Charm", 40002));
        Add(1, 4, "Buhu Dojo 4", "Clear <R>Stage 147</R> using only Eerie Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.ClearStageWithTribe,
            1, Stage147Id, EerieTribe, Item("Purple Coin G", 24015));
        Add(1, 5, "Buhu Dojo 5", "Defeat <R>McKraken</R> with Buhu on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.DefeatStageWithYoukai,
            1, McKrakenStageId, BuhuId, Item("Small Soul Secrets", 29003));

        Add(2, 1, "Lie-in Dojo 1", "Deal <R>500 damage</R> with one Soultimate Move.",
            MissionType.CollectTotalScore, ObjectiveKind.SoultimateDamage,
            500, 0, 0, Yokai("Lie-in", LieInId));
        Add(2, 2, "Lie-in Dojo 2", "Clear any stage with <R>Lie-in</R> on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.ClearWithYoukai,
            1, 0, LieInId, Item("Red Coin", 24001));
        Add(2, 3, "Lie-in Dojo 3", "Clear <R>Stage 50</R> in 70 seconds or less.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.ClearStageUnderSeconds,
            1, Stage50Id, 70, Money(1000));
        Add(2, 4, "Lie-in Dojo 4", "Clear <R>Stage 147</R> using only Eerie Yo-kai.",
            MissionType.ClearStageWithRank, ObjectiveKind.ClearStageWithTribe,
            1, Stage147Id, EerieTribe, Item("Red Coin G", 24009));
        Add(2, 5, "Lie-in Dojo 5", "Defeat <R>McKraken</R> with Buhu on your team.",
            MissionType.CompleteStageInSeconds, ObjectiveKind.DefeatStageWithYoukai,
            1, McKrakenStageId, BuhuId, Item("Small Soul Secrets", 29003));

        Add(3, 1, "Sibling Rivalry",
            "Defeat <R>Wobblewok</R> with Lie-in, Cadin, and Buhu on your team using no more than <R>1 continue</R>.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.DefeatStageWithSiblingTeamAndMaxContinues,
            1, WobblewokStageId, 1, Item("Cheerful Coin", 25037, 5));
        Add(3, 2, "Sibling Rivalry 2",
            "Defeat <R>Dame Dedtime</R> with Lie-in, Cadin, and Buhu on your team using no more than <R>1 continue</R>.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.DefeatStageWithSiblingTeamAndMaxContinues,
            1, DameDedtimeStageId, 1, Item("Holy Exporb", 20505, 3));
        Add(3, 3, "Sibling Rivalry 3",
            "Defeat <R>Kat Kraydel</R> with Lie-in, Cadin, and Buhu on your team using no more than <R>3 continues</R>.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.DefeatStageWithSiblingTeamAndMaxContinues,
            1, KatKraydelStageId, 3, Item("Soul Secrets", 20703, 3));

        if (result.Count != 18)
            throw new InvalidOperationException(
                $"Event mission set must contain exactly 18 missions, found {result.Count}.");
        return result;
    }

    private static Reward Money(int count) =>
        new("Y-Money", RewardType.YMoney, 0, count);

    private static Reward Item(string name, int id, int count = 1) =>
        new(name, RewardType.Item, id, count);

    private static Reward Yokai(string name, int id) =>
        new(name, RewardType.Yokai, id, 1);
}
