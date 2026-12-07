using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.Watch.DataClasses;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.Requests.Watch.UpdateWatchReadFlg.DataClasses;
namespace Puniemu.Src.Server.GameServer.Requests.Watch.UpdateWatchReadFlg.Logic
{
    public class UpdateWatchReadFlgHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<UpdateWatchReadFlgRequest>(requestJsonString!);


            var userWatch = await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<List<YwpUserWatch>>(
                    deserialized.Level5UserID,
                    "ywp_user_watch") ?? [];
            var watchItems = userWatch
                .Where(x => x.WatchID == deserialized.WatchID)
                .ToList();
            if (watchItems.Count == 0)
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(new MsgBoxResponse("Watch not found", "Error"))));
                return;
            }

            foreach (YwpUserWatch watchItem in watchItems)
            {
                watchItem.ReadFlag = 1;
            }

            WatchCraftingManager.NormalizeUserWatches(userWatch);
            var res = new CommonWatchResponse()
            {
                YwpUserData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data"),
                YwpUserWatch = userWatch
            };
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_watch", userWatch);
            await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                deserialized.Level5UserID);
            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(res)));
        }
    }
}
