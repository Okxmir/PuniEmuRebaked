using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Server-owned Mystery Way event missions. The original client has an Event
/// tab but does not ship the objectives used by this private-server event, so
/// both the master rows and their progression rules live here.
/// </summary>
public static class MysteryWayEventMissionData
{
    public const int FirstMissionId = 960001;
    public const int LastMissionId = 960109;

    private const int MysteryWayMapId = 4001;
    private const int SuperMysteryWayMapId = 4002;
    private const int UltraMysteryWayMapId = 4003;
    private const int MysteryBlingosStageId = 4001010;
    private const int SuperBlingosStageId = 4002013;
    private const int UltraBlingosStageId = 4003015;
    private const int DameDedtimeStageId = 1012032;

    private static readonly HashSet<long> WickedGeneralYoukaiIds =
    [
        2335000, // Unfairy
        2337000, // Untidy
        2336000, // Unkaind
        2338000, // Unpleasant
        2339000, // Unkeen
    ];

    private enum ObjectiveKind
    {
        ClearStage,
        CollectStars,
        TotalWins,
        MaxScore,
        MaxCombo,
        TotalBonusBalls,
        TotalSoultimates,
        TotalFever,
        SameTribeTeam,
        SpecificTribeTeam,
        AnyBlingos,
        BlingosScore,
        BlingosCombo,
        BlingosSoultimates,
        BlingosFever,
        BlingosClearTime,
        Betrayal,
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
        int Param,
        Reward Reward);

    private static readonly IReadOnlyList<Definition> Definitions =
        BuildDefinitions();
    private static readonly IReadOnlyDictionary<int, Definition>
        DefinitionById = Definitions.ToDictionary(x => x.MissionId);

    public static bool IsMysteryWayStage(int stageId)
    {
        int mapId = stageId / 1000;
        return mapId is MysteryWayMapId or
            SuperMysteryWayMapId or UltraMysteryWayMapId;
    }

    public static bool IsEventMission(int missionId) =>
        missionId >= FirstMissionId && missionId <= LastMissionId;

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        if (MysteryWayAccess.IsEnabled)
        {
            AppendDefinitionsToMasterTable(
                gamedataCache,
                "ywp_mst_daily_event_mission",
                Definitions.Where(definition =>
                    definition.Objective != ObjectiveKind.Betrayal),
                3);
        }

        // Betrayal is a permanent Normal mission. Its user row already uses
        // the Normal tab, so its master row must live in ywp_mst_mission too;
        // otherwise the client displays the notification badge but cannot
        // resolve (and therefore cannot render) the mission itself.
        AppendDefinitionsToMasterTable(
            gamedataCache,
            "ywp_mst_mission",
            Definitions.Where(definition =>
                definition.Objective == ObjectiveKind.Betrayal),
            1);
    }

    private static void AppendDefinitionsToMasterTable(
        ConcurrentDictionary<string, string> gamedataCache,
        string tableName,
        IEnumerable<Definition> definitions,
        int missionCategory)
    {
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

        string tableData = tableDataValue?.ToString() ?? string.Empty;
        var rows = tableData
            .Split('*', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        var rowById = rows
            .GroupBy(row => row.Split('|')[0], StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.Ordinal);

        foreach (Definition definition in definitions)
        {
            // Replace an already-generated row too. This matters when the
            // server data cache is rebuilt in-process after an event mission
            // has changed objective, wording or reward.
            rowById[definition.MissionId.ToString(
                CultureInfo.InvariantCulture)] = BuildMasterRow(
                    definition,
                    missionCategory);
        }

        json["tableData"] = string.Join('*', rowById.Values.OrderBy(row =>
            int.Parse(row.Split('|')[0], CultureInfo.InvariantCulture)));
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
    }

    /// <summary>
    /// Adds every custom objective to its intended mission tab. Completed
    /// rows remain untouched and claimed rows stay hidden, making this safe
    /// for existing saves and repeated calls.
    /// </summary>
    public static bool EnsureUserMissions(
        TableParser<YwpUserMission> userMission)
    {
        int removedEventMissions = 0;
        if (!MysteryWayAccess.IsEnabled || !MissionManager.EventMissionsEnabled)
        {
            removedEventMissions = userMission.Items.RemoveAll(mission =>
                IsEventMission(mission.MissionID) &&
                mission.MissionID != LastMissionId);
        }

        bool changed = removedEventMissions > 0;
        foreach (Definition definition in Definitions.Where(definition =>
                     (MysteryWayAccess.IsEnabled && MissionManager.EventMissionsEnabled) ||
                     definition.Objective == ObjectiveKind.Betrayal))
        {
            int intendedTab = definition.Objective == ObjectiveKind.Betrayal
                ? 1 // Normal
                : 3; // Event
            int intendedSeqNo = int.Parse(
                $"{intendedTab}{definition.MissionId}",
                CultureInfo.InvariantCulture);

            var existing = userMission.Items.FirstOrDefault(
                mission => mission.MissionID == definition.MissionId);
            if (existing != null)
            {
                if (existing.MissionParamTarget != definition.Target)
                {
                    // Some of the original event slots were converted to
                    // star objectives. Existing saves can already have the old
                    // objective claimed, in which case it would remain hidden
                    // forever unless this one-time target migration reopens it.
                    // Once the target has been updated, later menu opens no
                    // longer enter this branch, so the new reward cannot loop.
                    if (definition.Objective == ObjectiveKind.CollectStars)
                    {
                        existing.MissionParamProgress = 0;
                        existing.MissionCompleteStatus =
                            MissionCompleteStatus.NotComplete;
                        existing.IsAppear = intendedTab;
                        existing.NewStatus = MissionNewStatus.None;
                    }

                    existing.MissionParamTarget = definition.Target;
                    changed = true;
                }

                if (existing.MissionCompleteStatus !=
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    if (existing.IsAppear != intendedTab)
                    {
                        existing.IsAppear = intendedTab;
                        changed = true;
                    }

                    // Also migrate saves that received Betrayal while it was
                    // briefly configured as an Event-tab mission.
                    if (existing.SeqNo != intendedSeqNo)
                    {
                        existing.SeqNo = intendedSeqNo;
                        changed = true;
                    }
                }
                continue;
            }

            userMission.Items.Add(new YwpUserMission
            {
                SeqNo = intendedSeqNo,
                MissionID = definition.MissionId,
                IsAppear = intendedTab,
                MissionParamTarget = definition.Target,
                MissionParamProgress = 0,
                MissionCompleteStatus =
                    MissionCompleteStatus.NotComplete,
                // Custom missions are available immediately; do not flood
                // the client with "new mission" popups.
                NewStatus = MissionNewStatus.None,
            });
            changed = true;
        }

        return changed;
    }

    public static void UpdateBattleProgress(
        TableParser<YwpUserMission> userMission,
        int stageId,
        int score,
        int combo,
        int bonusBalls,
        int soultimates,
        int feverCount,
        int clearTimeSeconds,
        IReadOnlyCollection<long> equippedYoukaiIds)
    {
        bool isMysteryWayStage = IsMysteryWayStage(stageId);

        if (isMysteryWayStage && !MysteryWayAccess.IsEnabled)
        {
            return;
        }

        // The Betrayal mission deliberately uses one story boss. No other
        // story map, Score Attack or event is allowed to update this set.
        if (!isMysteryWayStage && stageId != DameDedtimeStageId)
        {
            return;
        }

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

            // Dame Dedtime must only update Betrayal. Conversely, Betrayal
            // must never progress from one of the Mystery Way stages.
            if ((!isMysteryWayStage &&
                 definition.Objective != ObjectiveKind.Betrayal) ||
                (isMysteryWayStage &&
                 definition.Objective == ObjectiveKind.Betrayal))
            {
                continue;
            }

            switch (definition.Objective)
            {
                case ObjectiveKind.ClearStage:
                    if (stageId == definition.Param)
                    {
                        Complete(mission, 1);
                    }
                    break;

                case ObjectiveKind.CollectStars:
                    // Star progress is derived from ywp_user_stage after the
                    // newly earned flags have been saved. It is deliberately
                    // not incremented here, so replaying a stage can never
                    // count the same star twice.
                    break;

                case ObjectiveKind.TotalWins:
                    AddProgress(mission, 1);
                    break;

                case ObjectiveKind.MaxScore:
                    SetMaximum(mission, score);
                    break;

                case ObjectiveKind.MaxCombo:
                    SetMaximum(mission, combo);
                    break;

                case ObjectiveKind.TotalBonusBalls:
                    AddProgress(mission, Math.Max(0, bonusBalls));
                    break;

                case ObjectiveKind.TotalSoultimates:
                    AddProgress(mission, Math.Max(0, soultimates));
                    break;

                case ObjectiveKind.TotalFever:
                    AddProgress(mission, Math.Max(0, feverCount));
                    break;

                case ObjectiveKind.SameTribeTeam:
                case ObjectiveKind.SpecificTribeTeam:
                    equippedYoukai ??= ResolveEquippedYoukai(
                        equippedYoukaiIds);
                    if (equippedYoukai.Count == 5 &&
                        equippedYoukai.Select(x => x.YoukaiKind).Distinct()
                            .Count() == 1 &&
                        (definition.Objective ==
                             ObjectiveKind.SameTribeTeam ||
                         equippedYoukai[0].YoukaiKind == definition.Param))
                    {
                        Complete(mission, 1);
                    }
                    break;

                case ObjectiveKind.AnyBlingos:
                    if (IsBlingosStage(stageId) &&
                        (definition.Param == 0 ||
                         definition.Param == stageId))
                    {
                        Complete(mission, 1);
                    }
                    break;

                case ObjectiveKind.BlingosScore:
                    if (stageId == UltraBlingosStageId)
                    {
                        SetMaximum(mission, score);
                    }
                    break;

                case ObjectiveKind.BlingosCombo:
                    if (stageId == UltraBlingosStageId)
                    {
                        SetMaximum(mission, combo);
                    }
                    break;

                case ObjectiveKind.BlingosSoultimates:
                    if (stageId == UltraBlingosStageId)
                    {
                        SetMaximum(mission, soultimates);
                    }
                    break;

                case ObjectiveKind.BlingosFever:
                    if (stageId == UltraBlingosStageId)
                    {
                        SetMaximum(mission, feverCount);
                    }
                    break;

                case ObjectiveKind.BlingosClearTime:
                    if (stageId == UltraBlingosStageId &&
                        clearTimeSeconds > 0 &&
                        clearTimeSeconds <= definition.Target)
                    {
                        Complete(mission, clearTimeSeconds);
                    }
                    break;

                case ObjectiveKind.Betrayal:
                    if (stageId == DameDedtimeStageId &&
                        HasExactWickedGeneralTeam(equippedYoukaiIds))
                    {
                        Complete(mission, 1);
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Rebuilds every Mystery Way star objective from the flags stored on the
    /// player's stages. This supports old saves, newly earned stars and repeat
    /// opens of the Missions menu without ever duplicating progress.
    /// </summary>
    public static bool RefreshStarProgress(
        TableParser<YwpUserMission> userMission,
        TableParser<YwpUserStage> userStage)
    {
        var starsByMap = new Dictionary<int, int>
        {
            [MysteryWayMapId] = CountStars(userStage, MysteryWayMapId, 11),
            [SuperMysteryWayMapId] = CountStars(
                userStage,
                SuperMysteryWayMapId,
                14),
            [UltraMysteryWayMapId] = CountStars(
                userStage,
                UltraMysteryWayMapId,
                16),
        };
        int totalStars = starsByMap.Values.Sum();
        bool changed = false;

        foreach (YwpUserMission mission in userMission.Items)
        {
            if (!DefinitionById.TryGetValue(
                    mission.MissionID,
                    out Definition? definition) ||
                definition.Objective != ObjectiveKind.CollectStars ||
                mission.MissionCompleteStatus ==
                    MissionCompleteStatus.CompleteRewardAcquired)
            {
                continue;
            }

            int stars = definition.Param == 0
                ? totalStars
                : starsByMap.GetValueOrDefault(definition.Param);
            int progress = Math.Min(definition.Target, stars);
            MissionCompleteStatus status = stars >= definition.Target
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

    private static int CountStars(
        TableParser<YwpUserStage> userStage,
        int mapId,
        int lastStageNumber)
    {
        return userStage.Items
            .Where(stage =>
                stage.StageId / 1000 == mapId &&
                stage.StageId % 1000 >= 1 &&
                stage.StageId % 1000 <= lastStageNumber)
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

    private static bool IsBlingosStage(int stageId) =>
        stageId is MysteryBlingosStageId or
            SuperBlingosStageId or UltraBlingosStageId;

    private static bool HasExactWickedGeneralTeam(
        IReadOnlyCollection<long> equippedYoukaiIds)
    {
        return equippedYoukaiIds.Count == WickedGeneralYoukaiIds.Count &&
            equippedYoukaiIds.ToHashSet().SetEquals(WickedGeneralYoukaiIds);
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
        CheckCompletion(mission);
    }

    private static void SetMaximum(YwpUserMission mission, int value)
    {
        mission.MissionParamProgress = Math.Min(
            mission.MissionParamTarget,
            Math.Max(mission.MissionParamProgress, Math.Max(0, value)));
        CheckCompletion(mission);
    }

    private static void Complete(YwpUserMission mission, int progress)
    {
        mission.MissionParamProgress = Math.Max(0, progress);
        mission.MissionCompleteStatus =
            MissionCompleteStatus.CompletePendingReward;
    }

    private static void CheckCompletion(YwpUserMission mission)
    {
        if (mission.MissionParamProgress >= mission.MissionParamTarget)
        {
            mission.MissionCompleteStatus =
                MissionCompleteStatus.CompletePendingReward;
        }
    }

    private static string BuildMasterRow(
        Definition definition,
        int missionCategory)
    {
        Reward reward = definition.Reward;
        return string.Join('|',
            definition.MissionId,
            missionCategory,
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
        var result = new List<Definition>(109);

        void Add(
            string name,
            string description,
            MissionType displayType,
            ObjectiveKind objective,
            int target,
            int param,
            Reward reward)
        {
            result.Add(new Definition(
                FirstMissionId + result.Count,
                name,
                description,
                displayType,
                objective,
                target,
                param,
                reward));
        }

        AddStageMissions(result, Add);

        // The first two slots in the original combat-win series are used by
        // the first Mystery Way star milestones. Keeping the block at eight
        // rows preserves all later mission IDs and the 108-mission total.
        AddStarMission(
            Add,
            "Mystery Way Stars 1",
            "Collect <R>10 stars</R> in Mystery Way.",
            10,
            MysteryWayMapId,
            Money(700));
        AddStarMission(
            Add,
            "Mystery Way Stars 2",
            "Collect <R>20 stars</R> in Mystery Way.",
            20,
            MysteryWayMapId,
            Item("Medium Exporb", 20502));

        int[] winTargets = [10, 15, 25, 40, 60, 100];
        Reward[] winRewards =
        [
            Money(900), Item("Medium Exporb", 20502), Money(1500),
            Item("Large Exporb", 20503), Item("Five-Star Coin", 25007),
            Item("Soul Secrets", 20703, 2),
        ];
        for (int index = 0; index < winTargets.Length; index++)
        {
            int target = winTargets[index];
            Add(
                $"Mystery Way Victor {index + 1}",
                $"Win <R>{target}</R> battles in Mystery Way.",
                MissionType.CollectTotalScore,
                ObjectiveKind.TotalWins,
                target,
                0,
                winRewards[index]);
        }

        AddStarMission(
            Add,
            "Super Mystery Way Stars 1",
            "Collect <R>15 stars</R> in Super Mystery Way.",
            15,
            SuperMysteryWayMapId,
            Money(1000));

        int[] scoreTargets =
            [100000, 200000, 350000, 500000, 750000, 1000000, 1500000];
        Reward[] scoreRewards =
        [
            Money(900), Item("Medium Exporb", 20502), Money(2000),
            Item("Five-Star Coin", 25007),
            Item("Purple Coin G", 24015), Item("Soul Secrets", 20703),
            Item("Super Soul Secrets", 29001),
        ];
        for (int index = 0; index < scoreTargets.Length; index++)
        {
            int target = scoreTargets[index];
            Add(
                $"Mystery Score {index + 1}",
                $"Score <R>{target:N0}</R> or more in one Mystery Way battle.",
                MissionType.CollectTotalScore,
                ObjectiveKind.MaxScore,
                target,
                0,
                scoreRewards[index]);
        }

        AddStarMission(
            Add,
            "Super Mystery Way Stars 2",
            "Collect <R>30 stars</R> in Super Mystery Way.",
            30,
            SuperMysteryWayMapId,
            Item("Large Exporb", 20503));

        int[] comboTargets = [20, 30, 40, 50, 65, 80, 100];
        Reward[] comboRewards =
        [
            Item("Small Exporb", 20501), Money(750),
            Item("Medium Exporb", 20502), Money(1500),
            Item("Mini Soul Secrets", 29002), Item("Five-Star Coin", 25007),
            Item("Soul Secrets", 20703, 2),
        ];
        for (int index = 0; index < comboTargets.Length; index++)
        {
            int target = comboTargets[index];
            Add(
                $"Mystery Combo {index + 1}",
                $"Perform a <R>{target}</R> combo in Mystery Way.",
                MissionType.MinimumComboInStage,
                ObjectiveKind.MaxCombo,
                target,
                0,
                comboRewards[index]);
        }

        AddStarMission(
            Add,
            "Ultra Mystery Way Stars 1",
            "Collect <R>20 stars</R> in Ultra Mystery Way.",
            20,
            UltraMysteryWayMapId,
            Money(1500));
        AddTotalSeries(
            Add,
            "Bonus Ball",
            MissionType.CreateTotalBonusBalls,
            ObjectiveKind.TotalBonusBalls,
            [10, 20, 35, 50, 75, 100, 150],
            [Item("Small Exporb", 20501), Money(750),
             Item("Medium Exporb", 20502), Money(1500),
             Item("Mini Soul Secrets", 29002), Item("Five-Star Coin", 25007),
             Item("Blue Coin G", 24014, 2)]);

        AddStarMission(
            Add,
            "Ultra Mystery Way Stars 2",
            "Collect <R>35 stars</R> in Ultra Mystery Way.",
            35,
            UltraMysteryWayMapId,
            Item("Holy Exporb", 20505));
        AddTotalSeries(
            Add,
            "Soultimate",
            MissionType.DoTotalSoults,
            ObjectiveKind.TotalSoultimates,
            [10, 20, 35, 50, 75, 100, 150],
            [Item("Small Exporb", 20501), Money(750),
             Item("Medium Exporb", 20502), Money(1500),
             Item("Mini Soul Secrets", 29002), Item("Small Soul Secrets", 29003),
             Item("Soul Secrets", 20703, 2)]);

        AddStarMission(
            Add,
            "Mystery Event Stars 1",
            "Collect <R>30 stars</R> across the Mystery Way event.",
            30,
            0,
            Money(1500));
        AddTotalSeries(
            Add,
            "Fever",
            MissionType.EnterFeverTimeTotalTimes,
            ObjectiveKind.TotalFever,
            [5, 10, 20, 35, 50],
            [Item("Small Exporb", 20501), Money(900),
             Item("Large Exporb", 20503), Item("Five-Star Coin", 25007),
             Item("Purple Coin G", 24015, 2)]);

        AddStarMission(
            Add,
            "Mystery Event Stars 2",
            "Collect <R>75 stars</R> across the Mystery Way event.",
            75,
            0,
            Item("Soul Secrets", 20703));

        string[] tribeNames =
            ["Brave", "Mysterious", "Tough", "Charming", "Heartful", "Shady", "Eerie", "Slippery"];
        string[] tribeCoinNames =
            ["Red Coin G", "Yellow Coin G", "Orange Coin G", "Pink Coin G", "Green Coin G", "Blue Coin G", "Purple Coin G", "Light Blue Coin G"];
        int[] tribeCoinIds =
            [24009, 24010, 24011, 24012, 24013, 24014, 24015, 24016];
        for (int tribe = 1; tribe <= tribeNames.Length; tribe++)
        {
            Add(
                $"{tribeNames[tribe - 1]} Mystery Team",
                $"Clear a Mystery Way stage using only <R>{tribeNames[tribe - 1]}</R> Yo-kai.",
                MissionType.DefeatBossWithTribe,
                ObjectiveKind.SpecificTribeTeam,
                1,
                tribe,
                Item(tribeCoinNames[tribe - 1], tribeCoinIds[tribe - 1]));
        }

        AddStarMission(
            Add,
            "Mystery Event Star Master",
            "Collect <R>all 123 stars</R> in the Mystery Way event.",
            123,
            0,
            Item("Super Soul Secrets", 29001));
        AddBlingosClear(Add, "Mystery Blingos", MysteryBlingosStageId,
            Item("Five-Star Coin", 25007));
        AddBlingosClear(Add, "Super Blingos", SuperBlingosStageId,
            Item("Blue Coin G", 24014));
        AddBlingosClear(Add, "Ultra Blingos", UltraBlingosStageId,
            Item("Purple Coin G", 24015));
        Add(
            "Ultra Blingos Score",
            "Score <R>500,000</R> or more against Ultra Blingos.",
            MissionType.CollectTotalScore,
            ObjectiveKind.BlingosScore,
            500000,
            UltraBlingosStageId,
            Item("Soul Secrets", 20703));
        Add(
            "Ultra Blingos Combo",
            "Perform a <R>50</R> combo against Ultra Blingos.",
            MissionType.MinimumComboInStage,
            ObjectiveKind.BlingosCombo,
            50,
            UltraBlingosStageId,
            Item("Special Coin", 25008));
        Add(
            "Ultra Blingos Soultimates",
            "Use <R>10</R> Soultimate Moves against Ultra Blingos in one battle.",
            MissionType.DoTotalSoults,
            ObjectiveKind.BlingosSoultimates,
            10,
            UltraBlingosStageId,
            Item("Holy Exporb", 20505));
        Add(
            "Ultra Blingos Fever",
            "Enter Fever Time <R>3</R> times against Ultra Blingos in one battle.",
            MissionType.EnterFeverTimeTotalTimes,
            ObjectiveKind.BlingosFever,
            3,
            UltraBlingosStageId,
            Item("Mystery Coin", 25009));
        Add(
            "Ultra Blingos Speed Clear",
            "Defeat Ultra Blingos in <R>120 seconds</R> or less.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.BlingosClearTime,
            120,
            UltraBlingosStageId,
            Item("Super Soul Secrets", 29001));

        Add(
            "Betrayal",
            "Defeat <R>Dame Dedtime</R> with Unfairy, Untidy, Unkaind, Unpleasant, and Unkeen.",
            MissionType.DefeatBossWithTribe,
            ObjectiveKind.Betrayal,
            1,
            DameDedtimeStageId,
            Item("Five-Star Coin", 25007, 3));

        if (result.Count != 109)
        {
            throw new InvalidOperationException(
                $"Event mission set must contain exactly 109 missions, found {result.Count}.");
        }

        return result;
    }

    private static void AddStageMissions(
        List<Definition> result,
        Action<string, string, MissionType, ObjectiveKind, int, int, Reward> add)
    {
        AddMapStages(
            add,
            "Mystery Way",
            MysteryWayMapId,
            10,
            11,
            300,
            [Item("Small Exporb", 20501), Money(450), Item("Nom Burger", 10504)],
            Item("Five-Star Coin", 25007));
        AddMapStages(
            add,
            "Super Mystery Way",
            SuperMysteryWayMapId,
            13,
            14,
            600,
            [Item("Medium Exporb", 20502), Money(750), Item("Blue Coin", 24006)],
            Item("Soul Secrets", 20703));
        AddMapStages(
            add,
            "Ultra Mystery Way",
            UltraMysteryWayMapId,
            15,
            16,
            900,
            [Item("Large Exporb", 20503), Money(1200), Item("Purple Coin", 24007)],
            Item("Special Coin", 25008));

        AddStarMission(
            add,
            "Mystery Way Star Master",
            "Collect <R>all 33 stars</R> in Mystery Way.",
            33,
            MysteryWayMapId,
            Item("Five-Star Coin", 25007));
        AddStarMission(
            add,
            "Super Mystery Way Star Master",
            "Collect <R>all 42 stars</R> in Super Mystery Way.",
            42,
            SuperMysteryWayMapId,
            Item("Blue Coin G", 24014));
        AddStarMission(
            add,
            "Ultra Mystery Way Star Master",
            "Collect <R>all 48 stars</R> in Ultra Mystery Way.",
            48,
            UltraMysteryWayMapId,
            Item("Purple Coin G", 24015));
    }

    private static void AddMapStages(
        Action<string, string, MissionType, ObjectiveKind, int, int, Reward> add,
        string mapName,
        int mapId,
        int normalStageCount,
        int hiddenStageNumber,
        int baseMoney,
        Reward[] rotatingRewards,
        Reward hiddenReward)
    {
        for (int stage = 1; stage <= normalStageCount; stage++)
        {
            int stageId = (mapId * 1000) + stage;
            Reward reward = stage == normalStageCount
                ? Item(mapId switch
                {
                    MysteryWayMapId => "Mini Soul Secrets",
                    SuperMysteryWayMapId => "Five-Star Coin",
                    _ => "Soul Secrets",
                }, mapId switch
                {
                    MysteryWayMapId => 29002,
                    SuperMysteryWayMapId => 25007,
                    _ => 20703,
                })
                : stage % 4 == 0
                    ? Money(baseMoney + (stage * 30))
                    : rotatingRewards[(stage - 1) % rotatingRewards.Length];

            add(
                $"{mapName} Stage {stage}",
                $"Clear <R>Stage {stage}</R> of {mapName}.",
                MissionType.CompleteStageInSeconds,
                ObjectiveKind.ClearStage,
                1,
                stageId,
                reward);
        }

        add(
            $"{mapName} Hidden Stage",
            $"Clear the <R>Hidden Stage</R> of {mapName}.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.ClearStage,
            1,
            (mapId * 1000) + hiddenStageNumber,
            hiddenReward);
    }

    private static void AddTotalSeries(
        Action<string, string, MissionType, ObjectiveKind, int, int, Reward> add,
        string label,
        MissionType displayType,
        ObjectiveKind objective,
        int[] targets,
        Reward[] rewards)
    {
        for (int index = 0; index < targets.Length; index++)
        {
            add(
                $"Mystery {label} {index + 1}",
                $"Accumulate <R>{targets[index]}</R> {label} actions in Mystery Way.",
                displayType,
                objective,
                targets[index],
                0,
                rewards[index]);
        }
    }

    private static void AddStarMission(
        Action<string, string, MissionType, ObjectiveKind, int, int, Reward> add,
        string name,
        string description,
        int target,
        int mapId,
        Reward reward)
    {
        add(
            name,
            description,
            mapId == 0
                ? MissionType.CollectTotalStars
                : MissionType.CollectStarsInMap,
            ObjectiveKind.CollectStars,
            target,
            mapId,
            reward);
    }

    private static void AddBlingosClear(
        Action<string, string, MissionType, ObjectiveKind, int, int, Reward> add,
        string name,
        int stageId,
        Reward reward)
    {
        add(
            name,
            $"Defeat <R>{name}</R>.",
            MissionType.CompleteStageInSeconds,
            ObjectiveKind.AnyBlingos,
            1,
            stageId,
            reward);
    }

    private static Reward Money(int amount) =>
        new($"{amount}y", RewardType.YMoney, 0, amount);

    private static Reward Item(string name, int itemId) =>
        new(name, RewardType.Item, itemId, 1);

    private static Reward Item(string name, int itemId, int count) =>
        new(name, RewardType.Item, itemId, Math.Max(1, count));
}
