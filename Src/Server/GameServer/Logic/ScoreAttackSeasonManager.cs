using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.UserDataManager.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Keeps the Score Attack clock and weekly rollover in one place.
    /// The rollover is deliberately request-driven: the first ranking or
    /// inbox request after Monday closes the previous week exactly once.
    /// </summary>
    public static class ScoreAttackSeasonManager
    {
        private const string SeasonStateTable = "ywp_user_score_attack_season";
        private const bool UseFiveMinuteTestPeriod = false;
        private const int TestPeriodSeconds = 5 * 60;
        private const string WeeklyPeriodMode = "weekly";
        private const string TestPeriodMode = "five-minute-test";
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> AccountLocks = new();

        public static int GetCurrentWeekSeq()
        {
            DateTime monday = GetCurrentMonday();
            return ISOWeek.GetYear(monday) * 100 + ISOWeek.GetWeekOfYear(monday);
        }

        public static long GetRemainSeconds()
        {
            if (UseFiveMinuteTestPeriod)
            {
                long unixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                long elapsedSeconds = unixSeconds % TestPeriodSeconds;
                return TestPeriodSeconds - elapsedSeconds;
            }

            DateTime now = DateTime.Now;
            DateTime nextMonday = GetCurrentMonday().AddDays(7);
            return Math.Max(0L, (long)Math.Ceiling((nextMonday - now).TotalSeconds));
        }

        public static async Task EnsureCurrentPeriodAsync(string gdkey)
        {
            if (string.IsNullOrWhiteSpace(gdkey))
            {
                return;
            }

            SemaphoreSlim accountLock = AccountLocks.GetOrAdd(
                gdkey,
                static _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync();

            try
            {
                int currentWeekSeq = GetCurrentPeriodSeq();
                string currentPeriodMode = GetCurrentPeriodMode();
                bool periodRolledOver = false;
            var state =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<ScoreAttackSeasonState>(
                        gdkey,
                        SeasonStateTable);

            var userData =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(
                        gdkey,
                        "ywp_user_data");
            if (userData == null)
            {
                return;
            }

            SelfRank selfRank;
            try
            {
                selfRank =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<SelfRank>(
                            gdkey,
                            "ywp_user_self_rank") ??
                    new SelfRank(userData);
            }
            catch
            {
                selfRank = new SelfRank(userData);
            }

            NormalizeSelfRank(selfRank, userData);

            // Never carry a forged legacy score into a ranking or into
            // the weekly reward rollover. Keep the account playable and
            // silently restore its weekly Score Attack state to zero.
            if (!ScoreAttackAntiCheat.IsAcceptedStoredScore(selfRank.Score))
            {
                Console.WriteLine(
                    "[ScoreAttackAntiCheat] Removed stored score " +
                    $"{selfRank.Score} from {gdkey}");
                selfRank.Score = 0;
                selfRank.Rank = 0;
                    await ResetWeeklyScoreAsync(gdkey);
            }

            if (state != null &&
                !ScoreAttackAntiCheat.IsAcceptedStoredScore(
                    state.LastClosedScore))
            {
                state.LastClosedScore = 0;
            }

            // Existing saves are enrolled in the current period without a
            // retroactive reward. Their current score is kept for Monday.
            if (state == null || state.WeekSeq <= 0)
            {
                state = new ScoreAttackSeasonState
                {
                    WeekSeq = currentWeekSeq,
                    LastRewardedWeekSeq = 0,
                    PeriodMode = currentPeriodMode,
                };
            }
            else if (!string.Equals(
                         state.PeriodMode,
                         currentPeriodMode,
                         StringComparison.Ordinal))
            {
                // Switching between the normal weekly schedule and the
                // temporary five-minute test starts a clean period. It
                // must not pay the unfinished schedule that was replaced.
                selfRank.Score = 0;
                selfRank.Rank = 0;
                selfRank.RankStart = 1;
                selfRank.LeagueChangeStatus = 0;
                    await ResetWeeklyScoreAsync(gdkey);

                state.WeekSeq = currentWeekSeq;
                state.LastRewardedWeekSeq = 0;
                state.LastClosedWeekSeq = 0;
                state.LastClosedScore = 0;
                state.PeriodMode = currentPeriodMode;
            }
            else if (state.WeekSeq != currentWeekSeq)
            {
                state.LastClosedWeekSeq = state.WeekSeq;
                state.LastClosedScore = selfRank.Score;
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        gdkey,
                        SeasonStateTable,
                        state);

                    await ClosePreviousPeriodAsync(
                        gdkey,
                        state,
                        selfRank,
                        userData);

                selfRank.Score = 0;
                selfRank.Rank = 0;
                selfRank.RankStart = 1;
                selfRank.LeagueChangeStatus = 0;
                    await ResetWeeklyScoreAsync(gdkey);

                    state.WeekSeq = currentWeekSeq;
                    periodRolledOver = true;
            }

            selfRank.RemainSec = GetRemainSeconds();

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey,
                    "ywp_user_self_rank",
                    selfRank);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey,
                    SeasonStateTable,
                    state);
                if (periodRolledOver)
                {
                    // Persist the inbox item and the idempotency marker
                    // together so a restart cannot duplicate the reward.
                    await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(
                        gdkey);
                }
            }
            finally
            {
                accountLock.Release();
            }
        }

        public static async Task SyncGlobalRankingTableAsync(string gdkey)
        {
            if (string.IsNullOrWhiteSpace(gdkey))
            {
                return;
            }

            var userData =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data");
            var selfRank =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<SelfRank>(gdkey, "ywp_user_self_rank");
            if (userData == null || selfRank == null)
            {
                return;
            }

            List<GlobalRankingCandidate> candidates =
                await BuildGlobalRankingAsync(
                    GetCurrentPeriodSeq(),
                    gdkey,
                    selfRank.Score,
                    userData,
                    includeRequesterWithZeroScore: true);

            var ranking = new List<FriendRankEntry>(candidates.Count);
            for (int index = 0; index < candidates.Count; index++)
            {
                GlobalRankingCandidate candidate = candidates[index];
                ranking.Add(new FriendRankEntry
                {
                    IconId = candidate.UserData.IconID,
                    PlayerName = candidate.UserData.PlayerName,
                    TitleId = candidate.UserData.CharacterTitleID,
                    GetStar = 0,
                    UserId = candidate.UserData.UserID,
                    DicCnt = 0,
                    Score = candidate.Score > int.MaxValue
                        ? int.MaxValue
                        : (int)candidate.Score,
                    YoukaiId = candidate.UserData.YoukaiId,
                    GetStarModiDt = new ModiDt(DateTime.Now),
                    HitodamaSendFlg = 0,
                    OnedariSendFlg = 0,
                    Rank = index + 1,
                    Self = string.Equals(
                        candidate.Gdkey,
                        gdkey,
                        StringComparison.Ordinal) ? 1 : 0,
                });
            }

            int selfIndex = candidates.FindIndex(candidate =>
                string.Equals(candidate.Gdkey, gdkey, StringComparison.Ordinal));
            selfRank.Rank = selfIndex >= 0 ? selfIndex + 1 : 0;
            selfRank.RemainSec = GetRemainSeconds();

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey,
                "ywp_user_all_rank",
                ranking);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey,
                "ywp_user_self_rank",
                selfRank);
        }

        private static DateTime GetCurrentMonday()
        {
            DateTime today = DateTime.Now.Date;
            int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
            return today.AddDays(-daysSinceMonday);
        }

        private static int GetCurrentPeriodSeq()
        {
            if (!UseFiveMinuteTestPeriod)
            {
                return GetCurrentWeekSeq();
            }

            long unixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return checked((int)(unixSeconds / TestPeriodSeconds));
        }

        private static string GetCurrentPeriodMode()
        {
            return UseFiveMinuteTestPeriod
                ? TestPeriodMode
                : WeeklyPeriodMode;
        }

        private static void NormalizeSelfRank(SelfRank selfRank, YwpUserData userData)
        {
            selfRank.UserId = string.IsNullOrWhiteSpace(selfRank.UserId)
                ? userData.UserID
                : selfRank.UserId;
            selfRank.RankStart = selfRank.RankStart <= 0 ? 1 : selfRank.RankStart;
            selfRank.GroupNo = selfRank.GroupNo <= 0 ? 1 : selfRank.GroupNo;
            selfRank.LeagueId = selfRank.LeagueId is < 1 or > 5
                ? 5
                : selfRank.LeagueId;
        }

        private static async Task ClosePreviousPeriodAsync(
            string gdkey,
            ScoreAttackSeasonState state,
            SelfRank selfRank,
            YwpUserData userData)
        {
            if (selfRank.Score <= 0 ||
                state.LastRewardedWeekSeq == state.WeekSeq)
            {
                return;
            }

            var inbox =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<PresentBoxList>>(
                        gdkey,
                        "ywp_user_present_box_list") ?? [];

            var friendResult = await CalculateFriendRankingAsync(
                gdkey,
                state.WeekSeq,
                selfRank.Score);
            ScoreAttackRewardDefinition? friendReward =
                FindFriendRankingReward(
                    friendResult.Rank,
                    friendResult.ParticipantCount);
            if (friendReward != null && friendReward.RewardCnt > 0)
            {
                inbox.Add(CreateYMoneyPresent(
                    userData,
                    friendReward,
                    $"Score Attack Friend Rankings\nRank {friendResult.Rank}"));
            }

            List<ScoreAttackRewardDefinition> scoreBonusRewards =
                FindScoreBonusRewards(selfRank.Score);
            foreach (ScoreAttackRewardDefinition scoreBonus in scoreBonusRewards)
            {
                inbox.Add(CreateYMoneyPresent(
                    userData,
                    scoreBonus,
                    $"Score Attack Score Bonus\nScore {scoreBonus.RewardCondition1:N0}+"));
            }

            List<GlobalRankingCandidate> globalRanking =
                await BuildGlobalRankingAsync(
                    state.WeekSeq,
                    gdkey,
                    selfRank.Score,
                    userData,
                    includeRequesterWithZeroScore: false);
            int globalIndex = globalRanking.FindIndex(candidate =>
                string.Equals(candidate.Gdkey, gdkey, StringComparison.Ordinal));
            int globalRank = globalIndex >= 0 ? globalIndex + 1 : 0;
            List<ScoreAttackRewardDefinition> globalRewards =
                FindGlobalRankingRewardsForWeek(globalRank, state.WeekSeq);
            foreach (ScoreAttackRewardDefinition globalReward in globalRewards)
            {
                RewardType rewardType = (RewardType)globalReward.RewardType;
                var present = PresentBoxManager.CreatePresent(
                    null,
                    true,
                    false,
                    userData,
                    globalReward.RewardId,
                    rewardType,
                    globalReward.RewardCnt,
                    $"Score Attack All Rankings\nRank {globalRank}");
                present.DistItemName = globalReward.RewardName;
                inbox.Add(present);
            }

            state.LastRewardedWeekSeq = state.WeekSeq;
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey,
                "ywp_user_present_box_list",
                inbox);

            Console.WriteLine(
                $"[ScoreAttackSeason] Week {state.WeekSeq} rewards queued for {gdkey}: " +
                $"global rank {globalRank}, friend rank {friendResult.Rank}, " +
                $"{scoreBonusRewards.Count} score bonus.");
        }

        private static PresentBoxList CreateYMoneyPresent(
            YwpUserData userData,
            ScoreAttackRewardDefinition reward,
            string description)
        {
            var present = PresentBoxManager.CreatePresent(
                null,
                true,
                false,
                userData,
                reward.RewardId,
                RewardType.YMoney,
                reward.RewardCnt,
                description);
            present.DistItemName = $"{reward.RewardCnt} Y-money";
            return present;
        }

        private static ScoreAttackRewardDefinition? FindFriendRankingReward(
            int rank,
            int participantCount)
        {
            List<ScoreAttackRewardDefinition> rewards = ReadRewardMaster()
                .Where(item => item.RewardSetType == 2)
                .ToList();
            if (rewards.Count == 0)
            {
                return null;
            }

            List<int> participantBands = rewards
                .Select(item => item.RewardCondition1)
                .Distinct()
                .OrderBy(value => value)
                .ToList();
            int participantBand = participantBands
                .Where(value => participantCount >= value)
                .DefaultIfEmpty(participantBands.First())
                .Max();
            List<ScoreAttackRewardDefinition> bandRewards = rewards
                .Where(item => item.RewardCondition1 == participantBand)
                .OrderBy(item => item.RewardCondition2)
                .ToList();
            int rankBand = Math.Clamp(
                rank <= 0 ? 1 : rank,
                bandRewards.First().RewardCondition2,
                bandRewards.Last().RewardCondition2);
            return bandRewards.FirstOrDefault(item =>
                       item.RewardCondition2 == rankBand) ??
                   bandRewards.Last();
        }

        private static List<ScoreAttackRewardDefinition> FindScoreBonusRewards(
            long score)
        {
            ScoreAttackRewardDefinition? highestReachedReward = ReadRewardMaster()
                .Where(item =>
                    item.RewardSetType == 3 &&
                    item.RewardCnt > 0 &&
                    score >= item.RewardCondition1)
                .OrderByDescending(item => item.RewardCondition1)
                .FirstOrDefault();

            return highestReachedReward == null
                ? []
                : [highestReachedReward];
        }

        private static List<ScoreAttackRewardDefinition> FindGlobalRankingRewards(
            int rank) => FilterGlobalRankingRewards(ReadRewardMaster(), rank);

        private static List<ScoreAttackRewardDefinition> FindGlobalRankingRewardsForWeek(int rank, int weekSeq)
        {
            if (weekSeq < PandanokoScoreAttackData.FirstWeek && !UseFiveMinuteTestPeriod)
            {
                string historicalRewards = weekSeq switch
                {
                    >= LibertynyanScoreAttackData.FirstWeek => PandanokoScoreAttackData.PreviousGlobalRewards,
                    >= LibertynyanScoreAttackData.PreviousFirstWeek => LibertynyanScoreAttackData.PreviousGlobalRewards,
                    _ => LibertynyanScoreAttackData.OlderGlobalRewards,
                };
                var previous = JsonConvert.DeserializeObject<List<ScoreAttackRewardDefinition>>(historicalRewards) ?? [];
                return FilterGlobalRankingRewards(previous, rank);
            }

            return FindGlobalRankingRewards(rank);
        }

        private static List<ScoreAttackRewardDefinition> FilterGlobalRankingRewards(
            List<ScoreAttackRewardDefinition> rewards, int rank)
        {
            if (rank <= 0)
            {
                return [];
            }

            return rewards
                .Where(item =>
                    item.RewardSetType == 1 &&
                    item.RewardCnt > 0 &&
                    (item.RewardType is
                        (int)RewardType.Item or
                        (int)RewardType.Yokai or
                        (int)RewardType.YMoney) &&
                    rank >= Math.Min(
                        item.RewardCondition1,
                        item.RewardCondition2) &&
                    rank <= Math.Max(
                        item.RewardCondition1,
                        item.RewardCondition2))
                .OrderBy(item => item.DispOrder)
                .ToList();
        }

        private static List<ScoreAttackRewardDefinition> ReadRewardMaster()
        {
            try
            {
                string raw = DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_score_attack_reward"];
                var table =
                    JsonConvert.DeserializeObject<ScoreAttackRewardTable>(raw);
                return table?.Data ?? [];
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    $"[ScoreAttackSeason] Could not read weekly rewards: {exception.Message}");
                return [];
            }
        }

        private static async Task<FriendRankingResult> CalculateFriendRankingAsync(
            string gdkey,
            int weekSeq,
            long selfScore)
        {
            var friends =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<FriendEntry>>(
                        gdkey,
                        "ywp_user_friend") ?? [];
            var participantScores = new List<long> { selfScore };

            foreach (FriendEntry friend in friends
                         .Where(item => !string.IsNullOrWhiteSpace(item.UserId))
                         .GroupBy(item => item.UserId)
                         .Select(group => group.First()))
            {
                string friendGdkey =
                    await UserDataManager.Logic.UserDataManager.GetGdkeyFromUserId(
                        friend.UserId!);
                if (string.IsNullOrWhiteSpace(friendGdkey))
                {
                    continue;
                }

                long score = await GetScoreForWeekAsync(friendGdkey, weekSeq);
                if (score > 0)
                {
                    participantScores.Add(score);
                }
            }

            int rank = 1 + participantScores.Count(score => score > selfScore);
            return new FriendRankingResult(rank, participantScores.Count);
        }

        private static async Task<long> GetScoreForWeekAsync(
            string gdkey,
            int weekSeq)
        {
            var state =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<ScoreAttackSeasonState>(
                        gdkey,
                        SeasonStateTable);
            if (state?.LastClosedWeekSeq == weekSeq)
            {
                return ScoreAttackAntiCheat.IsAcceptedStoredScore(
                    state.LastClosedScore)
                    ? state.LastClosedScore
                    : 0;
            }

            if (state?.WeekSeq != weekSeq)
            {
                return 0;
            }

            try
            {
                var selfRank =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<SelfRank>(
                            gdkey,
                            "ywp_user_self_rank");
                long score = selfRank?.Score ?? 0;
                return ScoreAttackAntiCheat.IsAcceptedStoredScore(score)
                    ? score
                    : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static async Task<List<GlobalRankingCandidate>>
            BuildGlobalRankingAsync(
                int periodSeq,
                string requesterGdkey,
                long requesterScore,
                YwpUserData requesterData,
                bool includeRequesterWithZeroScore)
        {
            List<Account> accounts =
                await UserDataManager.Logic.UserDataManager.GetRankingAccountsAsync();
            var candidates = new List<GlobalRankingCandidate>();

            foreach (Account account in accounts)
            {
                if (string.IsNullOrWhiteSpace(account.Gdkey) ||
                    account.YwpUserTables == null)
                {
                    continue;
                }

                YwpUserData? accountData =
                    ReadAccountTable<YwpUserData>(account, "ywp_user_data");
                if (accountData == null)
                {
                    continue;
                }

                long score;
                if (string.Equals(
                        account.Gdkey,
                        requesterGdkey,
                        StringComparison.Ordinal))
                {
                    score = requesterScore;
                    accountData = requesterData;
                }
                else
                {
                    score = ReadAccountScore(account, periodSeq);
                }

                if (score <= 0 &&
                    !(includeRequesterWithZeroScore &&
                      string.Equals(
                          account.Gdkey,
                          requesterGdkey,
                          StringComparison.Ordinal)))
                {
                    continue;
                }

                candidates.Add(new GlobalRankingCandidate(
                    account.Gdkey,
                    accountData,
                    Math.Max(0, score)));
            }

            if (!candidates.Any(candidate =>
                    string.Equals(
                        candidate.Gdkey,
                        requesterGdkey,
                        StringComparison.Ordinal)) &&
                (requesterScore > 0 || includeRequesterWithZeroScore))
            {
                candidates.Add(new GlobalRankingCandidate(
                    requesterGdkey,
                    requesterData,
                    Math.Max(0, requesterScore)));
            }

            // A player can temporarily have more than one account row after a
            // save migration. Ranking those rows separately duplicates the
            // player and shifts every rank below them. Collapse them using the
            // in-game user id (friend code as fallback), keep their best score,
            // and prefer the currently connected save as the displayed profile.
            return candidates
                .GroupBy(
                    candidate => GetGlobalRankingIdentity(candidate),
                    StringComparer.Ordinal)
                .Select(group =>
                {
                    GlobalRankingCandidate representative = group
                        .OrderByDescending(candidate => string.Equals(
                            candidate.Gdkey,
                            requesterGdkey,
                            StringComparison.Ordinal))
                        .ThenByDescending(candidate => candidate.Score)
                        .ThenBy(
                            candidate => candidate.Gdkey,
                            StringComparer.Ordinal)
                        .First();
                    long bestScore = group.Max(candidate => candidate.Score);
                    return representative with { Score = bestScore };
                })
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Gdkey, StringComparer.Ordinal)
                .ToList();
        }

        private static string GetGlobalRankingIdentity(
            GlobalRankingCandidate candidate)
        {
            if (!string.IsNullOrWhiteSpace(candidate.UserData.UserID))
            {
                return $"user:{candidate.UserData.UserID.Trim()}";
            }

            if (!string.IsNullOrWhiteSpace(candidate.UserData.CharacterID))
            {
                return $"character:{candidate.UserData.CharacterID.Trim()}";
            }

            return $"gdkey:{candidate.Gdkey}";
        }

        private static long ReadAccountScore(Account account, int periodSeq)
        {
            ScoreAttackSeasonState? state =
                ReadAccountTable<ScoreAttackSeasonState>(
                    account,
                    SeasonStateTable);
            if (state?.LastClosedWeekSeq == periodSeq)
            {
                return ScoreAttackAntiCheat.IsAcceptedStoredScore(
                    state.LastClosedScore)
                    ? state.LastClosedScore
                    : 0;
            }

            if (state?.WeekSeq != periodSeq)
            {
                return 0;
            }

            SelfRank? selfRank =
                ReadAccountTable<SelfRank>(account, "ywp_user_self_rank");
            long score = selfRank?.Score ?? 0;
            return ScoreAttackAntiCheat.IsAcceptedStoredScore(score)
                ? score
                : 0;
        }

        private static T? ReadAccountTable<T>(
            Account account,
            string tableId)
        {
            try
            {
                if (account.YwpUserTables == null ||
                    !account.YwpUserTables.TryGetValue(tableId, out object? raw) ||
                    raw == null)
                {
                    return default;
                }

                return JToken.FromObject(raw).ToObject<T>();
            }
            catch
            {
                return default;
            }
        }

        private static async Task ResetWeeklyScoreAsync(string gdkey)
        {
            string? raw =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(
                        gdkey,
                        "ywp_user_hist_puzzle_weekly");
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var weekly = new TableParser.Logic.TableParser(raw);
            if (weekly.Table.Count > 3 && weekly.Table[3].Length > 0)
            {
                weekly.Table[3][0] = "0";
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey,
                    "ywp_user_hist_puzzle_weekly",
                    weekly.ToString());
            }
        }

        private sealed class ScoreAttackSeasonState
        {
            [JsonProperty("weekSeq")]
            public int WeekSeq { get; set; }

            [JsonProperty("lastRewardedWeekSeq")]
            public int LastRewardedWeekSeq { get; set; }

            [JsonProperty("lastClosedWeekSeq")]
            public int LastClosedWeekSeq { get; set; }

            [JsonProperty("lastClosedScore")]
            public long LastClosedScore { get; set; }

            [JsonProperty("periodMode")]
            public string PeriodMode { get; set; } = string.Empty;
        }

        private readonly record struct FriendRankingResult(
            int Rank,
            int ParticipantCount);

        private readonly record struct GlobalRankingCandidate(
            string Gdkey,
            YwpUserData UserData,
            long Score);

        private sealed class ScoreAttackRewardTable
        {
            [JsonProperty("data")]
            public List<ScoreAttackRewardDefinition> Data { get; set; } = [];
        }

        private sealed class ScoreAttackRewardDefinition
        {
            [JsonProperty("rewardSetType")]
            public int RewardSetType { get; set; }

            [JsonProperty("rewardType")]
            public int RewardType { get; set; }

            [JsonProperty("rewardCnt")]
            public int RewardCnt { get; set; }

            [JsonProperty("rewardId")]
            public int RewardId { get; set; }

            [JsonProperty("rewardName")]
            public string RewardName { get; set; } = "";

            [JsonProperty("rewardCondition1")]
            public int RewardCondition1 { get; set; }

            [JsonProperty("rewardCondition2")]
            public int RewardCondition2 { get; set; }

            [JsonProperty("rewardCondition3")]
            public int RewardCondition3 { get; set; }

            [JsonProperty("dispOrder")]
            public int DispOrder { get; set; }
        }
    }
}
