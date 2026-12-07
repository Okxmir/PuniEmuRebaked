namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Server-owned values loaded from the selected point's master row, not HTTP parameters.</summary>
public sealed record ScramblePoint(int PointId, int Round, int Team, int TargetTeam,
    int RequiredBoss, bool Plunder, int TargetBreed, int BaseSeconds, int HpCoefficient, int AttackCoefficient);

public sealed record ScrambleExpeditionParameters(int Hp, int Attack, int ContributionBonusUnits = 0);
public sealed record ScrambleExpeditionEstimate(int Power, int Seconds);
public sealed record ScrambleOutcome(int DoubleUpId, int Multiplier, IReadOnlyList<ScrambleGrant> Grants, int ExperiencePerMember = 0);
public sealed record ScrambleMutation<T>(ScrambleSave Save, IReadOnlyList<ScrambleGrant> Grants, T Value, bool Replay = false);
public sealed record ScrambleBattleResult(long Presents, long Contribution, bool Defense);
public sealed record ScrambleRankingEntry(string UserId, int Team, long Contribution, long LastContributionAt);
public sealed record ScrambleRank(int Rank, ScrambleRankingEntry Player);
public sealed record ScrambleReward(int Round, int RewardNo, long RequiredContribution, IReadOnlyList<ScrambleGrant> Grants);
public enum ScrambleMetric { Contribution, Presents, Wins, Defenses, Captures, Plunders, ClearedStages }
public sealed record ScrambleMission(int Round, int MissionId, ScrambleMetric Metric, long Target, IReadOnlyList<ScrambleGrant> Grants);

/// <summary>
/// Pure transitions. The host commits the returned save and grants in ONE durable transaction.
/// No input save is mutated, including on failure. Native route wiring is separate.
/// </summary>
public static class ScrambleRules
{
    public static ScrambleMutation<ScrambleBattleResult> RecordBattle(ScrambleSave source,
        ScrambleBattle battle, string serverRequestId, long now, bool won, int collectedPresents)
    {
        if (battle.Round is < 1 or > 5 || battle.Team is < 1 or > 3 ||
            battle.StageId / 1000 != 3901 + (battle.Round - 1) * 3 + battle.Team - 1 ||
            battle.StageId % 1000 is not (>= 1 and <= 24 or 29 or 30) ||
            string.IsNullOrWhiteSpace(serverRequestId) || serverRequestId.Length > 128 ||
            battle.StartedAt <= 0 || battle.StartedAt >= battle.RoundEndAt || now < battle.StartedAt ||
            battle.FriendBonus is < 0 or > 15 || battle.MaximumPresents < 0 ||
            battle.DefenseContribution is < 0 or > 10000000 || battle.ContributionBonusUnits is < 0 or > 10000000)
            throw new ScrambleException("Invalid server battle context.");
        var save = source.Copy();
        var round = RequireTeam(save, battle.Round, battle.Team);
        string receiptId = $"battle:{serverRequestId}";
        if (save.Receipts.ContainsKey(receiptId)) return new(save, [], new(0, 0, false), true);
        if (collectedPresents < 0 || collectedPresents > battle.MaximumPresents)
            throw new ScrambleException("Invalid collected present count.");
        // Losing does not keep collected presents. Finishing after the event deadline
        // still lets the normal battle handler grant its ordinary rewards, but must
        // not change the completed round's ranking.
        if (!won || now >= battle.RoundEndAt) return new(save, [], new(0, 0, false));
        bool defense = battle.InvaderSummaryId != 0;
        int summaryStart = 94 + (battle.Round - 1) * 3;
        if (defense && (battle.InvaderSummaryId < summaryStart || battle.InvaderSummaryId > summaryStart + 2 ||
                        battle.InvaderSummaryId == summaryStart + battle.Team - 1))
            throw new ScrambleException("Invalid opposing invasion team.");
        var score = BattleScore(battle, collectedPresents);
        long presents = score.Presents, contribution = score.Contribution;
        round.BattlePresents = checked(round.BattlePresents + presents);
        round.Contribution = checked(round.Contribution + contribution);
        round.Wins = checked(round.Wins + 1);
        if (defense) round.Defenses = checked(round.Defenses + 1);
        round.ClearedStages.Add(battle.StageId);
        round.LastContributionAt = Math.Max(round.LastContributionAt, now);
        save.Receipts.Add(receiptId, new ScrambleReceipt { Id = receiptId, Round = battle.Round, CreatedAt = now,
            PresentMovement = new(ScramblePresentSource.Battle, presents, 0, now) });
        return new(save, [], score);
    }

    public static ScrambleBattleResult BattleScore(ScrambleBattle battle, int collectedPresents)
    {
        if (collectedPresents < 0 || collectedPresents > battle.MaximumPresents || battle.FriendBonus is < 0 or > 15 ||
            battle.DefenseContribution is < 0 or > 10000000 || battle.ContributionBonusUnits is < 0 or > 10000000)
            throw new ScrambleException("Invalid collected present count or battle bonus.");
        bool defense = battle.InvaderSummaryId != 0;
        long presents = checked((long)collectedPresents + battle.FriendBonus);
        long defendedContribution = checked(presents * 10 + (defense ? battle.DefenseContribution : 0));
        // APK64 PuzzleEventData::calculateContribution first adds defense.
        // Its tail call to setSkillAddContribution then adds CEIL of the named
        // Yo-kai percentage on that defended contribution (not on raw presents).
        long contribution = checked(defendedContribution +
            (checked(defendedContribution * battle.ContributionBonusUnits) + 99999) / 100000);
        return new(presents, contribution, defense);
    }

    public static ScrambleMutation<int> SelectTeam(ScrambleSave source, ScramblePhase phase, long now, int team)
    {
        RequireOpen(phase, now);
        if (team is < 1 or > 3) throw new ScrambleException("Choose one of the three teams.");
        var save = source.Copy();
        var round = save.Round(phase.Round);
        if (round.Team != 0)
        {
            if (round.Team != team) throw new ScrambleException("Your team is fixed until the next round.");
            return new(save, [], phase.SummaryId(team), true);
        }
        round.Team = team;
        round.JoinedAt = now;
        return new(save, [], phase.SummaryId(team));
    }

    public static ScrambleExpeditionEstimate Estimate(ScramblePoint point, ScrambleExpeditionParameters parameters)
    {
        if (parameters.Hp < 0 || parameters.Attack < 0 || point.BaseSeconds <= 0 ||
            point.HpCoefficient < 0 || point.AttackCoefficient <= 0)
            throw new ScrambleException("Invalid expedition parameters.");
        // APK64 DeckScene::updateDeckStatus (0x4b6c49c..0x4b6c4f4):
        // time = base - HP * coefficient / 100000; power = ATK * coefficient / 100.
        long power = (long)parameters.Attack * point.AttackCoefficient / 100;
        long duration = point.BaseSeconds - (long)parameters.Hp * point.HpCoefficient / 100000;
        // Mt. Wildwood explicitly distinguishes a maximum duration from the absence
        // of a minimum captured amount. A very weak team can therefore return zero.
        return new(checked((int)Math.Max(0, power)), checked((int)Math.Max(1, duration)));
    }

    public static ScrambleMutation<ScrambleExpedition> StartExpedition(
        ScrambleSave source, ScramblePhase phase, long now, ScramblePoint point, int watchId,
        IReadOnlyList<ScrambleRosterMember> members, IReadOnlySet<long> activeBattleMembers,
        ScrambleExpeditionParameters parameters, Func<ScrambleOutcome> rollOutcome)
    {
        RequireOpen(phase, now);
        if (point.Round != phase.Round || point.Team is < 1 or > 3 || point.TargetTeam is < 1 or > 3 ||
            point.TargetTeam == point.Team || point.PointId / 1000 != phase.MapId(point.Team) ||
            point.PointId % 1000 is < 25 or > 28)
            throw new ScrambleException("This expedition does not belong to the current round.");
        if (point.Plunder != (point.PointId % 1000 is 27 or 28))
            throw new ScrambleException("Invalid expedition type.");
        var save = source.Copy();
        var round = RequireTeam(save, phase.Round, point.Team);
        if (!round.ClearedStages.Contains(point.RequiredBoss))
            throw new ScrambleException("Clear the corresponding boss first.");
        if (point.Plunder && !phase.IsLastDay(now))
            throw new ScrambleException("Plunder opens on the last day of the round.");
        long[] ids = members.Select(m => m.Id).ToArray();
        if (ids.Length is < 1 or > 5 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length ||
            members.Any(m => m.Level is < 1 or > 50 || m.Hp <= 0 || m.Attack <= 0))
            throw new ScrambleException("Choose up to five different owned Yo-kai.");
        if (save.Expeditions.TryGetValue(point.PointId, out var previous) && !previous.Claimed && !previous.Cancelled)
        {
            if (previous.Round == phase.Round && previous.Team == point.Team && previous.WatchId == watchId &&
                previous.YoukaiIds.SequenceEqual(ids)) return new(save, [], previous, true);
            throw new ScrambleException("An expedition is already assigned to this stage.");
        }
        if (ids.Any(activeBattleMembers.Contains) || ids.Intersect(ReservedYoukai(save)).Any())
            throw new ScrambleException("A selected Yo-kai is already in a battle or expedition.");
        var estimate = Estimate(point, parameters);
        // The original English client explicitly refuses an expedition whose
        // return would be too late for the current Scramble period.
        if (checked(now + estimate.Seconds) >= phase.EndAt)
            throw new ScrambleException("This Scramble round will end before the expedition can return.");
        ScrambleOutcome outcome = rollOutcome();
        if (outcome.Multiplier <= 0 || (!point.Plunder && outcome.Multiplier != 1) || outcome.ExperiencePerMember is < 0 or > 1000000)
            throw new ScrambleException("Invalid expedition outcome.");
        ValidateGrants(outcome.Grants);
        var expedition = new ScrambleExpedition
        {
            Id = Guid.NewGuid().ToString("N"), PointId = point.PointId, Round = phase.Round,
            Team = point.Team, TargetTeam = point.TargetTeam, TargetBreed = point.TargetBreed,
            WatchId = watchId, YoukaiIds = ids, StartedAt = now,
            FinishAt = checked(now + estimate.Seconds), RoundEndAt = phase.EndAt, Power = estimate.Power,
            DurationSeconds = estimate.Seconds, Plunder = point.Plunder,
            DoubleUpId = outcome.DoubleUpId, Multiplier = outcome.Multiplier,
            Grants = outcome.Grants.ToList(), ContributionBonusUnits = parameters.ContributionBonusUnits,
            ExperiencePerMember = outcome.ExperiencePerMember
        };
        save.Expeditions[point.PointId] = expedition;
        return new(save, [], expedition);
    }

    public static HashSet<long> ReservedYoukai(ScrambleSave save) => save.Expeditions.Values
        .Where(e => !e.Claimed && !e.Cancelled).SelectMany(e => e.YoukaiIds).ToHashSet();

    public static ScrambleMutation<ScrambleExpedition> StopExpedition(ScrambleSave source, int pointId, long now)
    {
        var save = source.Copy();
        if (!save.Expeditions.TryGetValue(pointId, out var expedition))
            throw new ScrambleException("No expedition exists for this stage.");
        if (expedition.Claimed) throw new ScrambleException("This expedition has already returned.");
        if (expedition.Cancelled) return new(save, [], expedition, true);
        if (now >= expedition.FinishAt) throw new ScrambleException("This expedition is ready to claim.");
        expedition.Cancelled = true;
        return new(save, [], expedition);
    }

    public static ScrambleMutation<ScrambleExpedition> ClaimExpedition(ScrambleSave source, int pointId, long now)
    {
        var save = source.Copy();
        if (!save.Expeditions.TryGetValue(pointId, out var expedition) || expedition.Cancelled)
            throw new ScrambleException("No active expedition exists for this stage.");
        if (expedition.Claimed) return new(save, [], expedition, true);
        if (now < expedition.FinishAt) throw new ScrambleException("This expedition has not returned yet.");
        var round = RequireTeam(save, expedition.Round, expedition.Team);
        expedition.AddedPresents = checked((long)expedition.Power * expedition.Multiplier);
        // Plunder roulette multiplies team presents, not the player's personal contribution.
        expedition.AddedContribution = checked((long)expedition.Power * 10 *
            (100000 + expedition.ContributionBonusUnits) / 100000);
        expedition.PreviousContribution = round.Contribution;
        expedition.PreviousContributionAt = round.LastContributionAt;
        round.Contribution = checked(round.Contribution + expedition.AddedContribution);
        expedition.ResultContribution = round.Contribution;
        if (expedition.Plunder)
        {
            round.Plunders++;
            round.PlunderPresents = checked(round.PlunderPresents + expedition.AddedPresents);
        }
        else
        {
            round.Captures++;
            round.CapturePresents = checked(round.CapturePresents + expedition.AddedPresents);
        }
        round.StolenFromTeams.TryGetValue(expedition.TargetTeam, out long stolen);
        round.StolenFromTeams[expedition.TargetTeam] = checked(stolen + expedition.AddedPresents);
        round.LastContributionAt = Math.Max(round.LastContributionAt, expedition.FinishAt);
        // The base loot was rolled at departure. Apply the prize uplift at
        // redemption so outstanding captures get it too, without rerolling
        // or modifying any expedition which has already been paid.
        expedition.Grants = expedition.Grants.Select(ScrambleYMoney.Boost).ToList();
        expedition.Claimed = true;
        expedition.ClaimedAt = now;
        save.Receipts[$"expedition:{expedition.Id}"] = new ScrambleReceipt
        {
            Id = $"expedition:{expedition.Id}", Round = expedition.Round, CreatedAt = now,
            Grants = expedition.Grants.ToList(),
            PresentMovement = new(expedition.Plunder ? ScramblePresentSource.Plunder : ScramblePresentSource.Capture,
                expedition.AddedPresents, expedition.TargetTeam, expedition.FinishAt)
        };
        return new(save, expedition.Grants.ToArray(), expedition);
    }

    public static ScrambleMutation<IReadOnlyList<ScrambleReceipt>> ClaimContributionRewards(
        ScrambleSave source, int roundNumber, long now, IEnumerable<ScrambleReward> catalog, int? rewardNo = null)
    {
        var save = source.Copy();
        if (!save.Rounds.TryGetValue(roundNumber, out var round) || round.Team == 0)
            throw new ScrambleException("No participation exists for this round.");
        var rows = catalog.Where(r => r.Round == roundNumber && (!rewardNo.HasValue || r.RewardNo == rewardNo))
            .OrderBy(r => r.RewardNo).ToArray();
        if (rewardNo.HasValue && rows.Length != 1) throw new ScrambleException("Unknown reward.");
        if (rows.Select(r => r.RewardNo).Distinct().Count() != rows.Length)
            throw new ScrambleException("Duplicate reward in the server catalog.");
        var receipts = new List<ScrambleReceipt>();
        foreach (var reward in rows)
        {
            string id = $"contribution:{roundNumber}:{reward.RewardNo}";
            if (save.Receipts.ContainsKey(id)) continue;
            if (round.Contribution < reward.RequiredContribution)
            {
                if (rewardNo.HasValue) throw new ScrambleException("Contribution target not reached.");
                continue;
            }
            ValidateGrants(reward.Grants);
            var receipt = new ScrambleReceipt
            {
                Id = id, Round = roundNumber, RewardNo = reward.RewardNo, CreatedAt = now,
                Grants = reward.Grants.ToList()
            };
            save.Receipts.Add(id, receipt);
            receipts.Add(receipt);
        }
        return new(save, receipts.SelectMany(r => r.Grants).ToArray(), receipts, receipts.Count == 0);
    }

    public static IReadOnlyList<ScrambleRank> Rank(IEnumerable<ScrambleRankingEntry> players) => players
        .Where(p => p.Team is >= 1 and <= 3 && p.Contribution > 0)
        .OrderByDescending(p => p.Contribution).ThenBy(p => p.LastContributionAt)
        .ThenBy(p => p.UserId, StringComparer.Ordinal)
        .Select((p, i) => new ScrambleRank(i + 1, p)).ToArray();

    public static long MissionProgress(ScrambleRoundSave round, ScrambleMetric metric) => metric switch
    {
        ScrambleMetric.Contribution => round.Contribution,
        ScrambleMetric.Presents => checked(round.BattlePresents + round.CapturePresents + round.PlunderPresents),
        ScrambleMetric.Wins => round.Wins,
        ScrambleMetric.Defenses => round.Defenses,
        ScrambleMetric.Captures => round.Captures,
        ScrambleMetric.Plunders => round.Plunders,
        ScrambleMetric.ClearedStages => round.ClearedStages.Count,
        _ => throw new ScrambleException("Unknown mission metric.")
    };

    public static ScrambleMutation<IReadOnlyList<ScrambleReceipt>> ClaimMissionRewards(
        ScrambleSave source, int roundNumber, long now, IEnumerable<ScrambleMission> catalog, int? missionId = null)
    {
        var save = source.Copy();
        if (!save.Rounds.TryGetValue(roundNumber, out var round) || round.Team == 0)
            throw new ScrambleException("No participation exists for this round.");
        var missions = catalog.Where(m => m.Round == roundNumber && (!missionId.HasValue || missionId == m.MissionId))
            .OrderBy(m => m.MissionId).ToArray();
        if (missionId.HasValue && missions.Length != 1) throw new ScrambleException("Unknown mission.");
        if (missions.Select(m => m.MissionId).Distinct().Count() != missions.Length || missions.Any(m => m.Target <= 0))
            throw new ScrambleException("Invalid mission catalog.");
        var receipts = new List<ScrambleReceipt>();
        foreach (var mission in missions)
        {
            string id = $"mission:{roundNumber}:{mission.MissionId}";
            if (save.Receipts.ContainsKey(id)) continue;
            if (MissionProgress(round, mission.Metric) < mission.Target)
            {
                if (missionId.HasValue) throw new ScrambleException("Mission target not reached.");
                continue;
            }
            ValidateGrants(mission.Grants);
            var receipt = new ScrambleReceipt { Id = id, Round = roundNumber, RewardNo = mission.MissionId,
                CreatedAt = now, Grants = mission.Grants.ToList() };
            save.Receipts.Add(id, receipt);
            receipts.Add(receipt);
        }
        return new(save, receipts.SelectMany(r => r.Grants).ToArray(), receipts, receipts.Count == 0);
    }

    private static ScrambleRoundSave RequireTeam(ScrambleSave save, int roundNumber, int team)
    {
        if (!save.Rounds.TryGetValue(roundNumber, out var round) || round.Team != team)
            throw new ScrambleException("Choose your team for this round first.");
        return round;
    }

    private static void RequireOpen(ScramblePhase phase, long now)
    {
        if (!phase.IsOpen || phase.IsEnded || phase.IsSettling || now < phase.StartAt || now >= phase.EndAt)
            throw new ScrambleException("This Scramble round is not open.");
    }

    private static void ValidateGrants(IEnumerable<ScrambleGrant> grants)
    {
        if (grants.Any(g => g.Count <= 0 || g.Type is not (1 or 2 or 3 or 4 or 12 or 13) ||
            (g.Type is 1 or 2 or 12 or 13 && g.Id <= 0)))
            throw new ScrambleException("Invalid reward in the server catalog.");
    }
}
