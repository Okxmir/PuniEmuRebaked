using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Requests.UserInfoRefresh.DataClasses;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Text;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Buffers;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.UserInfoRefresh.Logic
{
    public class UserInfoRefreshHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<UserInfoRefreshRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";
            // userdata is send by default
            YwpUserData? userData;
            UserInfoRefreshResponse userInfoRefreshResponse;
            try
            {
                bool returnedFromGlobule = await GlobalGlobuleEvent.ReturnAccountToStoryAsync(deserialized.Level5UserID);
                userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data");
                userInfoRefreshResponse = new UserInfoRefreshResponse(userData!);
                // Convert struct into dict (because the response can have different number of ywp_user table)
                var userInfoRefreshDict = userInfoRefreshResponse.ToDictionary()
                    .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
                // Native resume reads the wire field, not the DTO property name.
                userInfoRefreshDict["ywp_user_data"] = userData;
                var requested = deserialized.RequestedTab ?? [];
                // add requested table in the response
                foreach (var item in requested)
                {
                    if (StageFriendData.IsDerivedTable(item) || item is "UserData" or "ywp_user_data") continue;
                    try
                    {
                        var tempTable = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<object>(deserialized.Level5UserID, item);
                        userInfoRefreshDict[item] = item switch
                        {
                            "ywp_user_map" => ScrambleRuntimeFeature.VisibleUserMaps(tempTable?.ToString()),
                            "ywp_user_stage" => GlobalGlobuleEvent.VisibleUserStages(tempTable?.ToString()),
                            "ywp_user_event" => UserEventWire.FromStored(tempTable),
                            _ => tempTable,
                        };
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(item);
                        Console.WriteLine(ex);
                    }
                }
                await GeneralUtils.AddTablesToResponse(
                    requested.Where(StageFriendData.IsDerivedTable),
                    userInfoRefreshDict, false, deserialized.Level5UserID);
                if (GlobalGlobuleEvent.IsPaused)
                {
                    userInfoRefreshDict["ywp_mst_event"] = JArray.Parse(ScrambleRuntimeFeature.PublicMasterJson("ywp_mst_event",
                        DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_event"]));
                    if (returnedFromGlobule || requested.Contains("ywp_user_mission") || requested.Contains("ywp_user_icon_budge"))
                    {
                        var missions = new TableParser<YwpUserMission>(await UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_mission"));
                        GlobalGlobuleProgress.HideRetiredMissions(missions);
                        var badges = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager
                            .GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_icon_budge"));
                        MissionManager.UpdateMissionIconBadge(missions, badges);
                        userInfoRefreshDict["ywp_user_mission"] = missions.ToString();
                        userInfoRefreshDict["ywp_user_icon_budge"] = badges.ToString();
                    }
                }
                var marshalledResponse = JsonConvert.SerializeObject(userInfoRefreshDict);
                var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
                await ctx.Response.WriteAsync(encryptedResponse);
            }
            catch
            {
                var errorResponse = new MsgBoxResponse("This account doesn't exist", "Authentication Error");
                var marshalledErrorResponse = JsonConvert.SerializeObject(errorResponse);
                var encryptedErrorResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledErrorResponse);
                await ctx.Response.WriteAsync(encryptedErrorResponse);

            
            }
        }
    }
}
