using System.Buffers;
using System.Text;
using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.PresentHitodama.DataClasses;
using Puniemu.Src.Utils.GeneralUtils;

namespace Puniemu.Src.Server.GameServer.Requests.PresentHitodama.Logic
{
    public static class PresentHitodamaHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            await HandleCoreAsync(ctx, false);
        }

        public static async Task HandleAllAsync(HttpContext ctx)
        {
            await HandleCoreAsync(ctx, true);
        }

        private static async Task HandleCoreAsync(HttpContext ctx, bool forceSendAll)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            string encryptedRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            string? requestJson = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encryptedRequest);
            var request = JsonConvert.DeserializeObject<PresentHitodamaRequest>(requestJson!);
            var response = new PresentHitodamaResponse { ResponseCode = 1 };

            bool sendAll = forceSendAll ||
                           string.Equals(
                               request?.TargetUserId,
                               HitodamaGiftManager.SendAllTargetUserId,
                               StringComparison.Ordinal);

            if (request == null ||
                string.IsNullOrEmpty(request.Level5UserID) ||
                (!sendAll &&
                 string.IsNullOrEmpty(request.TargetUserId) &&
                 string.IsNullOrEmpty(request.RankTarget)))
            {
                await WriteResponseAsync(ctx, response, null);
                return;
            }

            if (sendAll)
            {
                int sentCount = await HitodamaGiftManager.TrySendAllAsync(
                    request.Level5UserID);

                if (sentCount > 0)
                {
                    await MissionManager.UpdateProgress(
                        request.Level5UserID,
                        MissionType.SendTotalSpirits,
                        sentCount);
                }

                await GenerateFriendData.SyncFriendRankingTables(request.Level5UserID);
                await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                    request.Level5UserID);

                response.ResponseCode = 0;
                response.SentCount = sentCount;
                await WriteResponseAsync(ctx, response, request.Level5UserID);
                return;
            }

            string? targetUserId = await ResolveTargetUserIdAsync(
                request.Level5UserID,
                request.TargetUserId,
                request.RankTarget);
            if (string.IsNullOrEmpty(targetUserId))
            {
                await WriteResponseAsync(ctx, response, null);
                return;
            }

            bool sent = await HitodamaGiftManager.TrySendAsync(
                request.Level5UserID, targetUserId);
            if (!sent)
            {
                await WriteResponseAsync(ctx, response, null);
                return;
            }

            await MissionManager.UpdateProgress(
                request.Level5UserID,
                MissionType.SendTotalSpirits,
                1);
            await GenerateFriendData.SyncFriendRankingTables(request.Level5UserID);
            await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                request.Level5UserID);

            response.ResponseCode = 0;
            response.SentCount = 1;
            await WriteResponseAsync(ctx, response, request.Level5UserID);
        }

        private static async Task WriteResponseAsync(
            HttpContext ctx,
            PresentHitodamaResponse response,
            string? gdkey)
        {
            var responseDictionary =
                JsonConvert.DeserializeObject<Dictionary<string, object?>>(
                    JsonConvert.SerializeObject(response))!;

            if (!string.IsNullOrEmpty(gdkey))
            {
                await GeneralUtils.AddTablesToResponse(
                    new[]
                    {
                        "ywp_user_friend",
                        "ywp_user_friend_rank",
                        "ywp_user_friend_star_rank",
                        "ywp_user_friend_dictionary_rank",
                        "ywp_user_mission"
                    },
                    responseDictionary,
                    false,
                    gdkey);
                await HitodamaSendAllRankingRow.AddToResponseAsync(
                    responseDictionary,
                    gdkey);
            }

            ctx.Response.ContentType = "application/json";
            string encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                JsonConvert.SerializeObject(responseDictionary));
            await ctx.Response.WriteAsync(encryptedResponse);
        }

        private static async Task<string?> ResolveTargetUserIdAsync(
            string gdkey,
            string? targetUserId,
            string? rankTarget)
        {
            var friends = await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<List<Puniemu.Src.Server.GameServer.DataClasses.FriendEntry>>(
                    gdkey, "ywp_user_friend") ?? [];

            // Normal friend rankings send the selected account in targetUserId.
            var directFriend = friends.FirstOrDefault(friend =>
                friend.UserId == targetUserId);
            if (!string.IsNullOrEmpty(directFriend?.UserId))
            {
                return directFriend.UserId;
            }

            // Event rankings use rankTarget instead of targetUserId.
            if (!int.TryParse(rankTarget, out int displayedRank))
            {
                return null;
            }

            string[] rankTables =
            [
                "ywp_user_friend_rank",
                "ywp_user_friend_star_rank",
                "ywp_user_friend_dictionary_rank"
            ];

            var friendIds = friends
                .Where(friend => !string.IsNullOrEmpty(friend.UserId))
                .Select(friend => friend.UserId!)
                .ToHashSet(StringComparer.Ordinal);

            foreach (string table in rankTables.Distinct())
            {
                var ranks = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<FriendRankEntry>>(gdkey, table) ?? [];
                var target = ranks.FirstOrDefault(entry =>
                    entry.Self == 0 &&
                    entry.Rank == displayedRank &&
                    !string.IsNullOrEmpty(entry.UserId) &&
                    friendIds.Contains(entry.UserId));
                if (!string.IsNullOrEmpty(target?.UserId))
                {
                    return target.UserId;
                }
            }

            return null;
        }
    }
}
