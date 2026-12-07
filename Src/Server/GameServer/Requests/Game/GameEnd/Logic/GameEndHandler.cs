using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Collections.Generic;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Text;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Requests.GameEnd.Logic
{
    public static class GameEndHandler
    {
        private const string YoppleHqProgressTable = "server_yopple_hq_unlock_progress";
        private const int YoppleStage347 = 1015012;
        private const int YoppleStage355 = 1015020;
        private const int YoppleStage358 = 1015023;
        private const int YoppleHiddenStage33 = 1015029;
        private const int YoppleHiddenStage34 = 1015030;
        private const int CharmingYoukaiKind = 4;
        private const int BreezyHillsStage135 = (int)MuseumMapData.UnlockStageId;
        private const int DianyanHiddenStage = (int)MuseumMapData.RemovedDianyanStageId;
        private const string EvolutionPromptProgressTable =
            "server_evolution_prompt_progress";
        private const int EvolutionPromptBattleInterval = 10;

        // Secret stages added to the original maps change the order used by
        // MasterStageData.GetUnlockedSecretStage. Keep the routes explicit so
        // an unrelated clear can never unlock one of the custom Nyan stages.
        private static readonly IReadOnlyDictionary<long, long[]> ExplicitSecretStageRoutes =
            new Dictionary<long, long[]>
            {
                [1001009] = new long[] { 1001016 },
                [1001013] = new long[] { 1001017 },
                [1002008] = new long[] { 1002022 },
                [1002017] = new long[] { 1002021 },
                [1003009] = new long[] { 1003028 },
                [1003016] = new long[] { 1003026 },
                [1003020] = new long[] { 1003027 },
                [1004002] = new long[] { 1004026 },
                [1004016] = new long[] { 1004028 },
                [1004021] = new long[] { 1004027 },
                // Breezy Hills official hidden routes. Displayed Stage 130 is
                // internal 1006020 and is the only origin of Casanono.
                [1006001] = new long[] { 1006026 },
                [1006008] = new long[] { 1006027 },
                [1006013] = new long[] { 1006028 },
                [1006020] = new long[] { 1006029 },
                [1009005] = new long[] { 1009024 },
                [1016010] = new long[] { 1016029 },
                [1016023] = new long[] { 1016030 },
                [OldMansionAccess.MonkeynyanUnlockStageId] =
                    new long[] { OldMansionAccess.MonkeynyanSecretStageId },
            };

        private sealed class YoppleHqUnlockProgress
        {
            [JsonProperty("stage347TenSoultimates")]
            public bool Stage347TenSoultimates { get; set; }

            [JsonProperty("stage355HalfHp")]
            public bool Stage355HalfHp { get; set; }

            [JsonProperty("hiddenStage33CharmingOnly")]
            public bool HiddenStage33CharmingOnly { get; set; }

            [JsonProperty("hiddenStage34Within70Seconds")]
            public bool HiddenStage34Within70Seconds { get; set; }

            [JsonIgnore]
            public bool IsComplete =>
                Stage347TenSoultimates &&
                Stage355HalfHp &&
                HiddenStage33CharmingOnly &&
                HiddenStage34Within70Seconds;
        }

        private sealed class EvolutionPromptProgress
        {
            [JsonProperty("battlesSinceLastPrompt")]
            public int BattlesSinceLastPrompt { get; set; }
        }

        private static async Task<bool> AdvanceEvolutionPromptProgress(
            string gdkey)
        {
            var progress =
                await UDM.GetYwpUserAsync<EvolutionPromptProgress>(
                    gdkey,
                    EvolutionPromptProgressTable) ?? new EvolutionPromptProgress();

            progress.BattlesSinceLastPrompt++;
            bool shouldOfferEvolution =
                progress.BattlesSinceLastPrompt >= EvolutionPromptBattleInterval;
            if (shouldOfferEvolution)
            {
                progress.BattlesSinceLastPrompt = 0;
            }

            await UDM.SetYwpUserAsync(
                gdkey,
                EvolutionPromptProgressTable,
                progress);
            return shouldOfferEvolution;
        }

        public static async Task HandleUserYoukai(
            GameEndRequest deserialized,
            GameEndResponse res,
            TableParser<YwpUserYoukai> userYoukaiTable,
            TableParser<YwpUserYoukai> userYoukaiTableDiff,
            string gdkey,
            bool offerEvolution)
        {
            var YoukaiMstTable = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai");
            var YoukaiLevelMstTable = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukaiLevel>("ywp_mst_youkai_level");
            var YoukaiLevelOpenMstTable = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukaiLevelOpen>("ywp_mst_youkai_level_open");

            foreach (UserYoukaiResultListReq i in deserialized!.UserYoukaiResultList!)
            {
                var youkaiIDx = userYoukaiTable.FindIndex([i.YoukaiId.ToString()]);
                var YoukaiMstIndex = MstYoukaiManager.GetYoukaiIndex(YoukaiMstTable, i.YoukaiId);
                if (youkaiIDx < 0 || YoukaiMstIndex < 0)
                {
                    continue;
                }

                UserYoukaiResultListRes item = new(
                    userYoukaiTable.Items[youkaiIDx],
                    YoukaiMstTable.Items[YoukaiMstIndex],
                    offerEvolution);
                await MoneyExpManager.GiveYoukaiExp(item, userYoukaiTable.Items[youkaiIDx], i.YoukaiId, res.UserGameResultData.Exp, YoukaiMstTable.Items[YoukaiMstIndex], gdkey);
                YwpUserYoukai yokai = userYoukaiTable.Items[youkaiIDx];
                userYoukaiTableDiff.AddItem(yokai);

                res.UserYoukaiResultList.Add(item);
            }
        }
        public static void HandleStage(GameEndRequest deserialized, GameEndResponse res, ref int FirstClear, TableParser<YwpUserStage> ywpUserStage, TableParser<YwpUserMap> ywpUserMap
            ,StageData levelData, int continueCount, IReadOnlyCollection<long>? teamAtStart = null)
        {
            List<YwpMstMap> ywpMstMap = JsonConvert.DeserializeObject<List<YwpMstMap>>(
                JsonConvert.DeserializeObject<Dictionary<string, object>>(
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_map"]
                )!["data"].ToString()!
            )!;
           
            var stageIndex = StageManager.GetStageIndex(ywpUserStage, deserialized.StageId);
            // create stage entry if it diden't exist yet
            if (stageIndex == -1)
            {
                FirstClear = 1;
                StageManager.AddStage(ywpUserStage, deserialized.StageId);
                stageIndex = StageManager.GetStageIndex(ywpUserStage, deserialized.StageId);
                if (stageIndex == -1)
                {
                    throw new InvalidOperationException($"Unable to create stage {deserialized.StageId} in ywp_user_stage.");
                }
            }
            // check if it's first clear
            if (ywpUserStage.Items[stageIndex].StageStatus == 0)
            {
                FirstClear = 1;
            }
            // check if it's a new record
            res.UserGameResultData.PrevScore = (int)ywpUserStage.Items[stageIndex].Score;
            if (deserialized.Score > res.UserGameResultData.PrevScore)
            {
                res.UserGameResultData.ScoreUpdateFlg = 1;
            }

            int conditionCount = 1;
            var museumStarIds = MuseumStarConditions.AppliesTo(deserialized.StageId)
                ? MasterStageData.StageItems.First(x => x.StageId == deserialized.StageId).StarCondIDs
                : null;
            // used to differentiate locked levels from one same map
            int secretStageSkipp = 0;
            while (true)
            {

                // Museum stars use the three conditions displayed by the client.
                // Keep the existing calculation for hidden routes and other maps.
                bool museumStar = museumStarIds != null && conditionCount <= 3;
                long tempConditionId = museumStar
                    ? museumStarIds![conditionCount - 1]
                    : (deserialized.StageId * 10L) + conditionCount;
                int tempIndex = MasterStageData.GetStageConditionIndex(tempConditionId);
                if (tempIndex == -1)
                {
                    if (museumStar)
                    {
                        conditionCount++;
                        continue;
                    }
                    break;
                }
                var condition = MasterStageData.ConditionItems[tempIndex];
                var stage = ywpUserStage.Items[stageIndex];
                bool good = museumStar
                    ? MuseumStarConditions.IsMet(condition, deserialized, stage, continueCount, teamAtStart)
                    : ConditionManager.ComputeStageCondition(condition.ConditionType, deserialized, stage,
                        condition.ConditionVal1, condition.ConditionVal2, condition.ConditionVal3, continueCount);
                Console.WriteLine(tempConditionId.ToString() + " | " + good.ToString() + " | " + condition.ConditionType.ToString());

                // 1-3 are generally the condition for stars, 4+ are generally locked levels condition
                if (conditionCount == 1)
                {
                    res.UserGameResultData.StarGetFlg1 = (good ? 1 : 0);
                }
                else if (conditionCount == 2)
                {
                    res.UserGameResultData.StarGetFlg2 = (good ? 1 : 0);
                }
                else if (conditionCount == 3)
                {
                    res.UserGameResultData.StarGetFlg3 = (good ? 1 : 0);
                }
                else if (conditionCount >= 4 && (good ? 1 : 0) == 1)
                {
                    // will store the unlocked stageId
                    long newAddedStage = -1;
                    bool isFinalStageMap = MasterStageData.GetNextStage(deserialized.StageId) == -1;
                    Console.WriteLine(MasterStageData.GetNextStage(deserialized.StageId).ToString());
                    var MapIndex = MstMapManager.GetMapIndex(ywpMstMap, (int)Math.Floor(deserialized.StageId / 1000.0));
                    var currentMasterStage = MasterStageData.StageItems.FirstOrDefault(x => x.StageId == deserialized.StageId);
                    long? explicitStageId = null;
                    if (ExplicitSecretStageRoutes.TryGetValue(deserialized.StageId, out long[]? explicitRoutes) &&
                        secretStageSkipp >= 0 &&
                        secretStageSkipp < explicitRoutes.Length)
                    {
                        explicitStageId = explicitRoutes[secretStageSkipp];
                    }

                    var configuredStage = levelData.LockedStage?.ElementAtOrDefault(secretStageSkipp);
                    long? configuredStageId = explicitStageId ?? configuredStage?.StageId;
                    bool hasConfiguredSecretRoute = configuredStageId.HasValue;
                    bool blocksGenericHiddenStageUnlock =
                        deserialized.StageId == BreezyHillsStage135;

                    // Some routes cannot be inferred from the order of the
                    // master table (McKraken -> Hidden Stage 18, for example).
                    // Breezy Hills' boss no longer unlocks the Dianyan S route.
                    if (!blocksGenericHiddenStageUnlock &&
                        configuredStageId.HasValue &&
                        configuredStageId.Value != DianyanHiddenStage)
                    {
                        int configuredStageIndex = StageManager.GetStageIndex(ywpUserStage, configuredStageId.Value);
                        if (configuredStageIndex == -1)
                        {
                            StageManager.AddStage(ywpUserStage, configuredStageId.Value);
                            newAddedStage = configuredStageId.Value;
                        }
                    }

                    if (isFinalStageMap &&
                        currentMasterStage?.StageType != 2 &&
                        ywpMstMap[MapIndex].ReverseMapId != 0)
                    {
                        var MapIndex2 = MstMapManager.GetMapIndex(ywpMstMap, ywpMstMap[MapIndex].ReverseMapId);
                        if (MapIndex2 != -1)
                        {
                            int newMapIndex = MapManager.GetMapIndex(ywpUserMap, ywpMstMap[MapIndex2].MapId);
                            if (newMapIndex == -1)
                            {
                                MapManager.AddMap(ywpUserMap, ywpMstMap[MapIndex2].MapId);
                            }
                            MapManager.UpdateMap(ywpUserMap, ywpMstMap[MapIndex2].MapId, 1);

                            int newStageIdIndex = StageManager.GetStageIndex(ywpUserStage, (ywpMstMap[MapIndex2].MapId * 1000) + 1);
                            if (newStageIdIndex == -1)
                            {
                                StageManager.AddStage(ywpUserStage, (ywpMstMap[MapIndex2].MapId * 1000) + 1);
                                if (newAddedStage == -1)
                                {
                                    newAddedStage = (ywpMstMap[MapIndex2].MapId * 1000) + 1;
                                }
                            }
                        }
                    }
                    else if (
                        newAddedStage == -1 &&
                        !hasConfiguredSecretRoute &&
                        !blocksGenericHiddenStageUnlock &&
                        !string.IsNullOrEmpty(currentMasterStage?.HideStageRelationCode)
                    )
                    {
                        long newStageId = MasterStageData.GetUnlockedSecretStage(deserialized.StageId, secretStageSkipp);
                        if (newStageId != -1 && newStageId != DianyanHiddenStage)
                        {
                            int newStageIdIndex = StageManager.GetStageIndex(ywpUserStage, newStageId);
                            if (newStageIdIndex == -1)
                            {
                                StageManager.AddStage(ywpUserStage, newStageId);
                                newAddedStage = newStageId;
                            }
                        }
                    }
                    if (newAddedStage != -1)
                    {
                        var secretStageItem = new LockedStageResultList()
                        {
                            StageId = newAddedStage,
                            Title = MasterStageData.ConditionItems[tempIndex].OpenStageIdList,
                            ConditionType = (int)MasterStageData.ConditionItems[tempIndex].ConditionType,
                            Description = MasterStageData.ConditionItems[tempIndex].Description,
                            OriginStageId = 0,
                        };
                        res.LockedStageResultList.Add(secretStageItem);
                    }
                    secretStageSkipp++;
                }
                conditionCount++;
            }
            
            StageManager.EditStage(ywpUserStage, deserialized.StageId, 1, deserialized.Score, res.UserGameResultData.StarGetFlg1, res.UserGameResultData.StarGetFlg2, res.UserGameResultData.StarGetFlg3, ywpUserStage.Items[stageIndex].NumClear + 1);

            if (GlobalGlobuleCatalog.IsStage(deserialized.StageId))
            {
                bool alreadyOpen = ywpUserStage.Items.Any(stage => stage.StageId == GlobalGlobuleCatalog.BossStage);
                GlobalGlobuleEvent.EnsureMap(ywpUserMap, ywpUserStage);
                if (!alreadyOpen && GlobalGlobuleEvent.BossOpen(ywpUserStage))
                    res.LockedStageResultList.Add(new LockedStageResultList
                    {
                        StageId = GlobalGlobuleCatalog.BossStage, ConditionType = 0,
                        Title = "", Description = "", OriginStageId = 0,
                    });
                return;
            }

            if (OrcanosMLairData.IsLairStage(deserialized.StageId))
            {
                bool wasOpen = ywpUserStage.Items.Any(s => s.StageId == OrcanosMLairData.LastStageId && s.StageStatus != 2);
                OrcanosMLairData.EnsureUnlocked(ywpUserMap, ywpUserStage);
                if (!wasOpen && OrcanosMLairData.HasClearedFive(ywpUserStage))
                    res.LockedStageResultList.Add(new LockedStageResultList
                    {
                        StageId = OrcanosMLairData.LastStageId, ConditionType = 0,
                        Title = "", Description = "", OriginStageId = 0
                    });
                return;
            }

            // A continued Zombie Night victory still earns its stars/rewards.
            // Hidden-route evaluation above is independent: one paid continue
            // on 144 opens secret 10, while 145 requires a no-continue victory.
            // Qualified normal unlocks below retain native ConditionType 0,
            // never a hidden-stage condition or yellow secret-route result.
            if (!TerrorEventData.CanUnlockFollowingStage(deserialized.StageId, continueCount))
                return;

            bool mapLocked = false;
            long nextStage = MasterStageData.GetNextStage(deserialized.StageId);
            int[] altUnlock = levelData.AltUnlock;

            void UnlockMap(long mapId)
            {
                int mstIndex = MstMapManager.GetMapIndex(ywpMstMap, mapId);
                if (mstIndex == -1) return;

                int newMapIndex = MapManager.GetMapIndex(ywpUserMap, ywpMstMap[mstIndex].MapId);
                bool requiresDoor = !string.IsNullOrEmpty(
                    ywpMstMap[mstIndex].TextUnlock);

                if (newMapIndex == -1)
                {
                    MapManager.AddMap(ywpUserMap, ywpMstMap[mstIndex].MapId);
                    newMapIndex = MapManager.GetMapIndex(
                        ywpUserMap,
                        ywpMstMap[mstIndex].MapId);
                }

                mapLocked = requiresDoor &&
                    newMapIndex != -1 &&
                    ywpUserMap.Items[newMapIndex].IsUnlocked == 0;

                // A map with an unlock door must stay locked until the player
                // pays or meets its Yo-kai requirement. Its first stage still
                // has to exist because MapUnLockService validates that row.
                if (!requiresDoor)
                {
                    MapManager.UpdateMap(ywpUserMap, ywpMstMap[mstIndex].MapId, 1);
                }

                nextStage = TerrorEventData.IsSceneryOnlyMap(ywpMstMap[mstIndex].MapId)
                    ? -1 : (ywpMstMap[mstIndex].MapId * 1000) + 1;
            }

            // Old Mansion is represented by Blossom Heights' ladder/Next
            // anchor. It must become visible only after Grumples is cleared,
            // never when the normal Blossom Heights boss is defeated.
            if (OldMansionAccess.IsEnabled &&
                deserialized.StageId == OldMansionAccess.UnlockStageId)
            {
                UnlockMap(OldMansionAccess.MapId);
            }

            if (altUnlock == null || altUnlock.SequenceEqual(new int[] { -1 }))
            {
                if (nextStage == -1 && MasterStageData.StageItems.FirstOrDefault(x => x.StageId == deserialized.StageId).StageType != 2) // new map
                {
                    var ogMapIndex = MstMapManager.GetMapIndex(ywpMstMap, (int)Math.Floor(deserialized.StageId / 1000.0));

                    if (ogMapIndex != -1)
                    {
                        var ogMap = ywpMstMap[ogMapIndex];
                        if (ogMap.NextMapId != 0 &&
                            ogMap.NextMapId != OldMansionAccess.MapId)
                        {
                            UnlockMap(ogMap.NextMapId);
                        }

                        // These extra links are used for native Back only.
                        if (ogMap.ExtraMapId != 0 &&
                            ogMap.ExtraMapId != OldMansionAccess.MapId &&
                            ogMap.ExtraMapId != GlobalGlobuleCatalog.MapId &&
                            ogMap.ExtraMapId != MuseumMapData.MapId)
                        {
                            UnlockMap(ogMap.ExtraMapId);

                        }
                    }
                }
                if (nextStage != -1 && StageManager.GetStageIndex(ywpUserStage, nextStage) == -1)
                {
                    StageManager.AddStage(ywpUserStage, nextStage);
                    res.LockedStageResultList.Add(new LockedStageResultList()
                    {
                        StageId = nextStage,
                        Title = "",
                        ConditionType = 0,
                        Description = "",
                        OriginStageId = 0,
                    });
                }

                if (mapLocked && nextStage != -1)
                {
                    int lockedStageIndex = StageManager.GetStageIndex(
                        ywpUserStage,
                        nextStage);
                    if (lockedStageIndex != -1 &&
                        ywpUserStage.Items[lockedStageIndex].NumClear == 0 &&
                        ywpUserStage.Items[lockedStageIndex].Score == 0)
                    {
                        ywpUserStage.Items[lockedStageIndex].StageStatus = 2;
                    }
                }
                if (deserialized.StageId == MuseumMapData.UnlockStageId)
                    MuseumMapData.EnsureUnlocked(ywpUserMap, ywpUserStage);
            }
            else if(altUnlock.SequenceEqual(new int[1] { 0 }))
            {
                return;
            }
            else
            {
                foreach(var stage in altUnlock)
                {
                    if(StageManager.GetStageIndex(ywpUserStage, stage) == -1)
                    {
                        StageManager.AddStage(ywpUserStage, stage);
                        res.LockedStageResultList.Add(new LockedStageResultList()
                        {
                            StageId = stage,
                            Title = "",
                            ConditionType = 0,
                            Description = "",
                            OriginStageId = 0,
                        });
                    }
                }
            }
           
        }

        private static async Task HandleYoppleHqUnlocks(
            GameEndRequest deserialized,
            GameEndResponse res,
            TableParser<YwpUserStage> ywpUserStage)
        {
            if (StageManager.GetStageIndex(ywpUserStage, YoppleStage358) != -1)
            {
                return;
            }

            bool isRelevantStage =
                deserialized.StageId == YoppleStage347 ||
                deserialized.StageId == YoppleStage355 ||
                deserialized.StageId == YoppleHiddenStage33 ||
                deserialized.StageId == YoppleHiddenStage34;

            if (!isRelevantStage)
            {
                return;
            }

            var progress =
                await UDM.GetYwpUserAsync<YoppleHqUnlockProgress>(
                    deserialized.Gdkey!,
                    YoppleHqProgressTable
                ) ?? new YoppleHqUnlockProgress();

            int stageIndex = StageManager.GetStageIndex(ywpUserStage, deserialized.StageId);
            if (stageIndex == -1)
            {
                return;
            }

            var stage = ywpUserStage.Items[stageIndex];
            switch (deserialized.StageId)
            {
                case YoppleStage347:
                    progress.Stage347TenSoultimates |= ConditionManager.ComputeStageCondition(
                        ConditionType.MinSMove,
                        deserialized,
                        stage,
                        10,
                        0,
                        0
                    );
                    break;

                case YoppleStage355:
                    progress.Stage355HalfHp |= ConditionManager.ComputeStageCondition(
                        ConditionType.MinHpRate,
                        deserialized,
                        stage,
                        50,
                        0,
                        0
                    );
                    break;

                case YoppleHiddenStage33:
                    progress.HiddenStage33CharmingOnly |= ConditionManager.ComputeStageCondition(
                        ConditionType.ClearKindOnly,
                        deserialized,
                        stage,
                        CharmingYoukaiKind,
                        0,
                        0
                    );
                    break;

                case YoppleHiddenStage34:
                    progress.HiddenStage34Within70Seconds |=
                        deserialized.ClearTimeSec <= 70;
                    break;
            }

            await UDM.SetYwpUserAsync(
                deserialized.Gdkey!,
                YoppleHqProgressTable,
                progress
            );

            if (!progress.IsComplete)
            {
                return;
            }

            StageManager.AddStage(ywpUserStage, YoppleStage358);
            if (StageManager.GetStageIndex(ywpUserStage, YoppleStage358) == -1)
            {
                return;
            }

            res.LockedStageResultList.Add(new LockedStageResultList()
            {
                StageId = YoppleStage358,
                Title = "",
                ConditionType = 0,
                Description = "",
                OriginStageId = deserialized.StageId,
            });
        }

        public static void HandleTutorial(GameEndRequest deserialized, GameEndResponse res, TutorialList? tutorialList, StageData LevelData, int FirstClear)
        {
            if (LevelData.TutorialEdit != null && LevelData.TutorialEdit.TutorialResp != null)
            {
                foreach (TutorialEntry item in LevelData.TutorialEdit.TutorialResp)
                {
                    if (tutorialList != null && (item.FirstClear == 0 || (item.FirstClear == 1 && FirstClear == 1)))
                    {
                        tutorialList.EditTutorialFlg(item.TutorialType, (int)item.TutorialId, item.TutorialStatus);
                    }
                }
            }
        }
        public static void HandleMenuFunc(GameEndRequest deserialized, GameEndResponse res, StageData LevelData, TableParser<YwpUserMenufunc> menufuncListTable, int FirstClear)
        {
            // Stage 184 briefly used apps 9, 14, 16 and 18 while identifying the
            // Timers & More entry. The client dispatch table maps app 10 to WatchScene.
            // Repair affected saves when the stage is cleared again.
            if (deserialized.StageId == 1009001)
            {
                var watchApp = menufuncListTable.Items.FirstOrDefault(x => x.AppId == 10);
                if (watchApp == null || watchApp.AppFlg == 0)
                {
                    foreach (long wrongAppId in new long[] { 9, 14, 16, 18 })
                    {
                        var wronglyUnlockedApp = menufuncListTable.Items.FirstOrDefault(x => x.AppId == wrongAppId);
                        if (wronglyUnlockedApp != null)
                        {
                            wronglyUnlockedApp.AppFlg = 0;
                        }
                    }
                }
            }

            if (LevelData.Menufunc != null)
            {
                foreach (MenufuncEntry item in LevelData.Menufunc)
                {
                    var localApp = menufuncListTable.Items.FirstOrDefault(x => x.AppId == item.Id);
                    if (localApp == null || localApp.AppFlg == 0)
                    {
                        MenufuncManager.AddApp(menufuncListTable, item.Id, (int)item.Value);
                    }
                }
            }
        }
        public static async Task HandleDrop(GameEndRequest deserialized, GameEndResponse res, TableParser<YwpUserDictionary> dictionaryYoukaiTable, TableParser<YwpUserDictionary> dictionaryDiff, 
            TableParser<YwpUserYoukai> userYoukaiTable, TableParser<YwpUserYoukai> youkaiDiff, TableParser<YwpUserYoukaiSkill> userYoukaiSkillTable, 
            TableParser<YwpUserYoukaiSkill> youkaiSkillDiff, TableParser<YwpUserItem> userItemTable, TableParser.Logic.TableParser playerIconTable, 
            YwpUserData userData, StageData LevelData, int FirstClear, TableParser<YwpUserYoukaiBonusEffect> userBonus,
            double itemDropRateMultiplier, IReadOnlyCollection<long>? globuleTeam = null, bool scrambleBattle = false)
        {
            var MstEnemyParam = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_enemy_param"]!)!["tableData"]);
            var mstYoukai = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai");
            var mstItems = new TableParser<YwpMstItem>(
                DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson(
                    "ywp_mst_item"));
            var lastEnemies = await UDM.GetYwpUserAsync<List<EnemyYoukai>>(deserialized.Gdkey, "last_enemy");
            var groundItemBattle = await UDM.GetYwpUserAsync<GroundItemDropBattle>(deserialized.Gdkey, GroundItemDropBattle.TableName);
            bool plannedGroundItems = groundItemBattle?.Version == 1 &&
                groundItemBattle.StageId == deserialized.StageId && groundItemBattle.RequestId == deserialized.RequestID;
            var modelZeroYoukaiIds = new HashSet<long>();
            var mericanYoukaiIds = new HashSet<long>();
            int currentMapId = deserialized.StageId / 1000;
            int stageInfoIndex = MasterStageData.StageItems.FindIndex(x =>
                x.StageId == deserialized.StageId);

            if (itemDropRateMultiplier > 1d && currentMapId >= 1009 && currentMapId <= 1013)
            {
                var groupRoot = JObject.Parse(
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_group"]);
                if (groupRoot["data"] is JArray groupRows)
                {
                    foreach (var row in groupRows)
                    {
                        int groupId = row.Value<int>("youkaiGroupId");
                        if (groupId == 1)
                            modelZeroYoukaiIds.Add(row.Value<long>("youkaiId"));
                        else if (groupId == 2)
                            mericanYoukaiIds.Add(row.Value<long>("youkaiId"));
                    }
                }
            }

            var awardedItemEnemies = new HashSet<long>();
            int awardedItemDropCount = 0;
            var dropEnemies = plannedGroundItems
                ? deserialized.EnemyYoukaiResultList!.OrderBy(enemy => enemy.DeadEndOrder)
                : deserialized.EnemyYoukaiResultList!.AsEnumerable();
            int mapChip = stageInfoIndex < 0 ? 0 : ItemDropManager.MapChipItem(
                deserialized.StageId, MasterStageData.StageItems[stageInfoIndex].BossFlag);
            var chipEnemy = mapChip == 0 ? null : lastEnemies?.FirstOrDefault(enemy => enemy.DropItemID == mapChip);
            // Preserve the two-item limit and reserve one slot for the announced chip.
            int ordinaryDropLimit = chipEnemy != null && dropEnemies.Any(enemy => enemy.EnemyId == chipEnemy.EnemyID) ? 1 : 2;
            var resolvedGroundEnemies = new HashSet<long>();
            async Task AwardBefriend(long id)
            {
                if (id == 0 || res.UserGameResultData.RewardYoukaiId != 0) return;
                var popup = new YokaiWonPopup(id, userYoukaiTable, userYoukaiSkillTable);
                if (popup.GetTypes == YokaiGetType.MaxLevel)
                {
                    var rarity = mstYoukai.Items.FirstOrDefault(member => member.YoukaiId == id)?.YoukaiRarity ?? RarityType.RarityNone;
                    popup.ExchgYmoney = YokaiWonPopup.GetMaxSoultimateExchangeYMoney(rarity);
                    if (scrambleBattle)
                        popup.ExchgYmoney = ScrambleYMoney.Boost(popup.ExchgYmoney);
                    userData.YMoney += popup.ExchgYmoney;
                }
                res.YoukaiPopupResult = popup;
                DictionaryManager.EditDictionary(ref dictionaryYoukaiTable, id, true, true);
                DictionaryManager.EditDictionary(ref dictionaryDiff, id, true, true);
                res.UserGameResultData.RewardYoukaiId = id;
                await YoukaiManager.AddYoukai(userYoukaiTable, id, userYoukaiSkillTable, userBonus, deserialized.Gdkey);
            }
            foreach (EnemyYoukaiResultList i in dropEnemies)
            {
                var MstEnemyParamIndex = MstEnemyParam.FindIndex([i.EnemyId.ToString()]);
                if (MstEnemyParamIndex == -1)
                {
                    // Multi-part bosses can report a phase/part identifier that was not
                    // present in the initial enemy list. It must not cancel the stage clear.
                    Console.WriteLine($"Ignoring unknown gameEnd enemy id {i.EnemyId} on stage {deserialized.StageId}.");
                    continue;
                }
                var lastEnemy = lastEnemies?.FirstOrDefault(x => x.EnemyID == i.EnemyId);
                if (lastEnemy == null)
                {
                    Console.WriteLine($"Ignoring unexpected gameEnd enemy id {i.EnemyId} on stage {deserialized.StageId}.");
                    continue;
                }
                long YoukaiId = long.Parse(MstEnemyParam.Table[MstEnemyParamIndex][1]);
                if (plannedGroundItems && !resolvedGroundEnemies.Add(i.EnemyId)) continue;

                bool preparedGroundItem = GroundItemDropManager.TryResolve(groundItemBattle,
                    deserialized.StageId, deserialized.RequestID ?? string.Empty, lastEnemy,
                    i.DropItemCheckKey, deserialized.UserYoukaiResultList ?? []);

                // The base item roll was made securely by GameStart. If it
                // missed, an item-drop Soultimate supplies only the additional
                // probability needed to reach the boosted rate.
                bool storedDropIsFood = RegularItemDropManager.IsFoodItem(
                    mstItems,
                    lastEnemy.DropItemID);
                int storedFoodItemId = storedDropIsFood
                    ? lastEnemy.DropItemID
                    : 0;

                // A stored ordinary food reward must not prevent an item-drop
                // Soultimate from recovering a missed special/material roll.
                if (!preparedGroundItem && (lastEnemy.DropItemID == 0 || storedDropIsFood) &&
                    itemDropRateMultiplier > 1d)
                {
                    if (storedDropIsFood)
                    {
                        lastEnemy.DropItemID = 0;
                        lastEnemy.DropItemCount = 0;
                        lastEnemy.DropItemType = 0;
                    }

                    var matchingDrops = (LevelData.ItemDrops ?? new List<StageItemDropEntry>())
                        .Where(drop =>
                        {
                            bool matchesEnemy = drop.EnemyId == 0 ||
                                drop.EnemyId == lastEnemy.EnemyID;
                            bool matchesYoukai = drop.YoukaiId == 0 ||
                                drop.YoukaiId == YoukaiId;
                            return matchesEnemy && matchesYoukai &&
                                drop.ItemId > 0 && drop.ItemCount > 0 &&
                                drop.RatePercent > 0d;
                        })
                        .ToList();

                    foreach (var drop in matchingDrops.Where(x => x.DropPoolId == 0))
                    {
                        if (!ItemDropManager.TryWinBoostedMissedRoll(
                                drop.RatePercent, itemDropRateMultiplier))
                        {
                            continue;
                        }

                        lastEnemy.DropItemID = drop.ItemId;
                        lastEnemy.DropItemCount = drop.ItemCount;
                        lastEnemy.DropItemType = drop.ItemType;
                        break;
                    }

                    if (lastEnemy.DropItemID == 0)
                    {
                        foreach (var pool in matchingDrops
                            .Where(x => x.DropPoolId > 0)
                            .GroupBy(x => x.DropPoolId)
                            .OrderBy(x => x.Key))
                        {
                            if (!ItemDropManager.TryWinBoostedMissedRoll(
                                    pool.First().RatePercent,
                                    itemDropRateMultiplier))
                            {
                                continue;
                            }

                            var weightedDrops = pool
                                .Where(x => x.DropWeight > 0d)
                                .ToList();
                            double totalWeight = weightedDrops.Sum(x => x.DropWeight);
                            if (totalWeight <= 0d)
                                continue;

                            double selection = Random.Shared.NextDouble() * totalWeight;
                            var selectedDrop = weightedDrops[^1];
                            foreach (var candidate in weightedDrops)
                            {
                                selection -= candidate.DropWeight;
                                if (selection < 0d)
                                {
                                    selectedDrop = candidate;
                                    break;
                                }
                            }

                            lastEnemy.DropItemID = selectedDrop.ItemId;
                            lastEnemy.DropItemCount = selectedDrop.ItemCount;
                            lastEnemy.DropItemType = selectedDrop.ItemType;
                            break;
                        }
                    }

                    if (lastEnemy.DropItemID == 0 &&
                        modelZeroYoukaiIds.Contains(YoukaiId) &&
                        ItemDropManager.TryWinBoostedMissedRoll(
                            10d, itemDropRateMultiplier))
                    {
                        var enemyMst = mstYoukai.Items.FirstOrDefault(x =>
                            x.YoukaiId == YoukaiId);
                        bool isWicked = enemyMst?.YoukaiKind == 10;
                        lastEnemy.DropItemID = isWicked ? 39001 : 30040;
                        lastEnemy.DropItemCount = 1;
                        lastEnemy.DropItemType = 1;
                    }

                    if (lastEnemy.DropItemID == 0 &&
                        currentMapId == 1013 &&
                        stageInfoIndex >= 0 &&
                        MasterStageData.StageItems[stageInfoIndex].StageType == 1 &&
                        MasterStageData.StageItems[stageInfoIndex].BossFlag == 0 &&
                        mericanYoukaiIds.Contains(YoukaiId) &&
                        ItemDropManager.TryWinBoostedMissedRoll(
                            10d, itemDropRateMultiplier))
                    {
                        lastEnemy.DropItemID = 39005;
                        lastEnemy.DropItemCount = 1;
                        lastEnemy.DropItemType = 1;
                    }

                    if (lastEnemy.DropItemID == 0 && storedFoodItemId > 0)
                    {
                        lastEnemy.DropItemID = storedFoodItemId;
                        lastEnemy.DropItemCount = 1;
                        lastEnemy.DropItemType = 1;
                    }
                    else if (lastEnemy.DropItemID == 0)
                    {
                        var enemyMst = mstYoukai.Items.FirstOrDefault(x =>
                            x.YoukaiId == YoukaiId);
                        if (enemyMst?.FoodType > 0 &&
                            RegularItemDropManager.TryRollBoostedMissedFoodDrop(
                                mstItems,
                                itemDropRateMultiplier,
                                out int boostedFoodItemId))
                        {
                            lastEnemy.DropItemID = boostedFoodItemId;
                            lastEnemy.DropItemCount = 1;
                            lastEnemy.DropItemType = 1;
                        }
                    }
                }

                // add youkai to dictionary
                DictionaryManager.EditDictionary(ref dictionaryYoukaiTable, YoukaiId, true, false);
                DictionaryManager.EditDictionary(ref dictionaryDiff, YoukaiId, true, false);
                // add yokai if befriend
                if (i.DropYoukaiFlg == 1 &&
                    LevelData.Enemy?.Any(e => e.EnemyId == i.EnemyId && e.BefriendDisabled) != true &&
                    mstYoukai.Items.Any(
                    youkai => youkai.YoukaiId == YoukaiId && youkai.YoukaiType != 3 &&
                        youkai.YoukaiRarity != RarityType.RarityNone))
                    await AwardBefriend(YoukaiId);
                // Award only the server-side roll stored by GameStart. Do not trust
                // DropItemFlg or DropItemId sent back by the client.
                bool isMapChip = lastEnemy == chipEnemy;
                if (lastEnemy.DropItemType == 1 &&
                    lastEnemy.DropItemID > 0 &&
                    lastEnemy.DropItemCount > 0 &&
                    (isMapChip || awardedItemDropCount < ordinaryDropLimit) &&
                    awardedItemEnemies.Add(i.EnemyId))
                {
                    UserItemResultList val = new UserItemResultList();
                    val.ItemCnt = lastEnemy.DropItemCount;
                    val.ItemId = lastEnemy.DropItemID;
                    val.ItemType = lastEnemy.DropItemType;
                    val.FirstRewardFlg = 0;
                    val.NewFlg = 0;
                    val.ThemeBonusFlg = 0;
                    ItemManager.AddItem(userItemTable, lastEnemy.DropItemID, lastEnemy.DropItemCount);
                    res.UserItemResultList.Add(val);
                    if (!isMapChip)
                        awardedItemDropCount++;
                }
            }
            //add first reward item
            if (FirstClear == 1)
            {
                foreach (FirstRewardEntry entry in LevelData.FirstReward!)
                {
                    UserItemResultList val = new UserItemResultList();
                    val.ItemCnt = entry.ItemCount;
                    val.ItemId = entry.ItemId;
                    val.ItemType = entry.ItemType;
                    val.FirstRewardFlg = 1;
                    val.NewFlg = 0;
                    val.ThemeBonusFlg = 0;
                    if (entry.ItemType == 1)
                    {
                        userItemTable = ItemManager.AddItem(userItemTable, entry.ItemId, entry.ItemCount);
                    }
                    else if (entry.ItemType == 4)
                    {
                        userData.Hitodama += entry.ItemCount;
                    }
                    else if(entry.ItemType == 3)
                    {
                        if (scrambleBattle)
                            val.ItemCnt = ScrambleYMoney.Boost(entry.ItemCount);
                        userData.YMoney += val.ItemCnt;
                    }
                    else if (entry.ItemType == 12)
                    {
                        var idx = playerIconTable.FindIndex([entry.ItemId.ToString()]);
                        if (idx == -1)
                        {
                            playerIconTable = PlayerIconManager.AddIcon(playerIconTable, (int)entry.ItemId);
                            val.NewFlg = 1;
                        }
                    }

                    res.UserItemResultList.Add(val);
                }
            }
        }
        public static async Task HandleAsync(HttpContext ctx, GameEndType gameEndType)
        {
            ctx.Response.ContentType = "application/json";
            ctx.Request.EnableBuffering();
            var buffer = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(buffer);
            buffer.Seek(0, SeekOrigin.Begin);
            string? requestJsonString;
            using (var reader = new StreamReader(buffer, Encoding.UTF8))
            {
                var readResult = await reader.ReadToEndAsync();
                requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(readResult);
            }
            var deserialized = JsonConvert.DeserializeObject<GameEndRequest>(requestJsonString!);
            if (deserialized == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            if (HalloweenRetirement.IsStage(deserialized.StageId))
            {
                await HalloweenRetirement.RejectAsync(ctx);
                return;
            }
            if (string.IsNullOrWhiteSpace(deserialized.Gdkey) ||
                string.IsNullOrWhiteSpace(deserialized.RequestID))
            {
                var errSession = new MsgBoxResponse("This session is invalid", "INVALID SESSION");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }

            await using var battleSession =
                await BattleSessionManager.AcquireAsync(deserialized.Gdkey);
            if (battleSession.TryGetCompletedResponse(
                    deserialized.RequestID, out string completedResponseJson))
            {
                ctx.Response.Headers.ContentType = "application/json";
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(completedResponseJson));
                return;
            }

            bool isRegisteredSession = battleSession.IsActive(
                deserialized.RequestID,
                BattleSessionManager.NormalBattle,
                deserialized.StageId);
            if (!isRegisteredSession)
            {
                var errSession = new MsgBoxResponse("This session is invalid", "INVALID SESSION");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }
            var christmas = ScrambleRuntimeBattles.Current;
            var christmasBattle = battleSession.GetScrambleBattle(deserialized.RequestID, deserialized.StageId);
            bool isChristmasBattle = ScrambleStageCatalog.IsStage(deserialized.StageId);
            if (isChristmasBattle && (christmas == null || christmasBattle == null))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                    new MsgBoxResponse("This Christmas battle has no valid server session. Please reopen the event.", "INVALID SESSION"))));
                return;
            }
            int christmasCollected = 0;
            if (christmasBattle != null && gameEndType == GameEndType.GameEnd)
                christmasCollected = ScrambleBattleProtocol.ReadCollectedPresents(christmasBattle,
                    deserialized.EventPoint, deserialized.EventSubPoint, deserialized.EventTeamPoint);
            if (!isChristmasBattle && NormalBattleResultValidator.EnforcementEnabled &&
                !NormalBattleResultValidator.TryValidate(deserialized,
                    battleSession.GetTeamYoukaiIds(deserialized.RequestID, deserialized.StageId),
                    battleSession.GetStartedAtUnixMs(deserialized.RequestID, deserialized.StageId),
                    gameEndType == GameEndType.GameEnd, out string rejectionReason))
            {
                Console.WriteLine($"[BattleSecurity] Rejected stage {deserialized.StageId}: {rejectionReason}");
                var rejection = JsonConvert.SerializeObject(new MsgBoxResponse(
                    "The battle result could not be verified. Please start a new battle.", "Battle verification"));
                await battleSession.CompleteAsync(deserialized.RequestID, rejection);
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(rejection));
                return;
            }
            int oniEarned = 0;
            if (gameEndType == GameEndType.GameEnd && TerrorPointData.IsPointStage(deserialized.StageId) &&
                !TerrorPointData.TryPoints(deserialized.StageId, deserialized.EventPoint,
                    battleSession.GetTeamYoukaiIds(deserialized.RequestID, deserialized.StageId), out oniEarned))
            {
                if (NormalBattleResultValidator.EnforcementEnabled)
                {
                    var rejection = JsonConvert.SerializeObject(new MsgBoxResponse(
                        "The Oni Orb result could not be verified. Please start a new battle.", "Battle verification"));
                    await battleSession.CompleteAsync(deserialized.RequestID, rejection);
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(rejection));
                    return;
                }
                oniEarned = TerrorPointData.PointsWithoutVerification(deserialized.StageId,
                    deserialized.EventPoint,
                    battleSession.GetTeamYoukaiIds(deserialized.RequestID, deserialized.StageId));
            }
            // Ordinary loot, private contribution and the completed native
            // response will be persisted together for Christmas battles.
            await using var christmasCommitGate = christmasBattle != null ? await christmas!.Workflow.EnterBattleCommitAsync() : null;
            if (GlobalGlobuleCatalog.IsStage(deserialized.StageId) && (!GlobalGlobuleEvent.Enabled ||
                deserialized.StageId == GlobalGlobuleCatalog.BossStage && battleSession.GetContinueCount(deserialized.RequestID, deserialized.StageId) > 0))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                    new MsgBoxResponse("This Globule battle is unavailable.", "Event unavailable"))));
                return;
            }
            bool walnutBattle = WalnutVillageData.IsStage(deserialized.StageId);
            using var battleEdit = christmasBattle != null || GlobalGlobuleEvent.Enabled || walnutBattle
                ? new Puniemu.Src.UserDataManager.Logic.AccountTableEdit(
                    await UDM.GetAccountFromGdkeyAsync(deserialized.Gdkey)) : null;
            if (gameEndType == GameEndType.GameEnd)
                deserialized.Score = checked(deserialized.Score + 10000);
            if (GlobalGlobuleEvent.Enabled)
            {
                var team = battleSession.GetTeamYoukaiIds(deserialized.RequestID!, deserialized.StageId);
                if (team.Contains(GlobalGlobuleCatalog.MegaPuninyan))
                {
                    var bonuses = new TableParser<YwpUserYoukaiBonusEffect>(await UDM.GetYwpUserAsync<string>(deserialized.Gdkey!, "ywp_user_youkai_bonus_effect"));
                    deserialized.Score = GlobalGlobuleCombat.ApplyScore(deserialized.Score, team, bonuses);
                }
            }
            // Native multipart-boss results may omit the ordinary enemy list.
            deserialized.EnemyYoukaiResultList ??= [];
            var levelData = christmasBattle != null ? christmas!.StageData(deserialized.StageId, christmasBattle) :
                StageDataResolver.Resolve(deserialized.StageId);
            if (levelData == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            StageData LevelData = levelData;
            var userData = await UDM.GetYwpUserAsync<YwpUserData>(deserialized!.Gdkey!, "ywp_user_data");
            if (userData == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            
            var youkaiDiff = new TableParser<YwpUserYoukai>("");
            var youkaiSkillDiff = new TableParser<YwpUserYoukaiSkill>("");
            var dictionaryDiff = new TableParser<YwpUserDictionary>("");
            var res = new GameEndResponse();

            res.UserGameResultData.Score = deserialized.Score;
            res.UserGameResultData.Exp = Server.GameServer.Logic.MoneyExpManager.ScoreToExp(deserialized.Score); // credit : Flamer12344
            res.UserGameResultData.Money = Server.GameServer.Logic.MoneyExpManager.ScoreToMoney(deserialized.Score); // credit : Flamer12344


            res.UserGameResultData.StageId = deserialized.StageId;

            // items data
            var itemsList = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_item");
            var userItemTable = new TableParser.Logic.TableParser<YwpUserItem>(itemsList!);
            
            
            var ywpUserStage = new TableParser<YwpUserStage>(
                await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_stage")
            );
            var ywpUserMap = new TableParser<YwpUserMap>(
                await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_map")
            );

            // gameEnd for some ywp_user data, he send only modified row (ywp_user_..._diff)
            var userYoukai = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai");
            var userYoukaiSkill = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai_skill");
            var dictionaryYoukai = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_dictionary");
            var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UDM.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_bonus_effect"));
            var dictionaryYoukaiTable = new TableParser<YwpUserDictionary>(dictionaryYoukai!);
            var userYoukaiTable = new TableParser<YwpUserYoukai>(userYoukai!);
            TableParser<YwpUserYoukaiSkill> userYoukaiSkillTable = new(userYoukaiSkill!);
            var soultimateUses =
                (deserialized.UserYoukaiResultList ?? new List<UserYoukaiResultListReq>())
                .Select(x => (x.YoukaiId, x.SkillUseNum))
                .ToList();
            double itemDropRateMultiplier = 1d;
            if (gameEndType == GameEndType.GameEnd)
            {
                res.UserGameResultData.Money = MoneyExpManager.ApplySoultimateMoneyBonus(
                    res.UserGameResultData.Money,
                    soultimateUses,
                    userYoukaiSkillTable);
                res.UserGameResultData.Exp = MoneyExpManager.ApplySoultimateExpBonus(
                    res.UserGameResultData.Exp,
                    soultimateUses,
                    userYoukaiSkillTable);
                itemDropRateMultiplier = ItemDropManager.GetSoultimateDropRateMultiplier(
                    soultimateUses,
                    userYoukaiSkillTable);
            }
            if (christmasBattle != null)
                res.UserGameResultData.Money = ScrambleYMoney.Boost(res.UserGameResultData.Money);
            var playerIcon = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_player_icon");
            var playerIconTable = new TableParser.Logic.TableParser(playerIcon!);
            var menufuncList = await UDM.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_menufunc");
            var menufuncListTable = new TableParser<YwpUserMenufunc>(menufuncList!);
            var tutorialList = await UDM.GetYwpUserAsync<TutorialList>(deserialized!.Gdkey!, "ywp_user_tutorial_list");

            var MstEnemyParam = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_enemy_param"]!)!["tableData"]);
            foreach (EnemyYoukaiResultList i in deserialized!.EnemyYoukaiResultList!)
            {
                var MstEnemyParamIndex = MstEnemyParam.FindIndex([i.EnemyId.ToString()]);
                long YoukaiId = 0L;
                if (MstEnemyParamIndex != -1)
                {
                    YoukaiId = long.Parse(MstEnemyParam.Table[MstEnemyParamIndex][1]);
                    DictionaryManager.EditDictionary(ref dictionaryYoukaiTable, YoukaiId, true, false);
                    DictionaryManager.EditDictionary(ref dictionaryDiff, YoukaiId, true, false);
                }
            }
            // snapshot the OLD per-star flags BEFORE HandleStage overwrites them via EditStage
            int oldStageIdx = StageManager.GetStageIndex(ywpUserStage, deserialized.StageId);
            int oldStar1 = 0, oldStar2 = 0, oldStar3 = 0;
            if (oldStageIdx != -1)
            {
                oldStar1 = (int)ywpUserStage.Items[oldStageIdx].Star1;
                oldStar2 = (int)ywpUserStage.Items[oldStageIdx].Star2;
                oldStar3 = (int)ywpUserStage.Items[oldStageIdx].Star3;
            }

            if (gameEndType == GameEndType.GameEnd)
            {
                int FirstClear = 0;
                HandleStage(
                    deserialized,
                    res,
                    ref FirstClear,
                    ywpUserStage,
                    ywpUserMap,
                    LevelData,
                    battleSession.GetContinueCount(
                        deserialized.RequestID!,
                        deserialized.StageId),
                    MuseumStarConditions.AppliesTo(deserialized.StageId)
                        ? battleSession.GetTeamYoukaiIds(deserialized.RequestID, deserialized.StageId)
                        : null);
                await HandleYoppleHqUnlocks(deserialized, res, ywpUserStage);
                if (walnutBattle)
                {
                    bool finishedWithFailian = await UDM.GetYwpUserAsync<bool>(
                        deserialized.Gdkey, WalnutVillageData.ProgressTable);
                    if (!finishedWithFailian && deserialized.StageId == WalnutVillageData.FailianFinishStage &&
                        battleSession.GetTeamYoukaiIds(deserialized.RequestID, deserialized.StageId).Contains(WalnutVillageData.Failian) &&
                        ConditionManager.ComputeStageCondition(ConditionType.FinishWithSpecificYoukaiSoult, deserialized,
                            ywpUserStage.Items.Single(stage => stage.StageId == deserialized.StageId), WalnutVillageData.Failian, 0, 0))
                    {
                        finishedWithFailian = true;
                        await UDM.SetYwpUserAsync(deserialized.Gdkey, WalnutVillageData.ProgressTable, true);
                    }

                    if (WalnutVillageData.UnlockBossRoute(ywpUserStage, finishedWithFailian))
                        res.LockedStageResultList.Add(new LockedStageResultList
                        {
                            StageId = WalnutVillageData.FirstBossRouteStage,
                            ConditionType = 0,
                            Title = "",
                            Description = "",
                            OriginStageId = 1016012,
                        });
                }
                try
                {
                    await HandleDrop(deserialized, res, dictionaryYoukaiTable, dictionaryDiff, userYoukaiTable, youkaiDiff, userYoukaiSkillTable, youkaiSkillDiff, userItemTable, playerIconTable, userData, LevelData, FirstClear, userBonus, itemDropRateMultiplier, scrambleBattle: christmasBattle != null);
                }
                catch (InvalidOperationException)
                {
                    var err = JsonConvert.SerializeObject(new MsgBoxResponse("Yokai not on stage", "Error"));
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(err));
                    return;
                }
                if (TerrorPointData.IsPointStage(deserialized.StageId))
                {
                    var points = await TerrorPointProgress.LoadAsync(deserialized.Gdkey!);
                    points.Points = checked(points.Points + oniEarned);
                    points.LifetimePoints = checked(points.LifetimePoints + oniEarned);
                    res.EventPoint = oniEarned;
                    res.EventStatus = 1;
                    await points.SaveAsync(deserialized.Gdkey!);
                }
                HandleTutorial(deserialized, res, tutorialList, LevelData, FirstClear);
                HandleMenuFunc(deserialized, res, LevelData, menufuncListTable, FirstClear);
            }

            var userStageIdx = ywpUserStage.Items.FindIndex(x => x.StageId == deserialized.StageId);

            // compare each star flag individually: newly earned = earned now AND not earned before
            int newStars = 0;
            if (res.UserGameResultData.StarGetFlg1 == 1 && oldStar1 != 1) newStars++;
            if (res.UserGameResultData.StarGetFlg2 == 1 && oldStar2 != 1) newStars++;
            if (res.UserGameResultData.StarGetFlg3 == 1 && oldStar3 != 1) newStars++;
            // yokai user list
            bool offerEvolution = gameEndType == GameEndType.GameEnd &&
                await AdvanceEvolutionPromptProgress(deserialized.Gdkey);
            await HandleUserYoukai(
                deserialized,
                res,
                userYoukaiTable,
                youkaiDiff,
                deserialized.Gdkey,
                offerEvolution);

            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_stage", ywpUserStage.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_youkai", userYoukaiTable.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_item", userItemTable.ToString());
            userData.YMoney += res.UserGameResultData.Money;
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_data", userData);
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_menufunc", menufuncListTable.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_tutorial_list", tutorialList!);
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_dictionary", dictionaryYoukaiTable.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_player_icon", playerIconTable.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_map", ywpUserMap.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_youkai_skill", userYoukaiSkillTable.ToString());
            await UDM.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_youkai_bonus_effect", userBonus.ToString());
            if (christmasBattle != null)
                await christmas!.ApplyFinishAsync(deserialized.Gdkey!, christmasBattle, deserialized.RequestID!,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds(), gameEndType == GameEndType.GameEnd, christmasCollected, res);
            var resdict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res));
            if (resdict == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            string dictionaryDiffStr = dictionaryDiff.ToString();
            if (dictionaryDiffStr.StartsWith("*"))
            {
                dictionaryDiffStr = dictionaryDiffStr.Substring(1);
            }

            string youkaiDiffStr = youkaiDiff.ToString();
            if (youkaiDiffStr.StartsWith("*"))
            {
                youkaiDiffStr = youkaiDiffStr.Substring(1);
            }

            resdict["ywp_user_youkai_bonus_effect"] = userBonus.ToString();
            resdict["ywp_user_youkai_skill"] = userYoukaiSkillTable.ToString();
            resdict["ywp_user_youkai_bonus_effect_diff"] = ""; // TODO
            resdict["ywp_user_youkai_strong_skill_diff"] = ""; // TODO
            resdict["ywp_user_youkai"] = userYoukaiTable.ToString();
            resdict["ywp_user_dictionary"] = dictionaryYoukaiTable.ToString();
            var totalSoult = 0;
            foreach (var kai in deserialized.UserYoukaiResultList)
            {
                totalSoult += kai.SkillUseNum;
            }
            var userMission = await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.CollectTotalScore, deserialized.Score, null, true);
            if (newStars > 0)
            {
                userMission = await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.CollectTotalStars, newStars, userMission, true);
            }
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.DoTotalSoults, totalSoult, userMission, true);
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.CreateTotalBonusBalls, deserialized.BonusBlockNum, userMission, true);
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.EnterFeverTimeTotalTimes, deserialized.FeverTimeNum, userMission, true);
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.CompleteStageInSeconds, deserialized.StageId, userMission, true, deserialized.ClearTimeSec);
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.MinimumComboInStage, deserialized.StageId, userMission, true, deserialized.ComboMax);
            await MissionManager.UpdateProgress(deserialized.Gdkey, GameServer.DataClasses.Mission.MissionType.PopTotalPuni, deserialized.EraseNumTotal, userMission, true);
            // Tribe and rank challenges explicitly require clearing their
            // target stage. A retired/lost battle must never validate them.
            if (gameEndType == GameEndType.GameEnd)
            {
                await MissionManager.UpdateBattleChallenges(
                    deserialized.Gdkey,
                    deserialized.StageId,
                    deserialized.UserYoukaiResultList!.Select(x => x.YoukaiId).ToList(),
                    userMission,
                    true);

                BetrayalMissionData.UpdateBattleProgress(userMission, deserialized.StageId,
                    deserialized.UserYoukaiResultList!.Select(x => x.YoukaiId).ToList());

                InfiniteInfernoMissionData.UpdateBattleProgress(
                    userMission,
                    deserialized.StageId,
                    deserialized.Score,
                    deserialized.ComboMax,
                    deserialized.BonusBlockNum,
                    deserialized.LinkSizeMax,
                    totalSoult,
                    deserialized.FeverTimeNum,
                    deserialized.ClearTimeSec,
                    battleSession.GetContinueCount(
                        deserialized.RequestID!,
                        deserialized.StageId),
                    deserialized.UserYoukaiResultList!
                        .Select(x => x.YoukaiId)
                        .ToList(),
                    deserialized.EnemyYoukaiResultList!
                        .Select(x => x.EnemyId)
                        .ToList());

                DivineParadiseMissionData.UpdateBattleProgress(
                    userMission,
                    deserialized.StageId,
                    deserialized.Score,
                    deserialized.ComboMax,
                    deserialized.BonusBlockNum,
                    deserialized.LinkSizeMax,
                    totalSoult,
                    deserialized.FeverTimeNum,
                    deserialized.ClearTimeSec,
                    battleSession.GetContinueCount(
                        deserialized.RequestID!,
                        deserialized.StageId),
                    deserialized.UserYoukaiResultList!
                        .Any(x => x.RecoveryActual > 0),
                    deserialized.UserYoukaiResultList!
                        .Select(x => x.YoukaiId)
                        .ToList());

                OldMansionMissionData.UpdateBattleProgress(
                    userMission,
                    deserialized.StageId,
                    deserialized.UserYoukaiResultList!
                        .Select(x => x.YoukaiId)
                        .ToList());
            }
            ManorUsapyonMissionData.UpdateBattleProgress(userMission, deserialized,
                gameEndType == GameEndType.GameEnd,
                battleSession.GetContinueCount(deserialized.RequestID!, deserialized.StageId));
            ManorUsapyonMissionData.RefreshOwnedProgress(userMission, userYoukaiTable);
            ManorUsapyonMissionData.RefreshStarProgress(userMission, ywpUserStage);
            MuseumMissionData.UpdateMastery(userMission, deserialized.StageId,
                gameEndType == GameEndType.GameEnd,
                battleSession.GetTeamYoukaiIds(deserialized.RequestID!, deserialized.StageId),
                battleSession.GetContinueCount(deserialized.RequestID!, deserialized.StageId));
            if (deserialized.StageId / 1000 == MuseumMapData.MapId)
                MuseumMissionData.RefreshStars(userMission, ywpUserStage);
            await TerrorMissionData.UpdateBattleAsync(deserialized.Gdkey!, userMission, deserialized,
                gameEndType == GameEndType.GameEnd,
                battleSession.GetContinueCount(deserialized.RequestID!, deserialized.StageId),
                battleSession.GetTeamYoukaiIds(deserialized.RequestID!, deserialized.StageId),
                userYoukaiTable, ywpUserStage);
            await MissionManager.RefreshMapStarMissions(
                deserialized.Gdkey,
                ywpUserStage,
                userMission,
                true);
            InfiniteInfernoMissionData.RefreshStageProgress(
                userMission,
                ywpUserStage);
            DivineParadiseMissionData.RefreshStageProgress(
                userMission,
                ywpUserStage);
            OldMansionMissionData.RefreshStarProgress(
                userMission,
                ywpUserStage);
            await MissionManager.SaveUserMission(deserialized.Gdkey, userMission);

            var userIconBudge = new TableParser.Logic.TableParser(
                await UDM.GetYwpUserAsync<string>(
                    deserialized.Gdkey,
                    "ywp_user_icon_budge"));
            if (MissionManager.UpdateMissionIconBadge(
                    userMission,
                    userIconBudge))
            {
                await UDM.SetYwpUserAsync(
                    deserialized.Gdkey,
                    "ywp_user_icon_budge",
                    userIconBudge.ToString());
            }

            await StageFriendData.RecordBattleResultAsync(deserialized!.Gdkey!,
                deserialized.StageId, gameEndType == GameEndType.GameEnd);
            if (GlobalGlobuleEvent.Enabled)
            {
                var progress = await GlobalGlobuleProgress.ReadAsync(deserialized.Gdkey!);
                var team = battleSession.GetTeamYoukaiIds(deserialized.RequestID!, deserialized.StageId);
                var roster = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai").Items
                    .Where(member => team.Contains(member.YoukaiId)).GroupBy(member => (long)member.YoukaiId)
                    .ToDictionary(group => group.Key, group => group.First());
                progress.RecordBattle(deserialized, gameEndType == GameEndType.GameEnd, team, roster);
                await UDM.SetYwpUserAsync(deserialized.Gdkey!, GlobalGlobuleProgress.Table, progress);
            }
            await GeneralUtils.AddTablesToResponse(Consts.GAME_END_TABLES, resdict!, true,
                deserialized!.Gdkey!, stageId: deserialized.StageId);
            // This table is derived from the just-committed private Christmas
            // save. The generic stored-table projection may contain an older
            // value (or no value) and must not hide newly unlocked captures.
            if (res.ChristmasResultFields?.TryGetValue("ywp_user_steal_progress", out var captureProgress) == true)
                resdict!["ywp_user_steal_progress"] = captureProgress;
            string responseJson = JsonConvert.SerializeObject(resdict);
            if (battleEdit != null)
                await battleSession.CompleteDurableAsync(deserialized.RequestID, responseJson, battleEdit);
            else await battleSession.CompleteAsync(deserialized.RequestID, responseJson);
            battleEdit?.Dispose();
            if (christmasCommitGate != null) await christmasCommitGate.DisposeAsync();
            var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson);
            ctx.Response.Headers.ContentType = "application/json";
            await ctx.Response.WriteAsync(encryptedRes);
            await GenerateFriendData.RefreshYwpUserFriendRank(deserialized.Gdkey!, newStars, 0);
        }
    }
}
