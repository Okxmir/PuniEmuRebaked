using Newtonsoft.Json;
using Puniemu.Src.UserDataManager;

using Puniemu.Src.Server.GameServer.Requests.GameContinue.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using System.Text;
using System.Buffers;

namespace Puniemu.Src.Server.GameServer.Requests.GameContinue.Logic
{
    public class GameContinueHandler
    {
        //Puni puni now have a new profile system (with plate, effect and codename) but for some reason in the private server it's always the old app
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<GameContinueRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";
            if (HalloweenRetirement.IsStage(deserialized.StageId ?? 0))
            {
                await HalloweenRetirement.RejectAsync(ctx);
                return;
            }
            var payment = await BattleSessionManager.PayNormalContinueAsync(
                deserialized.Level5UserID, deserialized.RequestID, deserialized.StageId);
            if (payment.Error != null)
            {
                var res = new MsgBoxResponse(payment.Error, "Cannot continue");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(res)));
            }
            else
            {
                var renameResponse = new GameContinueResponse(payment.Data!);
                var marshalledResponse = JsonConvert.SerializeObject(renameResponse);
                var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
                await ctx.Response.WriteAsync(encryptedResponse);
            }
        }
    }
}
