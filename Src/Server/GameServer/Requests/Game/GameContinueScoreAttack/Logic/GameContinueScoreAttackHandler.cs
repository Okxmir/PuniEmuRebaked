using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.GameContinueScoreAttack.DataClasses;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Collections.Concurrent;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.GameContinueScoreAttack.Logic
{
    public static class GameContinueScoreAttackHandler
    {
        private const int MaximumContinues = 2;
        private static readonly int[] ContinuePrices = [300, 500];
        private static readonly ConcurrentDictionary<string, SemaphoreSlim>
            ContinueLocks = new();

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            ctx.Request.EnableBuffering();

            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encryptedRequest =
                Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            var requestJson =
                NHNCrypt.Logic.NHNCrypt.DecryptRequest(encryptedRequest);
            var request =
                JsonConvert.DeserializeObject<GameContinueScoreAttackRequest>(
                    requestJson!);

            if (request == null ||
                string.IsNullOrWhiteSpace(request.Level5UserId))
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            var gdkey = request.Level5UserId;
            var sessionRequestId =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(gdkey, "ywp_user_requestid");

            await using var battleSession =
                await BattleSessionManager.AcquireAsync(gdkey);

            string? requestedSessionId =
                string.IsNullOrWhiteSpace(request.RequestId)
                    ? sessionRequestId
                    : request.RequestId;
            bool isRegisteredSession =
                !string.IsNullOrWhiteSpace(requestedSessionId) &&
                battleSession.IsActive(
                    requestedSessionId,
                    BattleSessionManager.ScoreAttackBattle);
            bool isLegacySession =
                !string.IsNullOrWhiteSpace(requestedSessionId) &&
                requestedSessionId == sessionRequestId;

            // Some client builds omit requestId here. When it is present it
            // must match the active Score Attack session.
            if (!isRegisteredSession && !isLegacySession)
            {
                await SendMessageAsync(
                    ctx,
                    "This Score Attack session is no longer active.",
                    "Invalid session");
                return;
            }

            sessionRequestId = requestedSessionId!;

            var continueLock = ContinueLocks.GetOrAdd(
                $"{gdkey}:{sessionRequestId}", _ => new SemaphoreSlim(1, 1));
            await continueLock.WaitAsync();

            try
            {
                var counterKey = $"sa_continues_{sessionRequestId}";
                var continueCount =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<int>(gdkey, counterKey);

                if (continueCount >= MaximumContinues)
                {
                    await SendMessageAsync(
                        ctx,
                        "You have already used both continues.",
                        "No continues remaining");
                    return;
                }

                var price = ContinuePrices[continueCount];
                var userData =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<YwpUserData>(
                            gdkey, "ywp_user_data");

                if (userData == null)
                {
                    await GeneralUtils.SendBadRequest(ctx);
                    return;
                }

                if (userData.YMoney < price)
                {
                    await SendMessageAsync(
                        ctx,
                        $"You need {price} Y-Money to continue.",
                        "Not enough Y-Money");
                    return;
                }

                userData.YMoney -= price;
                continueCount++;

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey, "ywp_user_data", userData);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey, counterKey, continueCount);

                var iconBudge =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<string>(
                            gdkey, "ywp_user_icon_budge") ?? "";
                var response = new GameContinueScoreAttackResponse(
                    userData, iconBudge);

                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(response)));

                Console.WriteLine(
                    $"[GameContinueScoreAttack] User {gdkey} used continue " +
                    $"{continueCount}/{MaximumContinues} for {price} Y-Money.");
            }
            finally
            {
                continueLock.Release();
            }
        }

        private static async Task SendMessageAsync(
            HttpContext ctx,
            string message,
            string title)
        {
            await ctx.Response.WriteAsync(
                NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(
                        new MsgBoxResponse(message, title))));
        }
    }
}
