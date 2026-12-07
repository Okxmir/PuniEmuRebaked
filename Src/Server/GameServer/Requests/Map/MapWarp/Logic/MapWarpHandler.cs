using Newtonsoft.Json;
using Puniemu.Src.UserDataManager;

using Puniemu.Src.Server.GameServer.Requests.MapWarp.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.Logic;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Utils.GeneralUtils;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.Server.GameServer.Logic.Scramble;

namespace Puniemu.Src.Server.GameServer.Requests.MapWarp.Logic
{
    public class MapWarpHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<MapWarpRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";
            await using var eventLease = ScrambleRuntimeBattles.Current is { Masters: not null } || GlobalGlobuleEvent.Enabled
                ? await BattleSessionManager.AcquireAsync(deserialized.Level5UserID) : null;
            ScrambleSave? christmasSave = null;
            if (deserialized.MapId is >= 3901 and <= 3915)
            {
                try
                {
                    var christmas = ScrambleRuntimeBattles.Current
                        ?? throw new ScrambleException("Christmas Scramble Battle is not currently open.");
                    christmasSave = await christmas.RequireMapAsync(deserialized.Level5UserID,
                        checked((int)deserialized.MapId), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                }
                catch (ScrambleException error)
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(error.Message, "Christmas Scramble Battle"))));
                    return;
                }
            }
            if (HalloweenRetirement.IsMap(deserialized.MapId))
            {
                await HalloweenRetirement.RejectAsync(ctx);
                return;
            }

            if (HospitalMapData.IsUnavailableMap(deserialized.MapId))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(new MsgBoxResponse(
                        "The hospital is currently unavailable.", "Map unavailable"))));
                return;
            }

            if (!MysteryWayAccess.IsEnabled &&
                MysteryWayAccess.IsMysteryWayMap(deserialized.MapId))
            {
                var unavailableEvent = new MsgBoxResponse(
                    "Mystery Way is currently unavailable.",
                    "Event unavailable");
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(unavailableEvent)));
                return;
            }

            if (!OldMansionAccess.IsEnabled &&
                deserialized.MapId == OldMansionAccess.MapId)
            {
                var unavailableMansion = new MsgBoxResponse(
                    "Old Mansion is currently unavailable.",
                    "Map unavailable");
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(unavailableMansion)));
                return;
            }

            if (!WalnerVillageAccess.IsEnabled &&
                WalnerVillageAccess.IsWalnerVillageMap(deserialized.MapId))
            {
                var unavailableMap = new MsgBoxResponse(
                    "Walner Village is currently unavailable.",
                    "Coming soon!");
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(unavailableMap)));
                return;
            }

            var userTuto = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<TutorialList>(deserialized.Level5UserID, "ywp_user_tutorial_list")!;
            var unavailableMaps = JsonConvert.DeserializeObject<List<int>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["unavailable_maps"]) ?? new List<int>();
            var addTutoMaps = JsonConvert.DeserializeObject<Dictionary<int, List<TutorialEntry>>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["map_add_tutorial"]) ?? new Dictionary<int, List<TutorialEntry>>();
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data")!;
            var userStage = new TableParser.Logic.TableParser<YwpUserStage>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_stage")!);
            var userMap = new TableParser.Logic.TableParser<YwpUserMap>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_map")!);

            if (deserialized.MapId == GlobalGlobuleCatalog.MapId)
            {
                if (!GlobalGlobuleEvent.Enabled)
                {
                    // A client still on the retired map may use the old shortcut
                    // while resuming. Send it through the real Springdale warp.
                    if (userData != null && userData.CurrentStageID / 1000 == GlobalGlobuleCatalog.MapId)
                        deserialized.MapId = 1001;
                    else
                    {
                        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                            JsonConvert.SerializeObject(new MsgBoxResponse("Global Globule has ended.", "Event unavailable"))));
                        return;
                    }
                }
            }

            if (TerrorEventData.IsEventMap(deserialized.MapId))
            {
                if (!TerrorEventData.IsUnlocked(deserialized.MapId, userStage))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Defeat the boss of the previous Terror Time map first.", "Map is locked"))));
                    return;
                }
                TerrorEventData.EnsureUnlocked(userMap, userStage);
            }

            if (deserialized.MapId == OrcanosMLairData.MapId)
            {
                if (!OrcanosMLairData.IsUnlocked(userStage))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse("Reach Ultra Orcanos first.", "Map is locked"))));
                    return;
                }
                OrcanosMLairData.EnsureUnlocked(userMap, userStage);
            }

            if (deserialized.MapId == HospitalMapData.MapId)
            {
                if (!HospitalMapData.IsUnlocked(userStage))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Clear the boss of Yopple HQ first.", "Hospital is locked"))));
                    return;
                }
                HospitalMapData.EnsureUnlocked(userMap, userStage);
            }

            if (deserialized.MapId == MuseumMapData.MapId)
            {
                if (!MuseumMapData.IsUnlocked(userStage))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Clear Stage 135 in Breezy Hills first.", "Museum is locked"))));
                    return;
                }
                MuseumMapData.EnsureUnlocked(userMap, userStage);
            }

            if (deserialized.MapId == ManorInteriorMapData.MapId)
            {
                if (!ManorInteriorMapData.IsUnlocked(userStage))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Clear Stage 30-8 in Old Mansion Path first.", "Old Mansion is locked"))));
                    return;
                }
                ManorInteriorMapData.EnsureUnlocked(userMap, userStage);
            }

            if (deserialized.MapId == OldMansionAccess.MapId)
            {
                var unlockStage = userStage.Items.FirstOrDefault(stage =>
                    stage.StageId == OldMansionAccess.UnlockStageId);
                bool isUnlocked =
                    unlockStage?.StageStatus == 1 ||
                    unlockStage?.NumClear > 0;
                if (!isUnlocked)
                {
                    var lockedMansion = new MsgBoxResponse(
                        "Clear Secret Stage 6 in Blossom Heights first.",
                        "Old Mansion is locked");
                    await ctx.Response.WriteAsync(
                        NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                            JsonConvert.SerializeObject(lockedMansion)));
                    return;
                }
            }

            var mstMapObj = JsonConvert.DeserializeObject<Dictionary<string, object>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_map"]);

            var mstMap = ((Newtonsoft.Json.Linq.JArray)mstMapObj["data"])
                .ToObject<List<YwpMstMap>>()!;
            JObject? christmasMap = christmasSave == null ? null :
                ScrambleRuntimeBattles.Current!.Masters!.Map(checked((int)deserialized.MapId));
            if (christmasMap != null)
            {
                mstMap.RemoveAll(map => map.MapId == deserialized.MapId);
                mstMap.Add(christmasMap.ToObject<YwpMstMap>()!);
            }
            var userMapIdx = userMap.FindIndex([deserialized.MapId.ToString()]);
            var mstMapIdx = mstMap.FindIndex(x => x.MapId == deserialized.MapId);
            if (mstMapIdx == -1)
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(new MsgBoxResponse($"Map doesn't exist", "Error"))));
                return;
            }
            if (unavailableMaps.Contains((int)deserialized.MapId))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(new MsgBoxResponse($"{mstMap[mstMapIdx].MapName}\n is under construction!", "Coming soon!"))));
                return;
            }
            if (userMapIdx == -1)
            {
                MapManager.AddMap(userMap, deserialized.MapId);
                //var errSession = new MsgBoxResponse("Error", "Error");
                //await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerialibizeObject(errSession)));
                //return;
            }
            //Add tutorials from map_add_tutorial
            foreach (var map in addTutoMaps)
            {
                if (map.Key == deserialized.MapId)
                {
                    foreach (var tut in map.Value)
                    {
                        userTuto.EditTutorialFlg(tut.TutorialType, tut.TutorialId, tut.TutorialStatus);
                    }
                }
            }

            //Add stage if doesnt exist
            bool sceneryOnly = TerrorEventData.IsSceneryOnlyMap(deserialized.MapId);
            var stageId = sceneryOnly ? TerrorEventData.ZombieNightNavigationStageId
                : long.Parse(deserialized.MapId.ToString() + "001");
            stageId = MuseumMapData.ArrivalStage(userData.CurrentStageID, deserialized.MapId, stageId, userStage);

            if (!sceneryOnly && userStage.FindIndex([stageId.ToString()]) == -1)
            {
                //Stage status 2 = Need to be unlocked
                var map = mstMap[mstMapIdx];
                int status = 2;
                //needs no unlock
                if (map.NeedYmoney == 0 && map.NeedYoukaiId == 0 && map.NeedYoukaiLevel == 0 && map.NeedFriendPoint == 0)
                {
                    status = 0;
                }
                userStage.Items.Add(new YwpUserStage
                {
                    StageId = stageId,
                    StageStatus = status
                });
            }


            userData.CurrentStageID = checked((int)stageId);



            //event
            /*
            Modified 2001: 3|2001|0 -> 3|2001|1
            Modified 3023: 11|3023|0 -> 11|3023|1
            */





            await GenerateFriendData.RefreshYwpUserFriend(deserialized.Level5UserID, -1, -1, userData!.PlayerName, -1, "");
            var res = new MapWarpResponse(userData!);
            res.TeamEventButtonHiddenFlg =
                ScrambleRuntimeBattles.Current is { Masters: not null } runningChristmas
                    ? (ScrambleRuntimeFeature.IsButtonVisible(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ? 0 : 1)
                    : MysteryWayAccess.EventButtonHiddenFlag;
            var resdict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res))!;

            // stocke la version corrigée dans resdict
            var ywpKeys = new List<string>
            {
                "ywp_mst_event_condition",
                "ywp_user_friend_stage",
                "ywp_user_treasure_series",
                "ywp_user_stage_rank",
                "ywp_user_tutorial_list",
                "ywp_user_raid_boss",
                "ywp_user_event_condition",
                "ywp_user_event",
                "ywp_user_mini_game_map_friend",
                "ywp_user_stage_relation_progress",
                "ywp_user_icon_budge",
                "ywp_user_steal_progress",
                "ywp_user_mini_game_map",
                "ywp_user_score_attack_reward",
                "ywp_user_event_tutorial",
                "ywp_user_event_ranking_reward",
                "ywp_mst_event"
            };
            List<Dictionary<string, object>> maps = new();
            var raw = DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_map"]!;
            var dict = JsonConvert.DeserializeObject<Dictionary<string, object>>(raw)!;
            var data = (JArray)dict["data"]!;
            var maps_list = data.ToObject<List<Dictionary<string, object>>>()!;
            if (christmasMap != null)
            {
                maps_list.RemoveAll(map => Convert.ToInt64(map["mapId"]) == deserialized.MapId);
                maps_list.Add(christmasMap.ToObject<Dictionary<string, object>>()!);
            }

            foreach (Dictionary<string, object> map in maps_list)
            {
                if ((long)map["mapId"] == deserialized.MapId)
                {
                    maps.Add(map);
                }
            }
            if (maps.IsNullOrEmpty())
            {
                var errSession = new MsgBoxResponse("Error", "Error");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }
            resdict["ywp_mst_map"] = maps;
            var compiledUserStage = userStage.ToString();
            resdict!["ywp_user_stage"] = GlobalGlobuleEvent.VisibleUserStages(compiledUserStage);
            resdict!["ywp_user_map"] = userMap.ToString();
            resdict["ywp_user_tutorial_list"] = userTuto!;
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_data", userData);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_tutorial_list", userTuto);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_stage", compiledUserStage);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_map", resdict!["ywp_user_map"]);
            await GeneralUtils.AddTablesToResponse(ywpKeys, resdict!, true, deserialized!.Level5UserID!);
            resdict["ywp_user_map"] = ScrambleRuntimeFeature.VisibleUserMaps(userMap.ToString());
            if (ScrambleRuntimeBattles.Current is { Masters: { } christmasMasters })
            {
                foreach (var property in christmasMasters.Tables(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Properties())
                    if (property.Name != "ywp_mst_map") resdict[property.Name] = property.Value;
                if (christmasSave != null)
                    resdict["ywp_user_map"] = christmasMasters.VisibleUserMaps(userMap.ToString(), christmasSave,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            var marshalledResponse = JsonConvert.SerializeObject(resdict);
            var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
            await ctx.Response.WriteAsync(encryptedResponse);
        }
    }
}
