using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.InitGacha.DataClasses;
using System.Buffers;
using System.ComponentModel;
using System.IO;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public class FriendEntry
    {
        [JsonProperty("userId")]
        public string? UserId { get; set; }
        [JsonProperty("playerName")]
        public string? PlayerName { get; set; }
        [JsonProperty("iconId")]
        public int IconId { get; set; }
        [JsonProperty("titleId")]
        public int TitleId { get; set; }
        [JsonProperty("youkaiId")]
        public long YoukaiId { get; set; }
        [JsonProperty("lastPlayDtSentence")]
        public string? LastPlayDtSentence { get; set; }
        [JsonProperty("hitodamaSendFlg")]
        public int HitodamaSendFlg { get; set; }
        [JsonProperty("onedariSendFlg")]
        public int OnedariSendFlg { get; set; }
        [JsonProperty("mapLockSendFlg")]
        public int MapLockSendFlg { get; set; }
        [JsonProperty("characterId")]
        public string? CharacterId { get; set; }
        [JsonProperty("lastPlayDt")]
        public string? LastPlayDt { get; set; }
    }
    public class GenerateFriendData
    {
        public static string GetTimeDifferenceString(string stringDate)
        {
            DateTime givenDate = DateTime.ParseExact(stringDate, "yyyy-MM-dd HH:mm:ss", null);
            TimeSpan diff = DateTime.Now - givenDate;

            if (diff.TotalMinutes < 60)
            {
                return $"+{(int)diff.TotalMinutes} mins";
            }
            else if (diff.TotalHours < 24)
            {
                return $"+{(int)diff.TotalHours} hrs";
            }
            else
            {
                int days = (int)diff.TotalDays;
                if (days > 10)
                    days = 10;
                return $"+{days} days";
            }
        }

        public static async Task SyncFriendRankingTables(string gdkey)
        {
            await HitodamaGiftManager.RefreshSendFlagsAsync(gdkey);

            var me = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(
                gdkey, "ywp_user_data");
            if (me == null || string.IsNullOrEmpty(me.UserID))
            {
                return;
            }

            var friends = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendEntry>>(
                gdkey, "ywp_user_friend") ?? [];
            var oldStarRank = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                gdkey, "ywp_user_friend_star_rank") ?? [];
            var oldScoreRank = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                gdkey, "ywp_user_friend_rank") ?? [];
            var oldDictionaryRank = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                gdkey, "ywp_user_friend_dictionary_rank") ?? [];

            var starRank = new List<FriendRankEntry>();
            var scoreRank = new List<FriendRankEntry>();
            var dictionaryRank = new List<FriendRankEntry>();

            starRank.Add(CreateRankEntry(
                me,
                oldStarRank.FirstOrDefault(x => x.Self == 1 || x.UserId == me.UserID),
                1,
                1,
                1));
            scoreRank.Add(CreateRankEntry(
                me,
                oldScoreRank.FirstOrDefault(x => x.Self == 1 || x.UserId == me.UserID),
                1,
                1,
                1));
            dictionaryRank.Add(CreateRankEntry(
                me,
                oldDictionaryRank.FirstOrDefault(x => x.Self == 1 || x.UserId == me.UserID),
                1,
                1,
                1));

            scoreRank[0].Score = await GetBestScore(gdkey, scoreRank[0].Score);

            foreach (var friend in friends
                         .Where(x => !string.IsNullOrEmpty(x.UserId))
                         .GroupBy(x => x.UserId)
                         .Select(x => x.First()))
            {
                string friendGdkey =
                    await UserDataManager.Logic.UserDataManager.GetGdkeyFromUserId(friend.UserId!);
                if (string.IsNullOrEmpty(friendGdkey))
                {
                    continue;
                }

                var friendData =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(
                        friendGdkey, "ywp_user_data");
                if (friendData == null)
                {
                    continue;
                }

                await ScoreAttackSeasonManager.EnsureCurrentPeriodAsync(friendGdkey);

                var friendStarRank =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                        friendGdkey, "ywp_user_friend_star_rank") ?? [];
                var friendScoreRank =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                        friendGdkey, "ywp_user_friend_rank") ?? [];
                var friendDictionaryRank =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                        friendGdkey, "ywp_user_friend_dictionary_rank") ?? [];

                var starStats = friendStarRank.FirstOrDefault(x =>
                                    x.Self == 1 || x.UserId == friendData.UserID) ??
                                oldStarRank.FirstOrDefault(x => x.UserId == friendData.UserID);
                var scoreStats = friendScoreRank.FirstOrDefault(x =>
                                     x.Self == 1 || x.UserId == friendData.UserID) ??
                                 oldScoreRank.FirstOrDefault(x => x.UserId == friendData.UserID);
                var dictionaryStats = friendDictionaryRank.FirstOrDefault(x =>
                                          x.Self == 1 || x.UserId == friendData.UserID) ??
                                      oldDictionaryRank.FirstOrDefault(x =>
                                          x.UserId == friendData.UserID);

                starRank.Add(CreateRankEntry(
                    friendData,
                    starStats,
                    0,
                    friend.HitodamaSendFlg,
                    friend.OnedariSendFlg));
                var scoreEntry = CreateRankEntry(
                    friendData,
                    scoreStats,
                    0,
                    friend.HitodamaSendFlg,
                    friend.OnedariSendFlg);
                scoreEntry.Score = await GetBestScore(friendGdkey, scoreEntry.Score);
                scoreRank.Add(scoreEntry);
                dictionaryRank.Add(CreateRankEntry(
                    friendData,
                    dictionaryStats,
                    0,
                    friend.HitodamaSendFlg,
                    friend.OnedariSendFlg));
            }

            RankEntries(starRank, x => x.GetStar);
            RankEntries(scoreRank, x => x.Score);
            RankEntries(dictionaryRank, x => x.DicCnt);

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_friend_star_rank", starRank);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_friend_rank", scoreRank);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_friend_dictionary_rank", dictionaryRank);
        }

        private static FriendRankEntry CreateRankEntry(
            YwpUserData userData,
            FriendRankEntry? stats,
            int self,
            int hitodamaSendFlg,
            int onedariSendFlg)
        {
            return new FriendRankEntry
            {
                IconId = userData.IconID,
                PlayerName = userData.PlayerName,
                TitleId = userData.CharacterTitleID,
                GetStar = stats?.GetStar ?? 0,
                UserId = userData.UserID,
                DicCnt = stats?.DicCnt ?? 0,
                Score = stats?.Score ?? 0,
                YoukaiId = userData.YoukaiId,
                GetStarModiDt = stats?.GetStarModiDt,
                HitodamaSendFlg = hitodamaSendFlg,
                OnedariSendFlg = onedariSendFlg,
                Rank = 1,
                Self = self,
            };
        }

        private static void RankEntries(
            List<FriendRankEntry> entries,
            Func<FriendRankEntry, int> valueSelector)
        {
            var ordered = entries
                .OrderByDescending(valueSelector)
                .ThenByDescending(x => x.Self)
                .ThenBy(x => x.PlayerName)
                .ToList();

            for (int index = 0; index < ordered.Count; index++)
            {
                ordered[index].Rank = index + 1;
            }

            entries.Clear();
            entries.AddRange(ordered);
        }

        private static async Task<int> GetBestScore(string gdkey, int fallback)
        {
            try
            {
                var raw = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    gdkey, "ywp_user_hist_puzzle_weekly");
                if (string.IsNullOrEmpty(raw))
                {
                    return ScoreAttackAntiCheat.IsAcceptedStoredScore(fallback)
                        ? fallback
                        : 0;
                }

                var history = new TableParser.Logic.TableParser(raw);
                if (history.Table.Count <= 3 ||
                    history.Table[3].Length == 0 ||
                    !long.TryParse(history.Table[3][0], out long score))
                {
                    return ScoreAttackAntiCheat.IsAcceptedStoredScore(fallback)
                        ? fallback
                        : 0;
                }

                return ScoreAttackAntiCheat.IsAcceptedStoredScore(score)
                    ? (int)Math.Clamp(score, 0, int.MaxValue)
                    : 0;
            }
            catch
            {
                return ScoreAttackAntiCheat.IsAcceptedStoredScore(fallback)
                    ? fallback
                    : 0;
            }
        }

        public static async Task RefreshYwpUserFriend(string gdkey, int TitleId, int IconId, string PlayerName, long YoukaiId, string LastPlayDt)
        {
            // update friends list
            var me = (await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data"))!;
            var myFriendList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendEntry>>(gdkey, "ywp_user_friend");
            foreach (FriendEntry item in myFriendList!)
            {
                string? targetGdkey = await UserDataManager.Logic.UserDataManager.GetGdkeyFromUserId(item.UserId!);
                if (string.IsNullOrEmpty(targetGdkey)) continue;
                var friendFriendList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendEntry>>(targetGdkey, "ywp_user_friend");
                foreach (FriendEntry item2 in friendFriendList!)
                {
                    if (item2.UserId == me.UserID)
                    {
                        if (TitleId > 0)
                            item2.TitleId = TitleId;
                        if (IconId > 0)
                            item2.IconId = IconId;
                        if (!PlayerName.IsNullOrEmpty())
                            item2.PlayerName = PlayerName;
                        if (YoukaiId > 0)
                            item2.YoukaiId = YoukaiId;
                        if (!LastPlayDt.IsNullOrEmpty())
                            item2.LastPlayDt = LastPlayDt;
                    }
                }
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(targetGdkey, "ywp_user_friend", friendFriendList!);
            }
        }
        public static async Task RefreshYwpUserFriendRank(string gdkey, int addStars, int mode)
        {
            static void EditElement(FriendRankEntry element, int addStars, YwpUserData userData)
            {
                element.TitleId = userData.CharacterTitleID;
                element.PlayerName = userData.PlayerName;
                element.IconId = userData.IconID;
                if (addStars > 0)
                {
                    element.GetStarModiDt = new ModiDt(DateTime.Now);
                    element.GetStar += addStars;
                }
            }
            // update friends rank list
            var me = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data");
            string table;
            if (mode == 0)
                table = "ywp_user_friend_star_rank";
            else if (mode == 1)
                table = "ywp_user_friend_rank";
            else
                throw new Exception();

            if (me == null || string.IsNullOrEmpty(me.UserID))
            {
                return;
            }

            var myFriendRankList =
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                    gdkey, table) ?? [];
            var selfEntry = myFriendRankList.FirstOrDefault(x =>
                x.Self == 1 || x.UserId == me.UserID);
            if (selfEntry != null)
            {
                EditElement(selfEntry, addStars, me);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey, table, myFriendRankList);
            }

            // Only propagate the update to players in the canonical friend list.
            // Ranking tables are cached views and may contain stale rows.
            var actualFriends =
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendEntry>>(
                    gdkey, "ywp_user_friend") ?? [];
            foreach (var friend in actualFriends
                         .Where(x => !string.IsNullOrEmpty(x.UserId))
                         .GroupBy(x => x.UserId)
                         .Select(x => x.First()))
            {
                string targetGdkey =
                    await UserDataManager.Logic.UserDataManager.GetGdkeyFromUserId(friend.UserId!);
                if (string.IsNullOrEmpty(targetGdkey))
                {
                    continue;
                }

                var targetRankList =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<FriendRankEntry>>(
                        targetGdkey, table) ?? [];
                var myEntry = targetRankList.FirstOrDefault(x => x.UserId == me.UserID);
                if (myEntry != null)
                {
                    EditElement(myEntry, addStars, me);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        targetGdkey, table, targetRankList);
                }
            }
        }
    }
}
