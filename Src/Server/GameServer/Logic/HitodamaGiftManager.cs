using System.Collections.Concurrent;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class HitodamaGiftManager
    {
        public const string SendAllTargetUserId = "__all__";
        private const string SendTimesTable = "ywp_user_hitodama_send_times";
        private static readonly TimeSpan SendCooldown = TimeSpan.FromHours(1);
        private static readonly SemaphoreSlim GiftLock = new(1, 1);

        public static async Task<bool> TrySendAsync(
            string senderGdkey,
            string targetUserId)
        {
            await GiftLock.WaitAsync();
            try
            {
                var sender = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(senderGdkey, "ywp_user_data");
                if (sender == null ||
                    string.IsNullOrEmpty(sender.UserID) ||
                    sender.UserID == targetUserId)
                {
                    return false;
                }

                var friends = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<FriendEntry>>(senderGdkey, "ywp_user_friend") ?? [];
                if (!friends.Any(friend => friend.UserId == targetUserId))
                {
                    return false;
                }

                var sendTimes = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<Dictionary<string, long>>(senderGdkey, SendTimesTable) ?? [];
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (sendTimes.TryGetValue(targetUserId, out long sentAt) &&
                    now - sentAt < (long)SendCooldown.TotalSeconds)
                {
                    await ApplySendFlagsAsync(senderGdkey, friends, sendTimes, now);
                    return false;
                }

                string targetGdkey = await UserDataManager.Logic.UserDataManager
                    .GetGdkeyFromUserId(targetUserId);
                if (string.IsNullOrEmpty(targetGdkey))
                {
                    return false;
                }

                var target = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(targetGdkey, "ywp_user_data");
                if (target == null || string.IsNullOrEmpty(target.UserID))
                {
                    return false;
                }

                var inbox = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<PresentBoxList>>(
                        targetGdkey, "ywp_user_present_box_list") ?? [];
                var present = PresentBoxManager.CreatePresent(
                    target.UserID,
                    true,
                    false,
                    sender,
                    0,
                    RewardType.Hitodama,
                    1,
                    $"Spirit from {sender.PlayerName}");

                while (inbox.Any(item => item.Seq == present.Seq))
                {
                    present.Seq = Random.Shared.NextInt64(1, 1_000_000_000_000L);
                }

                inbox.Add(present);
                sendTimes[targetUserId] = now;

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    targetGdkey, "ywp_user_present_box_list", inbox);
                // Friend gifts must be visible immediately even when the two
                // players are handled by different server instances.
                await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(targetGdkey);
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    senderGdkey, SendTimesTable, sendTimes);
                await ApplySendFlagsAsync(senderGdkey, friends, sendTimes, now);
                Scramble.ScrambleSpiritCommunity.RecordSuccessfulGifts(1, now);
                return true;
            }
            finally
            {
                GiftLock.Release();
            }
        }

        public static async Task<int> TrySendAllAsync(string senderGdkey)
        {
            await GiftLock.WaitAsync();
            try
            {
                var sender = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<YwpUserData>(senderGdkey, "ywp_user_data");
                if (sender == null || string.IsNullOrEmpty(sender.UserID))
                {
                    return 0;
                }

                var friends = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<FriendEntry>>(senderGdkey, "ywp_user_friend") ?? [];
                var sendTimes = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<Dictionary<string, long>>(senderGdkey, SendTimesTable) ?? [];
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                int sentCount = 0;

                var friendUserIds = friends
                    .Where(friend => !string.IsNullOrWhiteSpace(friend.UserId))
                    .Select(friend => friend.UserId!)
                    .Where(userId => userId != sender.UserID)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                foreach (string targetUserId in friendUserIds)
                {
                    if (sendTimes.TryGetValue(targetUserId, out long sentAt) &&
                        now - sentAt < (long)SendCooldown.TotalSeconds)
                    {
                        continue;
                    }

                    string targetGdkey = await UserDataManager.Logic.UserDataManager
                        .GetGdkeyFromUserId(targetUserId);
                    if (string.IsNullOrEmpty(targetGdkey))
                    {
                        continue;
                    }

                    var target = await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<YwpUserData>(targetGdkey, "ywp_user_data");
                    if (target == null || string.IsNullOrEmpty(target.UserID))
                    {
                        continue;
                    }

                    var inbox = await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<List<PresentBoxList>>(
                            targetGdkey, "ywp_user_present_box_list") ?? [];
                    var present = PresentBoxManager.CreatePresent(
                        target.UserID,
                        true,
                        false,
                        sender,
                        0,
                        RewardType.Hitodama,
                        1,
                        $"Spirit from {sender.PlayerName}");

                    while (inbox.Any(item => item.Seq == present.Seq))
                    {
                        present.Seq = Random.Shared.NextInt64(1, 1_000_000_000_000L);
                    }

                    inbox.Add(present);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        targetGdkey, "ywp_user_present_box_list", inbox);
                    await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(targetGdkey);

                    sendTimes[targetUserId] = now;
                    sentCount++;
                }

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    senderGdkey, SendTimesTable, sendTimes);
                await ApplySendFlagsAsync(senderGdkey, friends, sendTimes, now);
                Scramble.ScrambleSpiritCommunity.RecordSuccessfulGifts(sentCount, now);
                return sentCount;
            }
            finally
            {
                GiftLock.Release();
            }
        }

        public static async Task RefreshSendFlagsAsync(string gdkey)
        {
            var friends = await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<List<FriendEntry>>(gdkey, "ywp_user_friend") ?? [];
            var sendTimes = await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<Dictionary<string, long>>(gdkey, SendTimesTable) ?? [];
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var expiredTargets = sendTimes
                .Where(entry => now - entry.Value >= (long)SendCooldown.TotalSeconds)
                .Select(entry => entry.Key)
                .ToList();
            foreach (string target in expiredTargets)
            {
                sendTimes.Remove(target);
            }

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, SendTimesTable, sendTimes);
            await ApplySendFlagsAsync(gdkey, friends, sendTimes, now);
        }

        private static async Task ApplySendFlagsAsync(
            string gdkey,
            List<FriendEntry> friends,
            IReadOnlyDictionary<string, long> sendTimes,
            long now)
        {
            static int GetFlag(
                string? userId,
                IReadOnlyDictionary<string, long> times,
                long currentTime)
            {
                return !string.IsNullOrEmpty(userId) &&
                       times.TryGetValue(userId, out long sentAt) &&
                       currentTime - sentAt < (long)SendCooldown.TotalSeconds
                    ? 1
                    : 0;
            }

            foreach (var friend in friends)
            {
                friend.HitodamaSendFlg = GetFlag(friend.UserId, sendTimes, now);
            }
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_friend", friends);

            foreach (string table in new[]
                     {
                         "ywp_user_friend_rank",
                         "ywp_user_friend_star_rank",
                         "ywp_user_friend_dictionary_rank"
                     })
            {
                var ranks = await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<FriendRankEntry>>(gdkey, table) ?? [];
                foreach (var rank in ranks)
                {
                    rank.HitodamaSendFlg = rank.Self == 1
                        ? 1
                        : GetFlag(rank.UserId, sendTimes, now);
                }
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey, table, ranks);
            }
        }
    }
}
