using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.Server.GameServer.Requests.Login.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.UseAddition.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.DataClasses;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.Login.Logic
{
    public static class LoginHandler
    {

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<LoginRequest>(requestJsonString!)!;
            var acc = await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(deserialized.Gdkey!);
            if (acc?.YwpUserTables != null && HalloweenRetirement.CleanTables(acc.YwpUserTables)) acc.IsDirty = true;

            // Closing a finished Score Attack week at login makes the ranking
            // reward already available when the player opens the Inbox.
            await ScoreAttackSeasonManager.EnsureCurrentPeriodAsync(
                deserialized.Gdkey!);

            var additionService = new UseAdditionService(deserialized.Gdkey);
            if(await additionService.CanDoShrineToday())
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_addition", false);
            }
            await ShopLimitManager.CheckShopLimitReset(deserialized.Gdkey);
            var mapsToAdd = JsonConvert.DeserializeObject<List<int>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["maps_to_add_login"]);
            var userMap = new TableParser<YwpUserMap>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_map"));
            var userStage = new TableParser<YwpUserStage>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey, "ywp_user_stage"));
            foreach(var map in mapsToAdd)
            {
                var mapItem = userMap.Items.FirstOrDefault(x => x.MapId == map);
                if(mapItem == null)
                {
                    userMap.Items.Add(new()
                    {
                        MapId = map,
                        IsUnlocked = 1,
                        FriendCount = 0
                    });
                }
            }

            HospitalMapData.EnsureUnlocked(userMap, userStage);
            MuseumMapData.EnsureUnlocked(userMap, userStage);
            ManorInteriorMapData.EnsureUnlocked(userMap, userStage);
            GlobalGlobuleEvent.EnsureMap(userMap, userStage);
            await GlobalGlobuleEvent.ReturnAccountToStoryAsync(deserialized.Gdkey);
            // Repair locations in closed maps, as well as removed museum stages.
            {
                var hospitalUserData = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(deserialized.Gdkey, "ywp_user_data");
                if (hospitalUserData != null &&
                    (HospitalMapData.ReturnToYoppleIfUnavailable(hospitalUserData) ||
                     MuseumMapData.ReturnToStoryIfUnavailable(hospitalUserData, userStage) ||
                     MuseumMapData.ReconcileRemovedStage(hospitalUserData) ||
                     ScrambleRuntimeFeature.ReturnToStoryIfPaused(hospitalUserData, acc?.YwpUserTables)))
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        deserialized.Gdkey, "ywp_user_data", hospitalUserData);
            }

            // Existing players may have cleared Yopple HQ before Walner
            // Village was published. Backfill only the locked desert gate and
            // its first stage; map 1017 remains completely untouched.
            var yoppleBoss = userStage.Items.FirstOrDefault(
                stage => stage.StageId == 1015028);
            if (WalnerVillageAccess.IsEnabled &&
                (yoppleBoss?.StageStatus == 1 || yoppleBoss?.NumClear > 0))
            {
                var desertMap = userMap.Items.FirstOrDefault(
                    map => map.MapId == 1016);
                if (desertMap == null)
                {
                    desertMap = new YwpUserMap
                    {
                        MapId = 1016,
                        IsUnlocked = 0,
                        FriendCount = 0,
                    };
                    userMap.Items.Add(desertMap);
                }

                if (!userStage.Items.Any(stage => stage.StageId == 1016001))
                {
                    StageManager.AddStage(userStage, 1016001);
                }

                var desertFirstStage = userStage.Items.FirstOrDefault(
                    stage => stage.StageId == 1016001);

                // The first Walner deployment could add map 1016 already
                // unlocked, which skipped the door entirely. Repair only
                // untouched saves from that deployment. A real unlock writes
                // the marker below, and any existing stage progress is kept.
                if (desertMap.IsUnlocked == 1 &&
                    desertFirstStage != null &&
                    desertFirstStage.Unk2 != 1016 &&
                    desertFirstStage.NumClear == 0 &&
                    desertFirstStage.Score == 0 &&
                    desertFirstStage.Star1 == 0 &&
                    desertFirstStage.Star2 == 0 &&
                    desertFirstStage.Star3 == 0)
                {
                    desertMap.IsUnlocked = 0;
                }

                // StageStatus 2 is the client-side representation of a map
                // door. Status 0 displays the stage as immediately playable.
                if (desertMap.IsUnlocked == 0 &&
                    desertFirstStage != null &&
                    desertFirstStage.Unk2 != 1016 &&
                    desertFirstStage.NumClear == 0 &&
                    desertFirstStage.Score == 0)
                {
                    desertFirstStage.StageStatus = 2;
                }

                // A player affected by the first deployment can still have
                // nowStageId pointing inside Walner Village after the map has
                // been relocked. Send only that untouched legacy save back to
                // Yopple HQ's final stage so the Next button shows the door.
                if (desertMap.IsUnlocked == 0 &&
                    desertFirstStage != null &&
                    desertFirstStage.Unk2 != 1016 &&
                    desertFirstStage.NumClear == 0 &&
                    desertFirstStage.Score == 0)
                {
                    var userData = await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<YwpUserData>(
                            deserialized.Gdkey, "ywp_user_data");
                    if (userData != null &&
                        userData.CurrentStageID / 1000 == 1016)
                    {
                        userData.CurrentStageID = 1015028;
                        await UserDataManager.Logic.UserDataManager
                            .SetYwpUserAsync(
                                deserialized.Gdkey,
                                "ywp_user_data",
                                userData);
                    }
                }
            }

            // Walner stays fully installed but is temporarily inaccessible.
            // Preserve every map/stage row and only move players currently
            // standing in the desert back to Yopple HQ's final boss.
            if (!WalnerVillageAccess.IsEnabled)
            {
                var walnerUserData = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(
                        deserialized.Gdkey, "ywp_user_data");
                if (walnerUserData != null &&
                    walnerUserData.CurrentStageID / 1000 ==
                        WalnerVillageAccess.MapId)
                {
                    walnerUserData.CurrentStageID =
                        (int)WalnerVillageAccess.YoppleBossStageId;
                    await UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(
                            deserialized.Gdkey,
                            "ywp_user_data",
                            walnerUserData);
                }
            }

            // Existing players may already have cleared Secret Stage 6
            // stage. Publish the Blossom Heights ladder destination for those
            // saves immediately; new players receive it on the winning clear.
            var oldMansionOrigin = userStage.Items.FirstOrDefault(
                stage => stage.StageId == OldMansionAccess.UnlockStageId);
            bool hasUnlockedOldMansion =
                oldMansionOrigin?.StageStatus == 1 ||
                oldMansionOrigin?.NumClear > 0;
            if (OldMansionAccess.IsEnabled && hasUnlockedOldMansion)
            {
                var mansionMap = userMap.Items.FirstOrDefault(
                    map => map.MapId == OldMansionAccess.MapId);
                if (mansionMap == null)
                {
                    userMap.Items.Add(new YwpUserMap
                    {
                        MapId = OldMansionAccess.MapId,
                        IsUnlocked = 1,
                        FriendCount = 0,
                    });
                }
                else
                {
                    mansionMap.IsUnlocked = 1;
                }

                if (!userStage.Items.Any(stage =>
                        stage.StageId == OldMansionAccess.FirstStageId))
                {
                    StageManager.AddStage(
                        userStage,
                        OldMansionAccess.FirstStageId);
                }

                var mansionFirstStage = userStage.Items.FirstOrDefault(
                    stage => stage.StageId == OldMansionAccess.FirstStageId);
                if (mansionFirstStage != null &&
                    mansionFirstStage.NumClear == 0 &&
                    mansionFirstStage.Score == 0)
                {
                    mansionFirstStage.StageStatus = 0;
                }
            }
            else
            {
                // Keep the custom battle and saved stage progress intact, but
                // hide its public entry until Grumples has been cleared (or
                // whenever the feature itself is paused).
                userMap.Items.RemoveAll(
                    map => map.MapId == OldMansionAccess.MapId);

                var mansionUserData = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(
                        deserialized.Gdkey, "ywp_user_data");
                if (mansionUserData != null &&
                    mansionUserData.CurrentStageID / 1000 ==
                        OldMansionAccess.MapId)
                {
                    mansionUserData.CurrentStageID =
                        (int)OldMansionAccess.UnlockStageId;
                    await UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(
                            deserialized.Gdkey,
                            "ywp_user_data",
                            mansionUserData);
                }
            }

            var userEvent = new TableParser<YwpUserEvent>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey, "ywp_user_event") ?? "");

            await RetiredEventCleanup.ApplyAsync(deserialized.Gdkey, userEvent);
            TerrorEventData.EnsureUnlocked(userMap, userStage, userEvent);
            (await TerrorPointProgress.LoadAsync(deserialized.Gdkey)).ApplyToUserEvents(userEvent);

            if (MysteryWayAccess.IsEnabled)
            {
                var mysteryWayMap = userMap.Items.FirstOrDefault(
                    x => x.MapId == 4001);
                if (mysteryWayMap == null)
                {
                    userMap.Items.Add(new YwpUserMap
                    {
                        MapId = 4001,
                        IsUnlocked = 1,
                        FriendCount = 0
                    });
                }
                else
                {
                    mysteryWayMap.IsUnlocked = 1;
                }

                if (!userEvent.Items.Any(x => x.EventId == 1))
                {
                    userEvent.AddItem(new YwpUserEvent
                    {
                        EventId = 1,
                        EventNo = 1,
                        GeneralIntValue1 = 1,
                        ChanceTimeSec = "",
                        ChanceTimeOpenFlg = "",
                        GeneralStringValue1 = "",
                        GeneralStringValue2 = "",
                        GeneralStringValue3 = "",
                        GeneralStringValue4 = "",
                        GeneralStringValue5 = ""
                    });
                }
            }
            else
            {
                // Existing saves may already contain the event maps. Remove
                // only their Teleport entries; stage progress stays untouched.
                userMap.Items.RemoveAll(
                    map => MysteryWayAccess.IsMysteryWayMap(map.MapId));

                var eventUserData = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(
                        deserialized.Gdkey, "ywp_user_data");
                if (eventUserData != null &&
                    MysteryWayAccess.IsMysteryWayMap(
                        eventUserData.CurrentStageID / 1000))
                {
                    eventUserData.CurrentStageID = 1001001;
                    await UserDataManager.Logic.UserDataManager
                        .SetYwpUserAsync(
                            deserialized.Gdkey,
                            "ywp_user_data",
                            eventUserData);
                }
            }

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_map", userMap.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_stage", userStage.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_event", userEvent.ToString());
            if (Puniemu.Src.Server.GameServer.Logic.Scramble.ScrambleRuntimeBattles.Current is { } christmas)
            {
                // A session restored directly onto the Christmas map does not
                // call mapWarpTeamEvent again. Repair existing cleared bosses
                // here and replace the local parsers, otherwise the final
                // response would overwrite the freshly committed native rows.
                await christmas.Workflow.RefreshAsync(deserialized.Gdkey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                userStage = new TableParser<YwpUserStage>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_stage"));
                userMap = new TableParser<YwpUserMap>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_map"));
                userEvent = new TableParser<YwpUserEvent>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_event"));
            }
            // Add Dame Dedtime S's new passive to existing inventories before
            // constructing the response; preserve levels already upgraded.
            var passiveOwned = new TableParser<YwpUserYoukai>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai"));
            var passiveBonuses = new TableParser<YwpUserYoukaiBonusEffect>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_bonus_effect"));
            if (DameDedtimePassive.Reconcile(passiveOwned, passiveBonuses) |
                GlobalGlobuleCombat.Reconcile(passiveOwned, passiveBonuses))
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey,
                    "ywp_user_youkai_bonus_effect", passiveBonuses.ToString());

            //Construct response
            CommonLoginResponse res = new CommonLoginResponse();
            if (DataManager.Logic.DataManager.IsWibWob)
            {
                res = new DataClasses.WibWob.LoginResponse();
            }
            else res = new DataClasses.Puni.LoginResponse();

            //var userYokai = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai"));
            //var userSkill = new TableParser<YwpUserYoukaiSkill>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_skill"));
            //var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_bonus_effect"));
            //var userDict = new TableParser<YwpUserDictionary>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_dictionary"));
            //await YoukaiManager.AddYoukai(userYokai, 2281000, userSkill, userBonus, deserialized.Gdkey);
            //DictionaryManager.EditDictionary(ref userDict, 2281000, true, true);
            //userYokai.Items.FirstOrDefault(x => x.YoukaiId == 2281000).Level = 32;


            //await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_youkai", userYokai.ToString());
            //await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_youkai_skill", userSkill.ToString());
            //await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_youkai_bonus_effect", userBonus.ToString());
            //await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_dictionary", userDict.ToString());
            await res.ConstructAsync(deserialized!.Gdkey!);
            //Get the user tables
            var resdict = (await res.ToDictionary())!;            
            //for now for testing just add puni login tables, similar anyway
            await GeneralUtils.AddTablesToResponse(Consts.LOGIN_TABLES_PUNI,resdict!,true,deserialized!.Gdkey!);

            // Application 11 is the native WebView slot reused for Yo-kai
            // Circles. Older/restored saves can be missing that row entirely,
            // so make it available at login without requiring an APK change.
            var userMenu = new TableParser<YwpUserMenufunc>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey!,
                    "ywp_user_menufunc"));
            var circleApps = userMenu.Items.Where(app => app.AppId == 11).ToList();
            var circleMenuChanged = false;
            if (circleApps.Count == 0)
            {
                userMenu.Items.Add(new YwpUserMenufunc
                {
                    AppId = 11,
                    AppFlg = 1,
                });
                circleMenuChanged = true;
            }
            else
            {
                var circleApp = circleApps[0];
                if (circleApp.AppFlg != 1)
                {
                    circleApp.AppFlg = 1;
                    circleMenuChanged = true;
                }

                // Old SQL tests could leave duplicate rows for application 11.
                // Keep one unlocked row so the native menu can place the icon.
                foreach (var duplicate in circleApps.Skip(1))
                {
                    userMenu.Items.Remove(duplicate);
                    circleMenuChanged = true;
                }
            }

            if (circleMenuChanged)
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Gdkey!,
                    "ywp_user_menufunc",
                    userMenu.ToString());
            }
            resdict["ywp_user_menufunc"] = userMenu.ToString();

            // Presets share the existing deck table. The active team stays first
            // for the legacy deck editor and battle handlers.
            var presetDecks = new TableParser<YwpUserYoukaiDeck>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey!, "ywp_user_youkai_deck"));
            if (DeckPresets.EnsureSlots(presetDecks.Items))
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Gdkey!, "ywp_user_youkai_deck", presetDecks.ToString());
            resdict["ywp_user_youkai_deck"] = presetDecks.ToString();

            // Repair stale mission notifications from older saves. The client
            // uses NewStatus for the red Missions badge, so it must be cleared
            // when no visible mission reward can actually be claimed.
            await using var missionLease = await BattleSessionManager.AcquireAsync(deserialized.Gdkey!);
            var userMission = new TableParser<YwpUserMission>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey!,
                    "ywp_user_mission"));
            string priorMissions = userMission.ToString();
            MuseumMissionData.EnsureUserMissions(userMission);
            MuseumMissionData.RefreshStars(userMission, userStage);
            await GlobalGlobuleProgress.RefreshAsync(deserialized.Gdkey!, userMission);
            MissionManager.HidePausedEventMissions(userMission);
            bool missionStateChanged = MissionManager.ClearNewStatusWhenNothingIsClaimable(userMission) ||
                priorMissions != userMission.ToString();
            if (missionStateChanged)
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Gdkey!,
                    "ywp_user_mission",
                    userMission.ToString());
            }
            resdict["ywp_user_mission"] = userMission.ToString();

            var userIconBudge = new TableParser.Logic.TableParser(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Gdkey!,
                    "ywp_user_icon_budge"));
            if (MissionManager.UpdateMissionIconBadge(
                    userMission,
                    userIconBudge))
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Gdkey!,
                    "ywp_user_icon_budge",
                    userIconBudge.ToString());
            }
            resdict["ywp_user_icon_budge"] = userIconBudge.ToString();

            resdict["ywp_user_map"] = ScrambleRuntimeFeature.VisibleUserMaps(userMap.ToString());
            resdict["ywp_user_stage"] = GlobalGlobuleEvent.VisibleUserStages(userStage.ToString());
            resdict["ywp_user_event"] = UserEventWire.FromRows(userEvent.Items);
            if (DataManager.Logic.DataManager.IsWibWob)
                resdict["ywp_mst_event"] = JArray.Parse(ScrambleRuntimeFeature.PublicMasterJson("ywp_mst_event",
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_event"]));
            //Set last login time to now
            acc.LastLoginTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(resdict));
            ctx.Response.Headers.ContentType = "application/json";
            await ctx.Response.WriteAsync(encryptedRes);

        }
    }
}
