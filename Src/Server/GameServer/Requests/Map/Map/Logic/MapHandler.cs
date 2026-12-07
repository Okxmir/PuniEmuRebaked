using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.Map.Map.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.MapUnLock.DataClasses;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Buffers;
using System.Text;
namespace Puniemu.Src.Server.GameServer.Requests.Map.Map.Logic
{
    public class MapHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<CommonRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";
            if (deserialized == null || string.IsNullOrWhiteSpace(deserialized.Level5UserID))
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            await using var eventLease = GlobalGlobuleEvent.Enabled
                ? await BattleSessionManager.AcquireAsync(deserialized.Level5UserID) : null;
            await HalloweenRetirement.ApplyAsync(deserialized.Level5UserID);

            var res = new MapResponse();
            await GlobalGlobuleEvent.ReturnAccountToStoryAsync(deserialized.Level5UserID);
            res.UserData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data");
            res.YwpUserMap = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_map");
            res.YwpUserStage = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_stage");
            // Reconcile at the moment Mirapo is opened, including existing saves
            // that cleared 30-8 before the interior was released.
            var userMaps = new TableParser<YwpUserMap>(res.YwpUserMap);
            var userStages = new TableParser<YwpUserStage>(res.YwpUserStage);
            ManorInteriorMapData.EnsureUnlocked(userMaps, userStages);
            TerrorEventData.EnsureUnlocked(userMaps, userStages);
            GlobalGlobuleEvent.EnsureMap(userMaps, userStages);
            var mapsAfter = userMaps.ToString();
            var stagesAfter = userStages.ToString();
            if (mapsAfter != res.YwpUserMap)
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_map", mapsAfter);
            if (stagesAfter != res.YwpUserStage)
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_stage", stagesAfter);
            res.YwpUserMap = ScrambleRuntimeFeature.VisibleUserMaps(mapsAfter);
            res.YwpUserStage = GlobalGlobuleEvent.VisibleUserStages(stagesAfter);
            var mstMapDict = JsonConvert.DeserializeObject<Dictionary<string, object>>(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_map"]
            );
            res.YwpMstMap = ((JArray)mstMapDict["data"])
                .Where(m => ManorInteriorMapData.IsVisibleInMapList(m.Value<long>("mapId"), userStages))
                .OrderBy(m => m.Value<int>("sort"))
                .Select(m => (object)m).ToList();
            res.YwpMstEvent = JsonConvert.DeserializeObject<List<object>>(
                ScrambleRuntimeFeature.PublicMasterJson("ywp_mst_event",
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_event"]));

            var stageFriends = await StageFriendData.BuildAsync(deserialized.Level5UserID);
            res.FriendStages = stageFriends.FriendStages;
            res.StageRanks = stageFriends.Rankings;

            var marshalledResponse = JsonConvert.SerializeObject(res);
            var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
            await ctx.Response.WriteAsync(encryptedResponse);
        }
    }
}
