using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Public native tables. Private receipts, account credentials and loot rolls never go on the wire.</summary>
public static class ScrambleNativeProjection
{
    public static JObject UserEvent(ScrambleSave save, int round, IEnumerable<ScrambleReward> rewards)
    {
        if (round is < 1 or > 5) throw new ScrambleException("Invalid round.");
        save.Rounds.TryGetValue(round, out var progress);
        long contribution = progress?.Contribution ?? 0;
        int summary = progress?.Team is >= 1 and <= 3 ? 94 + (round - 1) * 3 + progress.Team - 1 : 0;
        var row = new JObject { ["eventId"] = 23, ["eventNo"] = round, ["eventType"] = 3,
            // Native PuzzleEventData C1 @0x370a974 reads contribution at +0x10.
            // getBelongingTeam reads the summary at +0x18; teamIdToColor
            // resolves that summary and reads param3. Mascot IDs are used by
            // the separate EventMaster::getTeamColor enemy lookup.
            ["generalIntValue1"] = checked((int)contribution), ["generalIntValue2"] = 0,
            ["generalIntValue3"] = summary, ["generalIntValue4"] = 0, ["generalIntValue5"] = 0,
            ["chanceTimeSec"] = 0, ["chanceTimeOpenFlg"] = 0, ["freeBattleCount"] = 0 };
        for (int i = 1; i <= 5; i++) row[$"generalStringValue{i}"] = "";
        // EventRankingRewardView::initRankingInfo parses rewardNo|state pairs
        // from UserEvent.generalStringValue1. State 1 = received; 2 = claimable.
        row["generalStringValue1"] = string.Join('*', rewards.Where(r => r.Round == round).OrderBy(r => r.RewardNo)
            .Select(r => $"{r.RewardNo}|{(save.Receipts.ContainsKey($"contribution:{round}:{r.RewardNo}") ? 1 : contribution >= r.RequiredContribution ? 2 : 0)}"));
        return row;
    }

    public static JArray SummaryRanks(ScrambleStandingsSnapshot standings) => new(standings.Teams.Select(t => new JObject
        { ["summaryId"] = t.SummaryId, ["rank"] = t.Rank, ["score"] = t.Presents }));

    public static JObject Rankings(ScrambleStandingsSnapshot standings, string publicUserId,
        IReadOnlySet<string> actualFriends, int rowStart, int rowCount, long roundEndAt, long now)
    {
        if (rowStart is < 0 or > 50000 || rowCount is < 1 or > 100)
            throw new ScrambleException("Invalid ranking page.");
        var self = standings.Players.SingleOrDefault(p => p.UserId == publicUserId);
        var team = standings.Players.Where(p => p.Team == self?.Team && p.Rank > 0).OrderBy(p => p.Rank).ToArray();
        JObject Row(ScramblePlayerStanding player) => new()
        {
            ["rank"] = player.Rank, ["userId"] = player.UserId, ["playerName"] = player.Name,
            ["titleId"] = player.TitleId, ["iconId"] = player.IconId, ["youkaiId"] = player.YoukaiId,
            ["score"] = player.Contribution, ["getStar"] = 0, ["hitodamaSendFlg"] = 0,
            ["self"] = player.UserId == publicUserId ? 1 : 0, ["onedariSendFlg"] = 0,
            ["summaryId"] = 94 + (standings.Round - 1) * 3 + player.Team - 1, ["raidId"] = 0, ["raidLv"] = 0
        };
        // Original native ResponseGetEventRanking consumes these three names.
        // Rank numbers remain the full own-team rank when paging/filtering.
        return new()
        {
            ["ywp_summary_rank"] = SummaryRanks(standings),
            ["ywp_user_all_rank_event"] = new JArray(team.Skip(Math.Max(0, rowStart - 1)).Take(rowCount).Select(Row)),
            ["ywp_user_friend_rank_event"] = new JArray(team.Where(p => p.UserId == publicUserId || actualFriends.Contains(p.UserId))
                .Take(100).Select(Row)),
            ["ywp_user_self_rank_event"] = new JObject { ["rank"] = self?.Rank ?? 0,
                ["score"] = checked((int)(self?.Contribution ?? 0)),
                ["remainSec"] = checked((int)Math.Clamp(roundEndAt - now, 0, 17 * 86400)) }
        };
    }

    public static JObject ContributionMaster(IEnumerable<ScrambleReward> rewards,
        Func<ScrambleGrant, string> rewardName, int version)
    {
        return new JObject { ["version"] = version, ["data"] = new JArray(rewards.SelectMany(r =>
        {
            if (r.Grants.Count != 1) throw new InvalidDataException("Each contribution threshold requires one native reward entry.");
            var grant = r.Grants[0];
            return new[] { new JObject {
                ["eventId"] = 23, ["eventNo"] = r.Round, ["rewardNo"] = r.RewardNo,
                ["rewardName"] = rewardName(grant), ["description"] = "Contribution",
                ["clearConditionVal"] = checked((int)r.RequiredContribution), ["clearConditionVal2"] = 0,
                ["rewardType"] = grant.Type, ["rewardId"] = grant.Id, ["rewardCnt"] = grant.Count,
                ["dispUnit"] = grant.Type is 3 or 4 ? 0 : 1, ["dispOrder"] = r.RewardNo,
                ["rankingType"] = 0, ["rankingCondition"] = 0 } };
        })) };
    }

    public static JObject ClaimAllReceipt(IEnumerable<ScrambleGrant> grants) => new()
    {
        ["responseCode"] = 0, ["responseCodeEvent"] = 0, ["responseRewardStatus"] = 1,
        // The misspelling is required by ResponseRecvEventRewardAll, which
        // reuses the original ResponseMissionRewardAll::Recieve decoder.
        ["recieveList"] = new JArray(grants.Select(g => new JObject { ["limitOver"] = false,
            ["itemType"] = g.Type, ["itemId"] = g.Id, ["itemCnt"] = g.Count }))
    };

    /// <summary>Read-only prizes for StealRankingRewardDialog. Native types 3/2
    /// are team/individual ranking; type 0 remains the contribution claim list.</summary>
    public static JArray RankingMaster(IEnumerable<ScrambleRankingReward> rewards, int round,
        Func<ScrambleGrant, string> rewardName) => new(rewards.Where(r => r.Round == round)
        .OrderBy(r => r.Kind).ThenBy(r => r.MinimumRank).SelectMany(r => r.Grants.Take(4).Select((grant, i) => new JObject
        {
            ["eventId"] = 23, ["eventNo"] = round,
            // Display-only IDs cannot overlap any claimable contribution tier.
            ["rewardNo"] = 1000 + round * 1000 + r.RewardNo * 10 + i,
            ["rewardName"] = rewardName(grant),
            ["description"] = r.Kind == ScrambleRankingKind.Team ? "Team Ranking" : "Team Contribution Ranking",
            // The native list groups up to four prizes by the upper rank bound
            // and derives the next bracket's lower bound from the previous one.
            ["clearConditionVal"] = r.MaximumRank, ["clearConditionVal2"] = r.MinimumRank,
            ["rewardType"] = grant.Type, ["rewardId"] = grant.Id, ["rewardCnt"] = grant.Count,
            ["dispUnit"] = grant.Type is 3 or 4 ? 0 : 1,
            ["dispOrder"] = r.MinimumRank * 10 + i,
            ["rankingType"] = r.Kind == ScrambleRankingKind.Team ? 3 : 2, ["rankingCondition"] = 0
        })));

    public static JObject ExpeditionResult(ScrambleExpedition trip, ScrambleStandingsSnapshot standings,
        string publicUserId, IReadOnlyList<ScrambleGrant> awarded)
    {
        if (!trip.Claimed || trip.Cancelled || trip.Round != standings.Round || trip.Team is < 1 or > 3 ||
            trip.TargetTeam is < 1 or > 3 || trip.TargetTeam == trip.Team)
            throw new ScrambleException("No completed expedition result exists.");
        var current = standings.Players.Single(p => p.UserId == publicUserId && p.Team == trip.Team);
        int previousRank = trip.PreviousContribution == 0 ? 0 : 1 + standings.Players.Count(p => p.Team == trip.Team && p.UserId != publicUserId &&
            (p.Contribution > trip.PreviousContribution || p.Contribution == trip.PreviousContribution &&
                (p.LastContributionAt < trip.PreviousContributionAt || p.LastContributionAt == trip.PreviousContributionAt &&
                    StringComparer.Ordinal.Compare(p.UserId, publicUserId) < 0)));
        long basic = checked((long)trip.Power * 10);
        return new()
        {
            ["stealResultType"] = 0,
            ["natureEventPoint"] = basic, ["eventPoint"] = trip.AddedContribution, ["eventPointUpItemId"] = 0,
            ["userStealResultData"] = new JObject { ["rewardYoukaiId"] = awarded.FirstOrDefault(g => g.Type == 2)?.Id ?? 0,
                ["exp"] = trip.ExperiencePerMember, ["power"] = trip.Power, ["addEventValue"] = trip.AddedContribution,
                ["noRateAddEventValue"] = basic, ["prevRank"] = previousRank, ["rank"] = current.Rank,
                ["eventValue"] = trip.ResultContribution, ["prevEventValue"] = trip.PreviousContribution, ["eventValueUpdateFlg"] = 1 },
            ["teamStealResultData"] = new JObject { ["mySummaryId"] = 94 + (trip.Round - 1) * 3 + trip.Team - 1,
                ["myAddValue"] = trip.AddedPresents, ["doubleUpId"] = trip.DoubleUpId, ["noRateAddValue"] = trip.Power,
                ["myTotalValue"] = standings.Teams.Single(t => t.Team == trip.Team).Presents,
                ["targetSummaryId"] = 94 + (trip.Round - 1) * 3 + trip.TargetTeam - 1, ["targetAddValue"] = -trip.AddedPresents },
            ["beforeUserYoukaiList"] = trip.BeforeYoukai.DeepClone(), ["userYoukaiResultList"] = trip.YoukaiResults.DeepClone(),
            ["userItemResultList"] = new JArray(awarded.Select(g => new JObject { ["itemType"] = g.Type,
                ["itemId"] = g.Id, ["itemCnt"] = g.Count, ["newFlg"] = 0 }))
        };
    }
}
