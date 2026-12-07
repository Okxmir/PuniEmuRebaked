using Newtonsoft.Json;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.Watch.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.Server.GameServer.Logic;
namespace Puniemu.Src.Server.GameServer.Requests.Watch.InitWatch.Logic
{
    public class InitWatchHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<CommonRequest>(requestJsonString!);
            var userWatch = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<YwpUserWatch>>(
                deserialized.Level5UserID!, "ywp_user_watch") ?? [];
            var userItems = new TableParser.Logic.TableParser<TableParser.DataClasses.YwpUserItem>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Level5UserID!, "ywp_user_item"));

            bool watchListChanged =
                WatchCraftingManager.NormalizeUserWatches(userWatch);
            watchListChanged |=
                WatchCraftingManager.EnsureAdditionalCraftableWatches(userWatch);
            bool craftStatusChanged =
                WatchCraftingManager.RefreshCraftStatuses(userWatch, userItems);

            if (watchListChanged || craftStatusChanged)
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Level5UserID!, "ywp_user_watch", userWatch);
            }

            var res = new CommonWatchResponse()
            {
                YwpUserData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data"),
                YwpUserWatch = userWatch
            };

            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(res)));
        }
    }
}
