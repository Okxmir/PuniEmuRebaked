using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.DataClasses.Mission.CustomMissionCfg;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Permanent Normal-tab missions for Old Mansion Path and the three rare
/// Sewer encounters. The Sewer objectives form one sequential mission chain.
/// </summary>
public static class OldMansionMissionData
{
    public const int FirstMissionId = 973001;
    public const int LastMissionId = 973008;

    private const int NormalCategory = 1;
    private const int OldMansionStage8Id = 1017008;
    private const int AllStarsMissionId = 973004;
    private const int FirstSewerMissionId = 973005;
    private const int SewerSeriesId = 97;

    private static readonly long[] BrotherhoodTeam =
        [2160020, 2160000, 2159000, 2159010];
    private static readonly long[] EvolutionsTeam =
        [2150000, 2200010, 2168000, 2185000, 2200000];
    private static readonly long[] RankETeam =
        [2182000, 2118000, 2106000];

    private enum ObjectiveKind
    {
        BrotherhoodTeam,
        EvolutionsTeam,
        RankETeam,
        AllOldMansionStars,
        BefriendYoukai,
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
        int Parameter,
        Reward Reward);

    private static readonly IReadOnlyList<Definition> Definitions =
    [
        new(
            973001,
            "Brotherhood",
            "Clear any stage with <R>Komiger, Komane, Komasan, and Komajiro</R> on your team.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.BrotherhoodTeam,
            1,
            0,
            Item("Amazing Milk", 10304, 2)),
        new(
            973002,
            "EVOLUTIONS!!",
            "Clear <R>Stage 30-8</R> of Old Mansion Path with <R>Cadable, Alhail, Hungorge, Moskevil, and Drizzle</R>.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.EvolutionsTeam,
            1,
            OldMansionStage8Id,
            Item("Five-Star Coin", 25007, 2)),
        new(
            973003,
            "New Rank E Generation",
            "Clear <R>Stage 30-8</R> of Old Mansion Path with <R>Ake, Snotsolong, and Cutta-nah</R> on your team.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.RankETeam,
            1,
            OldMansionStage8Id,
            Item("Mystery Coin", 25009)),
        new(
            AllStarsMissionId,
            "All Stars: Old Mansion Path",
            "Collect <R>all 24 stars</R> in Old Mansion Path.",
            MissionType.CollectStarsInMap,
            ObjectiveKind.AllOldMansionStars,
            24,
            (int)OldMansionAccess.MapId,
            Money(3000)),
        new(
            973005,
            "Suspicious Sewer 1",
            "Befriend <R>Fishpicable</R>.",
            MissionType.BefriendSpecificYokai,
            ObjectiveKind.BefriendYoukai,
            1,
            2215000,
            Item("Light-Blue Coin", 24008)),
        new(
            973006,
            "Suspicious Sewer 2",
            "Befriend <R>Slush</R>.",
            MissionType.BefriendSpecificYokai,
            ObjectiveKind.BefriendYoukai,
            1,
            2199010,
            Item("Purple Coin", 24007)),
        new(
            973007,
            "Suspicious Sewer 3",
            "Befriend <R>Droplette</R>.",
            MissionType.BefriendSpecificYokai,
            ObjectiveKind.BefriendYoukai,
            1,
            2199000,
            Item("Purple Coin G", 24015)),
        new(
            973008,
            "Suspicious Sewer 4",
            "Befriend <R>Gush</R>.",
            MissionType.BefriendSpecificYokai,
            ObjectiveKind.BefriendYoukai,
            1,
            2199020,
            Money(4500)),
    ];

    private static readonly IReadOnlyDictionary<int, Definition>
        DefinitionById = Definitions.ToDictionary(x => x.MissionId);

    public static bool IsMission(int missionId) =>
        missionId >= FirstMissionId && missionId <= LastMissionId;

    public static bool IsServerManagedMission(int missionId) =>
        missionId >= FirstMissionId && missionId < FirstSewerMissionId;

    public static bool IsSewerMission(int missionId) =>
        missionId >= FirstSewerMissionId && missionId <= LastMissionId;

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        const string tableName = "ywp_mst_mission";
        if (!gamedataCache.TryGetValue(tableName, out string? rawJson))
            return;

        var json = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawJson);
        if (json == null ||
            !json.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        var rowById = rawRows
            .Split('*', StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(row => row.Split('|')[0], StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.Ordinal);

        bool changed = false;
        foreach (Definition definition in Definitions)
        {
            string id = definition.MissionId.ToString(
                CultureInfo.InvariantCulture);
            string row = BuildMasterRow(definition);
            if (!rowById.TryGetValue(id, out string? existing) ||
                !string.Equals(existing, row, StringComparison.Ordinal))
            {
                rowById[id] = row;
                changed = true;
            }
        }

        if (!changed) return;

        json["tableData"] = string.Join('*', rowById.Values.OrderBy(row =>
            int.Parse(row.Split('|')[0], CultureInfo.InvariantCulture)));
        if (json.TryGetValue("version", out string? rawVersion) &&
            int.TryParse(rawVersion, out int version))
        {
            json["version"] = (version + 1).ToString(
                CultureInfo.InvariantCulture);
        }
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
        BumpMissionMasterVersion(gamedataCache);
    }

    public static void AppendToMissionConfig(
        List<SeriesCfgItem> seriesConfig)
    {
        SeriesCfgItem? sewerSeries = seriesConfig.FirstOrDefault(item =>
            item.SeriesID == SewerSeriesId);
        if (sewerSeries == null)
        {
            sewerSeries = new SeriesCfgItem
            {
                SeriesID = SewerSeriesId,
                SeriesName = "Suspicious Sewer",
                Missions = [],
            };
            seriesConfig.Add(sewerSeries);
        }

        sewerSeries.Missions ??= [];
        foreach (Definition definition in Definitions.Where(definition =>
                     definition.Objective == ObjectiveKind.BefriendYoukai))
        {
            if (sewerSeries.Missions.Any(mission =>
                    mission.MissionID == definition.MissionId))
            {
                continue;
            }

            sewerSeries.Missions.Add(new MissionCfgItem
            {
                MissionID = definition.MissionId,
                MissionName = definition.Name,
                MissionType = definition.DisplayType,
                Params = [definition.Parameter],
            });
        }
    }

    public static bool EnsureUserMissions(
        TableParser<YwpUserMission> userMission)
    {
        bool changed = false;

        foreach (Definition definition in Definitions.Where(definition =>
                     definition.Objective != ObjectiveKind.BefriendYoukai))
        {
            changed |= EnsureMission(
                userMission,
                definition,
                NormalCategory);
        }

        List<Definition> sewerSteps = Definitions
            .Where(definition =>
                definition.Objective == ObjectiveKind.BefriendYoukai)
            .OrderBy(definition => definition.MissionId)
            .ToList();
        int currentIndex = -1;
        for (int index = 0; index < sewerSteps.Count; index++)
        {
            YwpUserMission? row = FindMission(
                userMission,
                sewerSteps[index].MissionId);
            if (row?.MissionCompleteStatus ==
                MissionCompleteStatus.CompleteRewardAcquired)
            {
                if (row.IsAppear != 0)
                {
                    row.IsAppear = 0;
                    changed = true;
                }
                continue;
            }

            currentIndex = index;
            break;
        }

        if (currentIndex >= 0)
        {
            changed |= EnsureMission(
                userMission,
                sewerSteps[currentIndex],
                NormalCategory);

            for (int index = currentIndex + 1;
                 index < sewerSteps.Count;
                 index++)
            {
                YwpUserMission? later = FindMission(
                    userMission,
                    sewerSteps[index].MissionId);
                if (later != null &&
                    later.MissionCompleteStatus !=
                        MissionCompleteStatus.CompleteRewardAcquired &&
                    later.IsAppear != 0)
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
        IReadOnlyCollection<long> equippedYoukaiIds)
    {
        HashSet<long> team = equippedYoukaiIds.ToHashSet();
        foreach (Definition definition in Definitions.Where(definition =>
                     definition.Objective is
                         ObjectiveKind.BrotherhoodTeam or
                         ObjectiveKind.EvolutionsTeam or
                         ObjectiveKind.RankETeam))
        {
            YwpUserMission? mission = FindMission(
                userMission,
                definition.MissionId);
            if (mission == null ||
                mission.IsAppear != NormalCategory ||
                mission.MissionCompleteStatus !=
                    MissionCompleteStatus.NotComplete)
            {
                continue;
            }

            bool completed = definition.Objective switch
            {
                ObjectiveKind.BrotherhoodTeam =>
                    ContainsAll(team, BrotherhoodTeam),
                ObjectiveKind.EvolutionsTeam =>
                    stageId == OldMansionStage8Id &&
                    equippedYoukaiIds.Count == 5 &&
                    ContainsAll(team, EvolutionsTeam),
                ObjectiveKind.RankETeam =>
                    stageId == OldMansionStage8Id &&
                    ContainsAll(team, RankETeam),
                _ => false,
            };

            if (completed) Complete(mission);
        }
    }

    public static bool RefreshStarProgress(
        TableParser<YwpUserMission> userMission,
        TableParser<YwpUserStage> userStage)
    {
        YwpUserMission? mission = FindMission(
            userMission,
            AllStarsMissionId);
        if (mission == null ||
            mission.MissionCompleteStatus ==
                MissionCompleteStatus.CompleteRewardAcquired)
        {
            return false;
        }

        int stars = userStage.Items
            .Where(stage =>
                stage.StageId >= OldMansionAccess.FirstStageId &&
                stage.StageId <= OldMansionStage8Id)
            .Sum(stage =>
                Math.Clamp(stage.Star1, 0, 1) +
                Math.Clamp(stage.Star2, 0, 1) +
                Math.Clamp(stage.Star3, 0, 1));
        int progress = Math.Min(mission.MissionParamTarget, stars);
        MissionCompleteStatus status =
            progress >= mission.MissionParamTarget
                ? MissionCompleteStatus.CompletePendingReward
                : MissionCompleteStatus.NotComplete;

        bool changed = false;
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
        return changed;
    }

    private static bool EnsureMission(
        TableParser<YwpUserMission> userMission,
        Definition definition,
        int visibleCategory)
    {
        YwpUserMission? mission = FindMission(
            userMission,
            definition.MissionId);
        int expectedCategory = mission?.MissionCompleteStatus ==
            MissionCompleteStatus.CompleteRewardAcquired
                ? 0
                : visibleCategory;
        int sequence = BuildSequenceNumber(definition.MissionId);

        if (mission == null)
        {
            userMission.Items.Add(new YwpUserMission
            {
                SeqNo = sequence,
                MissionID = definition.MissionId,
                IsAppear = expectedCategory,
                MissionParamTarget = definition.Target,
                MissionParamProgress = 0,
                MissionCompleteStatus =
                    MissionCompleteStatus.NotComplete,
                NewStatus = MissionNewStatus.None,
            });
            return true;
        }

        bool changed = false;
        if (mission.SeqNo != sequence)
        {
            mission.SeqNo = sequence;
            changed = true;
        }
        if (mission.IsAppear != expectedCategory)
        {
            mission.IsAppear = expectedCategory;
            changed = true;
        }
        if (mission.MissionParamTarget != definition.Target)
        {
            mission.MissionParamTarget = definition.Target;
            mission.MissionParamProgress = Math.Min(
                mission.MissionParamProgress,
                definition.Target);
            changed = true;
        }
        return changed;
    }

    private static YwpUserMission? FindMission(
        TableParser<YwpUserMission> userMission,
        int missionId) => userMission.Items.FirstOrDefault(
            mission => mission.MissionID == missionId);

    private static bool ContainsAll(
        HashSet<long> team,
        IEnumerable<long> required) => required.All(team.Contains);

    private static void Complete(YwpUserMission mission)
    {
        mission.MissionParamProgress = mission.MissionParamTarget;
        mission.MissionCompleteStatus =
            MissionCompleteStatus.CompletePendingReward;
    }

    private static int BuildSequenceNumber(int missionId) => int.Parse(
        NormalCategory.ToString(CultureInfo.InvariantCulture) +
        missionId.ToString(CultureInfo.InvariantCulture),
        CultureInfo.InvariantCulture);

    private static string BuildMasterRow(Definition definition)
    {
        Reward reward = definition.Reward;
        return string.Join('|',
            definition.MissionId,
            NormalCategory,
            definition.Name,
            definition.Description,
            "", "", 1, 0, 0, 0, 0,
            (int)definition.DisplayType,
            0, 0, 0,
            reward.Name,
            (int)reward.Type,
            reward.Id,
            reward.Count,
            0);
    }

    private static void BumpMissionMasterVersion(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        if (gamedataCache.TryGetValue(
                "mstVersionMaster",
                out string? rawMasterVersion) &&
            int.TryParse(rawMasterVersion, out int masterVersion))
        {
            gamedataCache["mstVersionMaster"] =
                (masterVersion + 1).ToString(CultureInfo.InvariantCulture);
        }

        foreach (string tableName in new[]
                 {
                     "ywp_mst_version_master",
                     "ywp_mst_version_master_unchecked",
                 })
        {
            if (!gamedataCache.TryGetValue(
                    tableName,
                    out string? rawVersionTable))
            {
                continue;
            }

            var table = JsonConvert.DeserializeObject<
                Dictionary<string, string>>(rawVersionTable);
            if (table == null ||
                !table.TryGetValue("tableData", out string? rawRows))
            {
                continue;
            }

            string[] rows = rawRows.Split('*');
            for (int index = 0; index < rows.Length; index++)
            {
                string[] fields = rows[index].Split('|');
                if (fields.Length < 2 ||
                    fields[0] != "ywp_mst_mission" ||
                    !int.TryParse(fields[1], out int missionVersion))
                {
                    continue;
                }

                fields[1] = (missionVersion + 1).ToString(
                    CultureInfo.InvariantCulture);
                rows[index] = string.Join('|', fields);
                break;
            }

            table["tableData"] = string.Join('*', rows);
            if (table.TryGetValue("version", out string? rawVersion) &&
                int.TryParse(rawVersion, out int version))
            {
                table["version"] = (version + 1).ToString(
                    CultureInfo.InvariantCulture);
            }
            gamedataCache[tableName] = JsonConvert.SerializeObject(table);
        }
    }

    private static Reward Item(string name, int id, int count = 1) =>
        new(name, RewardType.Item, id, count);

    private static Reward Money(int count) =>
        new("Y-Money", RewardType.YMoney, 0, count);
}
