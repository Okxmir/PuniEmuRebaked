using Newtonsoft.Json;
using Puniemu.Src.UserDataManager;

using Puniemu.Src.Server.GameServer.Requests.UserStageRanking.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using System.Text;
using System.Buffers;

namespace Puniemu.Src.Server.GameServer.Requests.UserStageRanking.Logic
{
    public class UserStageRankingHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<UserStageRankingRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";
            var stageFriends = await StageFriendData.BuildAsync(
                deserialized.Level5UserID, deserialized.StageID, singleStage: true);
            var updateProfileResponse = new UserStageRankingResponse(stageFriends.Rankings);
            var marshalledResponse = JsonConvert.SerializeObject(updateProfileResponse);
            var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
            await ctx.Response.WriteAsync(encryptedResponse);
        }
    }
}
