using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class HitodamaSendAllRankingRow
    {
        private const string FriendRankingTable = "ywp_user_friend_rank";

        public static async Task AddToResponseAsync(
            Dictionary<string, object?> response,
            string gdkey)
        {
            if (!response.TryGetValue(FriendRankingTable, out object? rawRanking) ||
                rawRanking == null)
            {
                return;
            }

            List<FriendRankEntry> ranking;
            try
            {
                ranking = rawRanking is JToken token
                    ? token.ToObject<List<FriendRankEntry>>() ?? []
                    : JsonConvert.DeserializeObject<List<FriendRankEntry>>(
                        JsonConvert.SerializeObject(rawRanking)) ?? [];
            }
            catch
            {
                return;
            }

            ranking.RemoveAll(entry => string.Equals(
                entry.UserId,
                HitodamaGiftManager.SendAllTargetUserId,
                StringComparison.Ordinal));

            var friends = await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<List<FriendEntry>>(gdkey, "ywp_user_friend") ?? [];
            var actualFriends = friends
                .Where(friend => !string.IsNullOrWhiteSpace(friend.UserId))
                .GroupBy(friend => friend.UserId, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList();

            if (actualFriends.Count == 0)
            {
                response[FriendRankingTable] = ranking;
                return;
            }

            bool canSend = actualFriends.Any(friend => friend.HitodamaSendFlg == 0);

            // This is an action row, not a ranked player. Keep its identity
            // fields empty and insert it before rank 1 without touching any
            // of the real players' ranks.
            ranking.Insert(0, new FriendRankEntry
            {
                IconId = 0,
                PlayerName = canSend ? "Send All Spirits" : "All Spirits Sent",
                TitleId = 0,
                GetStar = 0,
                UserId = HitodamaGiftManager.SendAllTargetUserId,
                DicCnt = 0,
                Score = 0,
                YoukaiId = 0,
                HitodamaSendFlg = canSend ? 0 : 1,
                OnedariSendFlg = 1,
                Rank = 0,
                Self = 0
            });

            response[FriendRankingTable] = ranking;
        }
    }
}
