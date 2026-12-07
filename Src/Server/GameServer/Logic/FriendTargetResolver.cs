using System.Collections.Concurrent;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class FriendTargetResolver
    {
        private sealed record RecentSearch(
            string TargetUserId,
            string TargetGdkey,
            DateTimeOffset ExpiresAt);

        private static readonly ConcurrentDictionary<string, RecentSearch> RecentSearches = new();

        public static void Remember(string requesterGdkey, string targetUserId, string targetGdkey)
        {
            RecentSearches[requesterGdkey] = new RecentSearch(
                targetUserId,
                targetGdkey,
                DateTimeOffset.UtcNow.AddMinutes(10));
        }

        public static bool TryResolve(string requesterGdkey, string targetUserId, out string targetGdkey)
        {
            targetGdkey = string.Empty;

            if (!RecentSearches.TryGetValue(requesterGdkey, out var search))
            {
                return false;
            }

            if (search.ExpiresAt < DateTimeOffset.UtcNow ||
                !string.Equals(search.TargetUserId, targetUserId, StringComparison.Ordinal))
            {
                RecentSearches.TryRemove(requesterGdkey, out _);
                return false;
            }

            targetGdkey = search.TargetGdkey;
            RecentSearches.TryRemove(requesterGdkey, out _);
            return true;
        }
    }
}
