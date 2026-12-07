using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.DataClasses.Mission.CustomMissionCfg;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.Logic;
using System.Collections.Immutable;
using Puniemu.Src.Server.GameServer.Logic.Scramble;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class MissionManager
    {
        // Compatibility for the retired Dojo/Mystery Way mission seeders.
        public static bool EventMissionsEnabled => false;
        // Retire only Event rows; preserve Normal/Daily saves, including Betrayal.
        public static bool RemoveRetiredEventMissions(TableParser<YwpUserMission> userMission)
        {
            var otherIds = GetMstMission().Items.Concat(GetMstDailyMission().Items)
                .Where(m => m.Unk1 is 1 or 2).Select(m => m.MissionID).ToHashSet();
            return userMission.Items.RemoveAll(m =>
                (!TerrorEventData.IsEnabled || !TerrorMissionData.IsMission(m.MissionID)) &&
                !ScrambleMissionCatalog.IsMission(m.MissionID) &&
                !GlobalGlobuleCatalog.IsMission(m.MissionID) &&
                !otherIds.Contains(m.MissionID) &&
                (m.IsAppear == 3 || m.SeqNo.ToString().StartsWith("3", StringComparison.Ordinal) ||
                 m.MissionID is >= 960001 and <= 960108 or >= 972001 and <= 972018 or >= 975001 and <= 975026)) > 0;
        }

        private static TableParser<YwpMstMission> _mstMission = null;
        private static TableParser<YwpMstMission> _mstDailyMission = null;
        private static IReadOnlyDictionary<int, YwpMstMission>
            _mstMissionById = null;
        private static IReadOnlyDictionary<int, YwpMstMission>
            _mstDailyMissionById = null;
        private static readonly object _masterDataLock = new();

        private const string DailyMissionDateTable =
            "puniemu_daily_mission_date";

        // ywp_user_icon_budge uses menu/tutorial IDs. ID 5 is the red
        // notification displayed on the Missions button.
        private const string MissionIconBadgeId = "5";

        // These temporary Mimikin missions were used by an older daily-
        // mission workaround. They are normal-tab missions and some existing
        // saves still contain one or several copies, which makes the client
        // display "Befriend with Mimikin" instead of the real daily mission.
        // They are no longer part of the playable mission progression.
        private static readonly ImmutableHashSet<int>
            ObsoleteMimikinMissionIds =
            Enumerable.Range(998400, 7).ToImmutableHashSet();

        // The daily master table contains the texts and rewards, while the
        // original client keeps these targets outside ywp_mst_mission.
        private static readonly Dictionary<int, int> DailyMissionTargets =
            new()
            {
                [201001] = 50000, // Score 50,000
                [201002] = 15,    // Perform 15 Soultimate Moves
                [201003] = 1500,  // Pop 1,500 Wib Wobs
            };

        //Which missions DONT carry over progress in the series
        private static readonly ImmutableHashSet<MissionType> NotCarryOver = [
            MissionType.BuySpecificItemAtShop,
            MissionType.UseSpecificItemInBattle,
            MissionType.BefriendSpecificYokai,
            MissionType.GetSpecificYokaiToLevel,
            MissionType.DefeatBossWithTribe,
            MissionType.ClearStageWithRank,
        ];

        private static readonly int[] TribeChallengeBossStages =
        [
            1001015, // Slimamander
            1002020, // SV Snaggerjag
            1003025, // Sproink
            1004025, // Massiface
            1005025, // Dr. Maddiman
            1006025, // Phantasmurai
            1007025, // Eyeclone
            1008023, // McKraken
        ];

        private static readonly Dictionary<int, (int StageId, RarityType Rank)> RankChallenges = new()
        {
            [118065] = (2001007, RarityType.RarityE),
            [118066] = (2001007, RarityType.RarityD),
            [118067] = (2002008, RarityType.RarityE),
            [118068] = (2002008, RarityType.RarityD),
            [118069] = (2002008, RarityType.RarityC),
            [118070] = (2003008, RarityType.RarityD),
            [118071] = (2003008, RarityType.RarityC),
            [118072] = (2004009, RarityType.RarityC),
            [118073] = (2004009, RarityType.RarityB),
            [118074] = (2005009, RarityType.RarityB),
            [118075] = (2005009, RarityType.RarityA),
            [118076] = (2006010, RarityType.RarityA),
            [118077] = (2006010, RarityType.RarityS),
        };

        // These missions use the stars already stored in ywp_user_stage. Recounting
        // them makes the missions work for both new clears and existing saves.
        private static readonly Dictionary<int, (int MapId, int Target)> MapStarRequirements = new()
        {
            [110002] = (2016, 51), // All stars in Infinite Inferno - 8th Circle
            [110020] = (1015, 80), // 80 stars in Yopple HQ
        };

        //Which mission types need just a basic progress check
        private static readonly ImmutableHashSet<MissionType> BasicProgress = [
            MissionType.CollectTotalScore,
            MissionType.CollectTotalStars,
            MissionType.SendTotalSpirits,
            MissionType.TotalCrank,
            MissionType.TotalLoginDays,
            MissionType.UseTotalItems,
            MissionType.AddTotalYokaiToMedallium,
            MissionType.FuseTotalYokai,
            MissionType.TotalPurchaseShop,
            MissionType.TotalScoreInScoreAttack,
            MissionType.CreateTotalBonusBalls,
            MissionType.DoTotalSoults,
            MissionType.PopTotalPuni,
            MissionType.EnterFeverTimeTotalTimes,
        ];

        //Which mission types just need a basic check with a param
        private static readonly ImmutableHashSet<MissionType> BasicParam = [
            MissionType.BefriendSpecificYokai,
            MissionType.BuySpecificItemAtShop,
            MissionType.UseSpecificItemInBattle
        ];
        private static async Task<TableParser<YwpUserMission>> GetUserMission(string gdkey)
        {
            var raw = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_mission");
            return new TableParser<YwpUserMission>(raw);
        }

        public static void SortUserMission(TableParser<YwpUserMission> userMission, int finishedMissionsIsAppear, bool killNewPopup)
        {
            List<YwpUserMission> newOrder = [];
            //First kill all the new mission popups
            foreach(var mission in userMission.Items)
            {
                if ((!ScrambleRuntimeMissions.Enabled && ScrambleMissionCatalog.IsMission(mission.MissionID)) ||
                    (!GlobalGlobuleEvent.Enabled && GlobalGlobuleCatalog.IsMission(mission.MissionID)))
                {
                    mission.IsAppear = 0;
                    mission.NewStatus = MissionNewStatus.None;
                    continue;
                }
                if(mission.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired)
                    mission.IsAppear = (TerrorMissionData.IsMission(mission.MissionID) || ScrambleMissionCatalog.IsMission(mission.MissionID) || GlobalGlobuleCatalog.IsMission(mission.MissionID)) && finishedMissionsIsAppear != 0 ? 3 : finishedMissionsIsAppear;
                if((mission.NewStatus == MissionNewStatus.ShowNewPopup || mission.NewStatus == MissionNewStatus.ShowNewTag) && killNewPopup)
                {
                    mission.NewStatus = MissionNewStatus.None;
                }
            }
            //Add it by this order:
            //Missions with pending reward -> mission in progress -> missions done (with isAppear as false)
            newOrder.AddRange(userMission.Items.Where(x =>
                x.IsAppear != 0 &&
                x.MissionCompleteStatus ==
                    MissionCompleteStatus.CompletePendingReward));
            newOrder.AddRange(userMission.Items.Where(x =>
                x.IsAppear != 0 &&
                x.MissionCompleteStatus ==
                    MissionCompleteStatus.NotComplete));

            newOrder.AddRange(
                userMission.Items
                    .Where(x => x.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired)
                    .OrderBy(x => x.MissionID)   
            );

            // Keep the requested Event order even when some rewards are ready.
            var orderedEvent = new Queue<YwpUserMission>(newOrder.Where(m => TerrorMissionData.IsMission(m.MissionID)).OrderBy(m => TerrorMissionData.GetDisplayOrder(m.MissionID)));
            userMission.Items = newOrder.Select(m => TerrorMissionData.IsMission(m.MissionID) ? orderedEvent.Dequeue() : m).ToList();
        }

        public static void HidePausedEventMissions(TableParser<YwpUserMission> userMission)
        {
            foreach (var mission in userMission.Items)
                if ((!ScrambleRuntimeMissions.Enabled && ScrambleMissionCatalog.IsMission(mission.MissionID)) ||
                    (!GlobalGlobuleEvent.Enabled && GlobalGlobuleCatalog.IsMission(mission.MissionID)))
                {
                    mission.IsAppear = 0;
                    mission.NewStatus = MissionNewStatus.None;
                }
        }

        /// <summary>
        /// Prevents a Missions tab notification from remaining active when
        /// that specific tab has no visible reward to claim. The client uses
        /// NewStatus for the Daily/Normal/Event tab marker, so checking only
        /// whether any mission is claimable can incorrectly keep Event marked
        /// because a reward is waiting in Normal or Daily.
        /// </summary>
        public static bool ClearNewStatusWhenNothingIsClaimable(
            TableParser<YwpUserMission> userMission)
        {
            var changed = false;

            var categoriesWithClaimableReward = userMission.Items
                .Where(IsClaimableMission)
                .Select(mission => mission.IsAppear)
                .ToHashSet();

            foreach (var mission in userMission.Items)
            {
                if (mission.NewStatus == MissionNewStatus.None ||
                    categoriesWithClaimableReward.Contains(mission.IsAppear))
                {
                    continue;
                }

                mission.NewStatus = MissionNewStatus.None;
                changed = true;
            }

            return changed;
        }

        /// <summary>Call after serializing the reward response, before saving the mission table.</summary>
        public static void ClearDeliveredMissionPopups(TableParser<YwpUserMission> userMission)
        {
            foreach (var mission in userMission.Items)
                if (mission.NewStatus == MissionNewStatus.ShowNewPopup)
                    mission.NewStatus = MissionNewStatus.None;
            ClearNewStatusWhenNothingIsClaimable(userMission);
        }

        public static bool HasClaimableMission(
            TableParser<YwpUserMission> userMission)
        {
            return userMission.Items.Any(IsClaimableMission);
        }

        private static bool IsClaimableMission(YwpUserMission mission)
        {
            return
                mission.IsAppear != 0 &&
                mission.MissionCompleteStatus ==
                    MissionCompleteStatus.CompletePendingReward &&
                FindMstMission(mission.MissionID) != null;
        }

        /// <summary>
        /// Synchronizes the actual Missions menu badge sent by the protocol.
        /// The APK does not recompute this value from ywp_user_mission after a
        /// reward response; it expects ywp_user_icon_budge to be returned too.
        /// </summary>
        public static bool UpdateMissionIconBadge(
            TableParser<YwpUserMission> userMission,
            Puniemu.Src.TableParser.Logic.TableParser userIconBudge)
        {
            string expectedValue = HasClaimableMission(userMission)
                ? "1"
                : "0";
            var row = userIconBudge.Table.FirstOrDefault(entry =>
                entry.Length > 0 && entry[0] == MissionIconBadgeId);

            if (row == null)
            {
                userIconBudge.AddRow([MissionIconBadgeId, expectedValue]);
                return true;
            }

            if (row.Length < 2)
            {
                int index = userIconBudge.Table.IndexOf(row);
                userIconBudge.Table[index] =
                    [MissionIconBadgeId, expectedValue];
                return true;
            }

            if (row[1] == expectedValue) return false;

            row[1] = expectedValue;
            return true;
        }

        public static async Task SaveUserMission(string gdkey, TableParser<YwpUserMission> userMission)
        {
            RemoveRetiredEventMissions(userMission);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_mission", userMission.ToString());
        }

        private static readonly List<SeriesCfgItem> _seriesCfg =
            BuildSeriesCfg();
        private static readonly IReadOnlyDictionary<
            int,
            (SeriesCfgItem Series, int Index)> _missionCfgById =
            BuildMissionCfgLookup();

        private static List<SeriesCfgItem> BuildSeriesCfg()
        {
            var series = JsonConvert.DeserializeObject<List<SeriesCfgItem>>(
                DataManager.Logic.DataManager.GameDataManager
                    .GamedataCache["mission_cfg"])!;
            ExtendedTribeMissionData.AppendToMissionConfig(series);
            OldMansionMissionData.AppendToMissionConfig(series);
            return series;
        }

        private static IReadOnlyDictionary<
            int,
            (SeriesCfgItem Series, int Index)> BuildMissionCfgLookup()
        {
            var lookup = new Dictionary<
                int,
                (SeriesCfgItem Series, int Index)>();

            foreach (var series in _seriesCfg)
            {
                for (int index = 0; index < series.Missions.Count; index++)
                {
                    lookup.TryAdd(
                        series.Missions[index].MissionID,
                        (series, index));
                }
            }

            return lookup;
        }

        public static TableParser<YwpMstMission> GetMstMission()
        {
            if(_mstMission == null)
            {
                lock (_masterDataLock)
                {
                    if (_mstMission == null)
                    {
                        var raw = DataManager.Logic.DataManager.GameDataManager
                            .GamedataCache["ywp_mst_mission"];
                        var json = JsonConvert.DeserializeObject<
                            Dictionary<string, object>>(raw);
                        var table = new TableParser<YwpMstMission>(
                            (string)json["tableData"]);
                        _mstMissionById = table.Items
                            .GroupBy(mission => mission.MissionID)
                            .ToDictionary(
                                group => group.Key,
                                group => group.First());
                        _mstMission = table;
                    }
                }
            }
            return _mstMission;
        }

        public static TableParser<YwpMstMission> GetMstDailyMission()
        {
            if (_mstDailyMission == null)
            {
                lock (_masterDataLock)
                {
                    if (_mstDailyMission == null)
                    {
                        var raw = DataManager.Logic.DataManager.GameDataManager
                            .GamedataCache[
                                "ywp_mst_daily_event_mission"];
                        var json = JsonConvert.DeserializeObject<
                            Dictionary<string, object>>(raw);
                        var table = new TableParser<YwpMstMission>(
                            (string)json["tableData"]);
                        _mstDailyMissionById = table.Items
                            .GroupBy(mission => mission.MissionID)
                            .ToDictionary(
                                group => group.Key,
                                group => group.First());
                        _mstDailyMission = table;
                    }
                }
            }

            return _mstDailyMission;
        }

        public static YwpMstMission FindMstMission(int missionId)
        {
            GetMstMission();
            if (_mstMissionById.TryGetValue(
                    missionId,
                    out var normalMission))
            {
                return normalMission.Unk1 == 3 ? null : normalMission;
            }

            GetMstDailyMission();
            return _mstDailyMissionById.TryGetValue(
                missionId,
                out var dailyMission)
                ? (dailyMission.Unk1 == 3 && !TerrorMissionData.IsMission(missionId) && !ScrambleMissionCatalog.IsMission(missionId) && !GlobalGlobuleCatalog.IsMission(missionId) ? null : dailyMission)
                : null;
        }

        public static async Task EnsureDailyMissionsAsync(
            string gdkey,
            TableParser<YwpUserMission> userMission)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            string storedDate =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(
                        gdkey,
                        DailyMissionDateTable)
                ?? string.Empty;

            bool isNewDay = !string.Equals(
                storedDate,
                today,
                StringComparison.Ordinal);
            // Older reward responses could leave two rows with the same
            // sequence number in a save. The client would then show one copy
            // as acquired and the other as claimable, allowing the reward to
            // reappear indefinitely. Keep the most advanced copy before any
            // other mission repair runs.
            bool changed = RemoveDuplicateMissionRows(userMission);
            changed |= RemoveObsoleteMimikinMissions(userMission);

            if (isNewDay)
            {
                userMission.Items.RemoveAll(
                    mission =>
                        DailyMissionTargets.ContainsKey(mission.MissionID));
                changed = true;
            }

            foreach (var dailyMission in GetMstDailyMission().Items.Where(
                         mission =>
                             DailyMissionTargets.ContainsKey(
                                 mission.MissionID)))
            {
                // UserMission's third field is the mission tab, despite its
                // historical IsAppear name: 1 = Normal, 2 = Daily, 3 = Event.
                // Daily IDs overlap normal IDs, so this value must be 2.
                int expectedSeqNo = int.Parse(
                    dailyMission.Unk1.ToString() +
                    dailyMission.MissionID);
                int expectedTarget =
                    DailyMissionTargets[dailyMission.MissionID];
                var existingMission = userMission.Items.FirstOrDefault(
                    mission =>
                        mission.MissionID == dailyMission.MissionID);
                if (existingMission != null)
                {
                    if (existingMission.SeqNo != expectedSeqNo)
                    {
                        existingMission.SeqNo = expectedSeqNo;
                        changed = true;
                    }

                    int expectedCategory =
                        existingMission.MissionCompleteStatus ==
                        MissionCompleteStatus.CompleteRewardAcquired
                            ? 0
                            : dailyMission.Unk1;
                    if (existingMission.IsAppear != expectedCategory)
                    {
                        existingMission.IsAppear = expectedCategory;
                        changed = true;
                    }

                    if (existingMission.MissionParamTarget != expectedTarget)
                    {
                        existingMission.MissionParamTarget = expectedTarget;
                        changed = true;
                    }

                    continue;
                }

                userMission.Items.Add(new YwpUserMission
                {
                    SeqNo = expectedSeqNo,
                    MissionID = dailyMission.MissionID,
                    IsAppear = dailyMission.Unk1,
                    MissionParamTarget = expectedTarget,
                    MissionParamProgress = 0,
                    MissionCompleteStatus =
                        MissionCompleteStatus.NotComplete,
                    NewStatus = MissionNewStatus.ShowNewTag,
                });
                changed = true;
            }

            // Old and current default saves only contain the first Rank-E
            // challenge. Seed the first mission of every rank-test series so
            // the complete Sewer A-F chain can progress normally. If a save
            // already owns any mission from a series, leave its progression
            // untouched.
            foreach (var series in _seriesCfg.Where(x =>
                         x.SeriesID >= 30 && x.SeriesID <= 35))
            {
                if (series.Missions.Count == 0 ||
                    userMission.Items.Any(userEntry =>
                        series.Missions.Any(configEntry =>
                            configEntry.MissionID == userEntry.MissionID)))
                {
                    continue;
                }

                var firstMission = series.Missions[0];
                if (!RankChallenges.TryGetValue(
                        firstMission.MissionID,
                        out var rankChallenge))
                {
                    continue;
                }

                userMission.Items.Add(new YwpUserMission
                {
                    SeqNo = int.Parse("1" + firstMission.MissionID),
                    MissionID = firstMission.MissionID,
                    IsAppear = 1,
                    MissionParamTarget = (int)rankChallenge.Rank,
                    MissionParamProgress = 0,
                    MissionCompleteStatus =
                        MissionCompleteStatus.NotComplete,
                    NewStatus = MissionNewStatus.ShowNewTag,
                });
                changed = true;
            }

            // Existing players may already have claimed challenge 8
            // (McKraken) before the later bosses were added. In that case the
            // old server had no next mission to unlock, so resume each tribe
            // series at challenge 9 without resetting previous progress.
            for (int tribe = 1; tribe <= 8; tribe++)
            {
                int firstExtendedMissionId =
                    ExtendedTribeMissionData.GetFirstMissionId(tribe);
                if (userMission.Items.Any(mission =>
                        mission.MissionID >= firstExtendedMissionId &&
                        mission.MissionID < firstExtendedMissionId + 8))
                {
                    continue;
                }

                int mcKrakenMissionId = 118008 + ((tribe - 1) * 8);
                var mcKrakenMission = userMission.Items.FirstOrDefault(
                    mission => mission.MissionID == mcKrakenMissionId);
                if (mcKrakenMission?.MissionCompleteStatus !=
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    continue;
                }

                userMission.Items.Add(new YwpUserMission
                {
                    SeqNo = int.Parse("1" + firstExtendedMissionId),
                    MissionID = firstExtendedMissionId,
                    IsAppear = 1,
                    MissionParamTarget = tribe,
                    MissionParamProgress = 0,
                    MissionCompleteStatus =
                        MissionCompleteStatus.NotComplete,
                    NewStatus = MissionNewStatus.ShowNewTag,
                });
                changed = true;
            }

            // Players who claimed the old final 500,000-point mission before
            // this extension had no next mission to unlock. Resume the series
            // at 520,000 and preserve their already recorded Score Attack
            // progress so they do not have to start over.
            if (!userMission.Items.Any(mission =>
                    mission.MissionID >=
                        ExtendedTribeMissionData
                            .FirstExtendedScoreAttackMissionId &&
                    mission.MissionID <=
                        ExtendedTribeMissionData
                            .LastExtendedScoreAttackMissionId))
            {
                var previousScoreMission = userMission.Items.FirstOrDefault(
                    mission => mission.MissionID == 100045);
                if (previousScoreMission?.MissionCompleteStatus ==
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    int missionId = ExtendedTribeMissionData
                        .FirstExtendedScoreAttackMissionId;
                    int target = ExtendedTribeMissionData
                        .GetScoreAttackTarget(missionId);
                    int progress = previousScoreMission.MissionParamProgress;

                    userMission.Items.Add(new YwpUserMission
                    {
                        SeqNo = int.Parse("1" + missionId),
                        MissionID = missionId,
                        IsAppear = 1,
                        MissionParamTarget = target,
                        MissionParamProgress = progress,
                        MissionCompleteStatus = progress >= target
                            ? MissionCompleteStatus.CompletePendingReward
                            : MissionCompleteStatus.NotComplete,
                        NewStatus = MissionNewStatus.ShowNewTag,
                    });
                    changed = true;
                }
            }

            // Players who had already claimed the former final Medallium
            // mission (260 Yo-kai) could not unlock the newly added 270-step
            // because it did not exist at claim time. Resume their chain at
            // 270 and seed it from the actual collection so old saves do not
            // lose progress. Only this first missing step is inserted; the
            // standard claim flow reveals every following step one at a time.
            if (!userMission.Items.Any(mission =>
                    mission.MissionID >=
                        ExtendedTribeMissionData
                            .FirstExtendedMedalliumMissionId &&
                    mission.MissionID <=
                        ExtendedTribeMissionData
                            .LastExtendedMedalliumMissionId))
            {
                var previousMedalliumMission = userMission.Items
                    .FirstOrDefault(mission => mission.MissionID == 107040);
                if (previousMedalliumMission?.MissionCompleteStatus ==
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    int missionId = ExtendedTribeMissionData
                        .FirstExtendedMedalliumMissionId;
                    int target = ExtendedTribeMissionData
                        .GetMedalliumTarget(missionId);
                    int progress = previousMedalliumMission
                        .MissionParamProgress;

                    string rawYoukai =
                        await UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(
                                gdkey,
                                "ywp_user_youkai")
                        ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(rawYoukai))
                    {
                        var collectedYoukai =
                            new TableParser<YwpUserYoukai>(rawYoukai);
                        progress = Math.Max(
                            progress,
                            collectedYoukai.Items.Count);
                    }

                    userMission.Items.Add(new YwpUserMission
                    {
                        SeqNo = int.Parse("1" + missionId),
                        MissionID = missionId,
                        IsAppear = 1,
                        MissionParamTarget = target,
                        MissionParamProgress = progress,
                        MissionCompleteStatus = progress >= target
                            ? MissionCompleteStatus.CompletePendingReward
                            : MissionCompleteStatus.NotComplete,
                        NewStatus = MissionNewStatus.ShowNewTag,
                    });
                    changed = true;
                }
            }

            // A few saves were produced while mission-series repair was being
            // developed and can contain two different active rows from the
            // same series (for example Brave Challenge 9 twice on screen, or
            // challenges 9 and 10 together). A series must expose exactly one
            // current step. Keep a claimable step first; otherwise keep the
            // earliest legitimate step and let the normal reward flow unlock
            // the following one.
            changed |= RemoveParallelActiveSeriesMissions(userMission);

            // The custom event objectives are exposed together in the Event
            // tab. This is idempotent and also seeds existing saves.
            changed |= BetrayalMissionData.EnsureUserMissions(
                userMission);
            changed |= InfiniteInfernoMissionData.EnsureUserMissions(
                userMission);
            changed |= DivineParadiseMissionData.EnsureUserMissions(
                userMission);
            changed |= OldMansionMissionData.EnsureUserMissions(
                userMission);
            changed |= ManorUsapyonMissionData.EnsureUserMissions(userMission);
            changed |= MuseumMissionData.EnsureUserMissions(userMission);
            // Applied before menu responses, progress saves and both reward
            // endpoints. Retired Event rows cannot be displayed or claimed.
            changed |= RemoveRetiredEventMissions(userMission);
            changed |= TerrorMissionData.EnsureUserMissions(userMission);
            changed |= await TerrorMissionData.RefreshAsync(gdkey, userMission);

            if (!changed)
            {
                return;
            }

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey,
                DailyMissionDateTable,
                today);
            await SaveUserMission(gdkey, userMission);
        }

        private static bool RemoveDuplicateMissionRows(
            TableParser<YwpUserMission> userMission)
        {
            bool changed = RemoveDuplicateMissionRowsByKey(
                userMission,
                mission => mission.SeqNo);
            changed |= RemoveDuplicateMissionRowsByKey(
                userMission,
                mission => mission.MissionID);
            return changed;
        }

        private static bool RemoveObsoleteMimikinMissions(
            TableParser<YwpUserMission> userMission)
        {
            int removed = userMission.Items.RemoveAll(mission =>
                ObsoleteMimikinMissionIds.Contains(mission.MissionID));
            return removed > 0;
        }

        private static bool RemoveParallelActiveSeriesMissions(
            TableParser<YwpUserMission> userMission)
        {
            bool changed = false;

            foreach (var series in _seriesCfg)
            {
                var indexByMissionId = series.Missions
                    .Select((mission, index) => new
                    {
                        mission.MissionID,
                        Index = index,
                    })
                    .ToDictionary(item => item.MissionID, item => item.Index);

                var activeRows = userMission.Items
                    .Where(mission =>
                        mission.MissionCompleteStatus !=
                            MissionCompleteStatus.CompleteRewardAcquired &&
                        indexByMissionId.ContainsKey(mission.MissionID))
                    .ToList();

                if (activeRows.Count == 1)
                {
                    if (activeRows[0].IsAppear == 0)
                    {
                        activeRows[0].IsAppear = 1;
                        changed = true;
                    }

                    continue;
                }

                if (activeRows.Count == 0)
                {
                    continue;
                }

                var rowToKeep = activeRows
                    .OrderByDescending(mission =>
                        mission.MissionCompleteStatus ==
                            MissionCompleteStatus.CompletePendingReward)
                    .ThenBy(mission =>
                        indexByMissionId[mission.MissionID])
                    .ThenByDescending(mission =>
                        mission.MissionParamProgress)
                    .First();

                if (rowToKeep.IsAppear == 0)
                {
                    rowToKeep.IsAppear = 1;
                    changed = true;
                }

                foreach (var extraRow in activeRows)
                {
                    if (ReferenceEquals(extraRow, rowToKeep))
                    {
                        continue;
                    }

                    userMission.Items.Remove(extraRow);
                    changed = true;
                }
            }

            return changed;
        }

        private static bool RemoveDuplicateMissionRowsByKey(
            TableParser<YwpUserMission> userMission,
            Func<YwpUserMission, int> keySelector)
        {
            var firstIndexByKey = new Dictionary<int, int>();
            bool changed = false;

            for (int index = 0; index < userMission.Items.Count; index++)
            {
                var candidate = userMission.Items[index];
                int candidateKey = keySelector(candidate);
                if (!firstIndexByKey.TryGetValue(
                        candidateKey,
                        out int existingIndex))
                {
                    firstIndexByKey[candidateKey] = index;
                    continue;
                }

                var existing = userMission.Items[existingIndex];
                if (GetMissionStatePriority(candidate) >
                        GetMissionStatePriority(existing) ||
                    (candidate.MissionCompleteStatus ==
                         existing.MissionCompleteStatus &&
                     candidate.MissionParamProgress >
                         existing.MissionParamProgress))
                {
                    userMission.Items[existingIndex] = candidate;
                }

                userMission.Items.RemoveAt(index);
                index--;
                changed = true;
            }

            return changed;
        }

        private static int GetMissionStatePriority(YwpUserMission mission) =>
            mission.MissionCompleteStatus switch
            {
                MissionCompleteStatus.CompleteRewardAcquired => 3,
                MissionCompleteStatus.CompletePendingReward => 2,
                _ => 1,
            };

        public static async Task TryUnlockNextMission(int missionId, TableParser<YwpUserMission> userMission, TableParser<YwpUserYoukai> userYokai, string? gdkey = null)
        {
            if (GlobalGlobuleCatalog.IsMission(missionId))
            {
                if (gdkey != null) await GlobalGlobuleProgress.RefreshAsync(gdkey, userMission);
                return;
            }
            var currentMissionIdx = userMission.Items.FindIndex(x => x.MissionID == missionId);
            if (currentMissionIdx < 0)
            {
                return;
            }

            var currentMission = userMission.Items[currentMissionIdx];
            int currentMissionCategory = currentMission.IsAppear is >= 1 and <= 3
                ? currentMission.IsAppear
                : 1;
            //Append it at end and make it disappear
            currentMission.IsAppear = 0;
            userMission.Items.Remove(currentMission);
            userMission.Items.Add(currentMission);
            if (TerrorMissionData.IsMission(missionId))
            {
                TerrorMissionData.UnlockNextMission(missionId, userMission);
                if (gdkey != null) await TerrorMissionData.RefreshAsync(gdkey, userMission, userYokai);
                TerrorMissionData.RefreshCompleted(userMission);
                return;
            }
            if (ManorUsapyonMissionData.IsMission(missionId))
            {
                ManorUsapyonMissionData.EnsureUserMissions(userMission);
                ManorUsapyonMissionData.RefreshOwnedProgress(userMission, userYokai);
                return;
            }
            var idxResult = GetMissionCfgIdx(missionId);
            SeriesCfgItem seriesCfgItem = idxResult.Item1;
            int missionCfgIdx = idxResult.Item2;
            // Daily missions are not part of a permanent mission series.
            // They disappear after claiming and are recreated the next day.
            if (seriesCfgItem == null || missionCfgIdx < 0)
            {
                return;
            }

            //Try unlock next mission in series
            int nextMissionCfgIdx = missionCfgIdx + 1;
            if (seriesCfgItem.Missions.Count > nextMissionCfgIdx)
            {
                var nextMissionCfgItem = seriesCfgItem.Missions[nextMissionCfgIdx];
                int nextSequenceNumber = int.Parse(
                    currentMissionCategory +
                    nextMissionCfgItem.MissionID.ToString());

                // A repeated or overlapping reward request must never append
                // another copy of an already existing normal mission.
                if (userMission.Items.Any(mission =>
                        mission.SeqNo == nextSequenceNumber))
                {
                    return;
                }

                var newProgress = currentMission.MissionParamProgress;
                var newTarget = nextMissionCfgItem.Params[0];
                if (NotCarryOver.Contains(nextMissionCfgItem.MissionType)) newProgress = 0;
                if (OldMansionMissionData.IsSewerMission(
                        nextMissionCfgItem.MissionID))
                {
                    newTarget = 1;
                    // Befriending the previous Yo-kai must not complete the next objective.
                    newProgress = userYokai.Items.Any(y => y.YoukaiId == nextMissionCfgItem.Params[0]) ? 1 : 0;
                }
                if (TryGetTribeChallenge(nextMissionCfgItem.MissionID, out _, out int tribe))
                {
                    newTarget = tribe;
                }
                else if (RankChallenges.TryGetValue(nextMissionCfgItem.MissionID, out var rankChallenge))
                {
                    newTarget = (int)rankChallenge.Rank;
                }
                if(nextMissionCfgItem.MissionType == MissionType.GetSpecificYokaiToLevel)
                {
                    int yokaiId = nextMissionCfgItem.Params[0];

                    var myYokai = userYokai.Items.FirstOrDefault(x => x.YoukaiId == yokaiId);

                    if(myYokai != null)
                    {
                        newProgress = myYokai.Level;
                    }

                    newTarget = nextMissionCfgItem.Params[1];
                }
                var newMission = new YwpUserMission()
                {
                    MissionID = nextMissionCfgItem.MissionID,
                    SeqNo = nextSequenceNumber,
                    MissionCompleteStatus = MissionCompleteStatus.NotComplete,
                    IsAppear = currentMissionCategory,
                    MissionParamTarget = newTarget,
                    MissionParamProgress = newProgress,
                    NewStatus = MissionNewStatus.ShowNewPopup,
                };
                if (newProgress >= newMission.MissionParamTarget) newMission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
                userMission.Items.Insert(currentMissionIdx,newMission);
            }
        }
        private static (SeriesCfgItem, int) GetMissionCfgIdx(int missionId)
        {
            if (_missionCfgById.TryGetValue(
                    missionId,
                    out var missionConfig))
            {
                return (missionConfig.Series, missionConfig.Index);
            }

            return (null, -1);
        }

        private static bool TryGetTribeChallenge(int missionId, out int stageId, out int tribe)
        {
            if (ExtendedTribeMissionData.TryGetChallenge(
                    missionId,
                    out stageId,
                    out tribe))
            {
                return true;
            }

            const int firstMissionId = 118001;
            const int lastMissionId = 118064;
            if (missionId < firstMissionId || missionId > lastMissionId)
            {
                stageId = 0;
                tribe = 0;
                return false;
            }

            int offset = missionId - firstMissionId;
            tribe = offset / TribeChallengeBossStages.Length + 1;
            stageId = TribeChallengeBossStages[offset % TribeChallengeBossStages.Length];
            return true;
        }

        public static async Task<TableParser<YwpUserMission>> UpdateBattleChallenges(
            string gdkey,
            int stageId,
            IReadOnlyCollection<long> usedYoukaiIds,
            TableParser<YwpUserMission> paramUserMission = null,
            bool manualSave = false)
        {
            var userMission = paramUserMission ?? await GetUserMission(gdkey);
            if (usedYoukaiIds.Count != 5)
            {
                return userMission;
            }

            var mstYoukai = new TableParser<YwpMstYoukai>(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"]);
            var usedYoukai = usedYoukaiIds
                .Select(id => mstYoukai.Items.FirstOrDefault(x => x.YoukaiId == id))
                .ToList();

            // Every submitted team member must exist in master data. An incomplete
            // or malformed battle result must not complete a team challenge.
            if (usedYoukai.Any(x => x == null))
            {
                return userMission;
            }

            var mstMission = GetMstMission();
            foreach (var mission in userMission.Items)
            {
                if (mission.IsAppear != 1 ||
                    mission.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired)
                {
                    continue;
                }

                var mstEntry = mstMission.Items.FirstOrDefault(x => x.MissionID == mission.MissionID);
                if (mstEntry?.MissionType == MissionType.DefeatBossWithTribe &&
                    TryGetTribeChallenge(mission.MissionID, out int bossStageId, out int tribe))
                {
                    // Repair saves that received target 0 from the old mission config.
                    mission.MissionParamTarget = tribe;
                    if (stageId == bossStageId && usedYoukai.All(x => x!.YoukaiKind == tribe))
                    {
                        mission.MissionParamProgress = tribe;
                        mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
                    }
                }
                else if (mstEntry?.MissionType == MissionType.ClearStageWithRank &&
                         RankChallenges.TryGetValue(mission.MissionID, out var rankChallenge))
                {
                    mission.MissionParamTarget = (int)rankChallenge.Rank;
                    if (stageId == rankChallenge.StageId &&
                        usedYoukai.Count > 0 &&
                        usedYoukai.All(x => x!.YoukaiRarity == rankChallenge.Rank))
                    {
                        mission.MissionParamProgress = (int)rankChallenge.Rank;
                        mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
                    }
                }
            }

            if (!manualSave)
            {
                await SaveUserMission(gdkey, userMission);
            }
            return userMission;
        }

        public static async Task<TableParser<YwpUserMission>> RefreshMapStarMissions(
            string gdkey,
            TableParser<YwpUserStage> userStage,
            TableParser<YwpUserMission> paramUserMission = null,
            bool manualSave = false)
        {
            var userMission = paramUserMission ?? await GetUserMission(gdkey);

            foreach (var mission in userMission.Items)
            {
                if (!MapStarRequirements.TryGetValue(
                        mission.MissionID,
                        out var requirement))
                {
                    continue;
                }

                // Stage IDs are mapId * 1000 + the stage sequence number.
                int stars = userStage.Items
                    .Where(stage => stage.StageId / 1000 == requirement.MapId)
                    .Sum(stage => stage.Star1 + stage.Star2 + stage.Star3);

                // Repair old saves where Chymera's target came from the former
                // placeholder value (0), then derive progress from saved stars.
                mission.MissionParamTarget = requirement.Target;
                if (mission.MissionCompleteStatus ==
                    MissionCompleteStatus.CompleteRewardAcquired)
                {
                    continue;
                }

                mission.MissionParamProgress = Math.Min(stars, requirement.Target);
                if (stars >= requirement.Target)
                {
                    mission.MissionCompleteStatus =
                        MissionCompleteStatus.CompletePendingReward;
                }
            }

            if (!manualSave)
            {
                await SaveUserMission(gdkey, userMission);
            }

            return userMission;
        }

        private static void BasicProgressCheck(YwpUserMission mission, int progressToUpdate)
        {
            mission.MissionParamProgress += progressToUpdate;
            if (mission.MissionParamProgress >= mission.MissionParamTarget)
            {
                mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
            }
        }

        private static void BasicParamCheck(YwpUserMission mission, int progressToUpdate, int param)
        {
            if (param == progressToUpdate)
            {
                mission.MissionParamProgress = 1;
                mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
            }
        }
        public static async Task<TableParser<YwpUserMission>> UpdateProgress(string gdkey, MissionType missionType, int progressToUpdate, 
            TableParser<YwpUserMission> paramUserMission = null, bool manualSave = false, int progressToUpdate2 = -1, bool replaceValue = false)
        {
            TableParser<YwpUserMission> userMission;
            if (paramUserMission == null)
            {
                userMission = await GetUserMission(gdkey);
                // Only the first update in a chained operation needs to check
                // the daily rollover. Rechecking it for every battle statistic
                // caused several unnecessary remote reads per game end.
                await EnsureDailyMissionsAsync(gdkey, userMission);
            }
            else userMission = paramUserMission;

            if (missionType == MissionType.GetSpecificYokaiToLevel)
            {
                ManorUsapyonMissionData.UpdateLevelProgress(userMission, progressToUpdate, progressToUpdate2);
                TerrorMissionData.UpdateOwnedProgress(userMission, progressToUpdate, progressToUpdate2);
            }
            if (missionType == MissionType.BefriendSpecificYokai)
                TerrorMissionData.UpdateOwnedProgress(userMission, progressToUpdate, befriended: true);


            //Get latest mission for type
            foreach(var mission in userMission.Items)
            {
                // Custom objectives own their progress; generic counters must not
                // bypass their team, stage or chain requirements.
                if (ScrambleMissionCatalog.IsMission(mission.MissionID) || GlobalGlobuleCatalog.IsMission(mission.MissionID) || TerrorMissionData.IsMission(mission.MissionID) || ManorUsapyonMissionData.IsMission(mission.MissionID) ||
                    MuseumMissionData.IsMission(mission.MissionID) ||
                    mission.MissionID == BetrayalMissionData.MissionId ||
                    InfiniteInfernoMissionData.IsMission(
                        mission.MissionID) ||
                    DivineParadiseMissionData.IsMission(
                        mission.MissionID) ||
                    OldMansionMissionData.IsServerManagedMission(
                        mission.MissionID))
                {
                    continue;
                }

                var mstEntry = FindMstMission(mission.MissionID);
                if (mstEntry == null) continue;
                // IsAppear is also the mission category used by the client:
                // 1 = Normal, 2 = Daily, 3 = Event. Progress must therefore
                // be applied to every visible category, not only Normal.
                bool isVisibleMissionCategory =
                    mission.IsAppear >= 1 && mission.IsAppear <= 3;
                if (mstEntry.MissionType != missionType ||
                    !isVisibleMissionCategory ||
                    mission.MissionCompleteStatus ==
                        MissionCompleteStatus.CompleteRewardAcquired)
                {
                    continue;
                }

                MissionCfgItem missionCfgItem = null;
                if (!BasicProgress.Contains(missionType))
                {
                    var cfgIdx = GetMissionCfgIdx(mission.MissionID);
                    missionCfgItem = cfgIdx.Item1 != null &&
                                     cfgIdx.Item2 >= 0
                        ? cfgIdx.Item1.Missions[cfgIdx.Item2]
                        : null;
                }

                Console.WriteLine(
                    $"[*] Checking mission for user ${gdkey}: " +
                    $"\"{missionCfgItem?.MissionName ?? mstEntry.MissionName}\".");
                if(BasicProgress.Contains(missionType))
                {
                    if (replaceValue)
                    {
                        mission.MissionParamProgress = Math.Max(
                            mission.MissionParamProgress,
                            progressToUpdate);
                        if (mission.MissionParamProgress >=
                            mission.MissionParamTarget)
                        {
                            mission.MissionCompleteStatus =
                                MissionCompleteStatus.CompletePendingReward;
                        }
                    }
                    else
                    {
                        BasicProgressCheck(mission, progressToUpdate);
                    }
                }
                else if(BasicParam.Contains(missionType) &&
                        missionCfgItem != null)
                {
                    BasicParamCheck(mission, progressToUpdate, missionCfgItem.Params[0]);
                }
                else if(missionType == MissionType.GetSpecificYokaiToLevel &&
                        missionCfgItem != null)
                {
                    //progressToUpdate is yokai ID
                    //progressToUpdate2 is yokai now level
                    if(progressToUpdate == missionCfgItem.Params[0])
                    {
                        mission.MissionParamProgress = progressToUpdate2;
                        if(mission.MissionParamProgress >= mission.MissionParamTarget)
                        {
                            mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
                        }
                    }
                }
                else if(missionType == MissionType.CompleteStageInSeconds &&
                        missionCfgItem != null)
                {
                    var playerStageId = progressToUpdate;
                    var playerTime = progressToUpdate2;
                    var paramStageId = missionCfgItem.Params[0];
                    var paramTime = missionCfgItem.Params[1];

                    mission.MissionParamProgress = playerTime;

                    if (playerStageId == paramStageId && playerTime <= paramTime)
                    {
                        mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
                    }
                }
                else if(missionType == MissionType.MinimumComboInStage &&
                        missionCfgItem != null)
                {
                    var playerStageId = progressToUpdate;
                    var playerCombo = progressToUpdate2;
                    var targetCombo = missionCfgItem.Params[0];
                    var targetStageId = missionCfgItem.Params.Length > 1
                        ? missionCfgItem.Params[1]
                        : -1;

                    if (playerStageId == targetStageId)
                    {
                        mission.MissionParamProgress = Math.Max(
                            mission.MissionParamProgress,
                            playerCombo);

                        if (mission.MissionParamProgress >= targetCombo)
                        {
                            mission.MissionCompleteStatus =
                                MissionCompleteStatus.CompletePendingReward;
                        }
                    }
                }
            }
            if (!manualSave)
                await SaveUserMission(gdkey, userMission);
            return userMission;
            
        }
    }
}
