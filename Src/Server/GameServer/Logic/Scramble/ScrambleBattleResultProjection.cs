using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Display-only ranking preview for the original Christmas result screen.</summary>
public static class ScrambleBattleResultProjection
{
    public static JObject Build(ScrambleStandingsSnapshot standings, string publicId,
        IEnumerable<ScrambleRankingReward> rewards, long roundEndAt, long now)
    {
        var self = standings.Players.Single(p => p.UserId == publicId);
        var brackets = rewards.Where(r => r.Round == standings.Round && r.Kind == ScrambleRankingKind.Individual)
            .OrderBy(r => r.MinimumRank).ToArray();
        // PuzzleResultTeamRankSprite's layout indexes three cells unconditionally.
        // Send three real adjacent brackets, keeping the current one in view.
        // These are previews, not claim receipts or newly granted inventory.
        if (brackets.Length < 3) throw new InvalidDataException("The Christmas ranking preview needs three reward brackets.");
        int current = Array.FindIndex(brackets, r => self.Rank > 0 && r.MinimumRank <= self.Rank && self.Rank <= r.MaximumRank);
        int first = current < 0 ? brackets.Length - 3 : Math.Clamp(current - 1, 0, brackets.Length - 3);
        var view = ScrambleNativeProjection.Rankings(standings, publicId, new HashSet<string>(), 1, 50, roundEndAt, now);
        view.Remove("ywp_user_all_rank_event");
        view.Remove("ywp_user_friend_rank_event");
        // Sangoku's result adds this battle to the client's prior team total.
        // Refreshing that total here would display the last gift twice. Normal
        // ranking/map requests still project the authoritative updated totals.
        view.Remove("ywp_summary_rank");
        long difference = 0;
        if (current != 0)
        {
            var better = brackets[current < 0 ? brackets.Length - 1 : current - 1];
            var target = standings.Players.SingleOrDefault(p => p.Team == self.Team && p.Rank == better.MaximumRank);
            if (target != null) difference = Math.Max(0, target.Contribution - self.Contribution + 1);
        }
        view["nextRankRewardDiff"] = (int)Math.Min(int.MaxValue, difference);
        view["teamRankRewardList"] = new JArray(brackets.Skip(first).Take(3).Select(r => new JObject {
            ["rankin"] = self.Rank > 0 && r.MinimumRank <= self.Rank && self.Rank <= r.MaximumRank ? 1 : 0,
            ["topConditionRank"] = r.MinimumRank, ["underConditionRank"] = r.MaximumRank,
            ["rewardList"] = new JArray(r.Grants.Take(4).Select((g, i) => new JObject {
                ["rewardType"] = g.Type, ["rewardId"] = g.Id, ["rewardCnt"] = g.Count,
                ["dispUnit"] = g.Type is 3 or 4 ? 0 : 1, ["dispOrder"] = i + 1 })) }));
        return view;
    }
}
