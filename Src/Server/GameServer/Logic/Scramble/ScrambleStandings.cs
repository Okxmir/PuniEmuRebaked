namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScrambleParticipant(string UserId, string Name, long IconId, long TitleId, long YoukaiId, ScrambleSave Save);
public sealed record ScramblePlayerStanding(string UserId, string Name, long IconId, long TitleId, long YoukaiId,
    int Team, int Rank, long Contribution, long LastContributionAt);
public sealed record ScrambleTeamStanding(int Team, int SummaryId, int Rank, long Presents);
public sealed record ScrambleStandingsSnapshot(long EventStartedAt, int Round, long ClosedAt,
    IReadOnlyList<ScrambleTeamStanding> Teams, IReadOnlyList<ScramblePlayerStanding> Players);
public enum ScrambleRankingKind { Team, Individual }
public sealed record ScrambleRankingReward(int Round, int RewardNo, ScrambleRankingKind Kind,
    int MinimumRank, int MaximumRank, IReadOnlyList<ScrambleGrant> Grants);

public static class ScrambleStandings
{
    public static ScrambleStandingsSnapshot CloseRound(ScrambleCalendar calendar, int roundNumber, long now,
        IEnumerable<ScrambleParticipant> participants)
    {
        var phase = calendar.Round(roundNumber);
        if (now < phase.EndAt) throw new ScrambleException("The round has not closed yet.");
        return Build(calendar, roundNumber, phase.EndAt, participants);
    }

    public static ScrambleStandingsSnapshot Live(ScrambleCalendar calendar, int roundNumber, long now,
        IEnumerable<ScrambleParticipant> participants) => Build(calendar, roundNumber,
            Math.Min(now, calendar.Round(roundNumber).EndAt), participants);

    private static ScrambleStandingsSnapshot Build(ScrambleCalendar calendar, int roundNumber, long cutoff,
        IEnumerable<ScrambleParticipant> participants)
    {
        var phase = calendar.Round(roundNumber);
        var people = participants.ToArray();
        if (people.Select(p => p.UserId).Distinct(StringComparer.Ordinal).Count() != people.Length ||
            people.Any(p => string.IsNullOrWhiteSpace(p.UserId)))
            throw new ScrambleException("Duplicate or missing participant identity.");
        var players = new List<ScramblePlayerStanding>();
        long[] balances = new long[3];
        var movements = new List<(int Team, string UserId, string ReceiptId, ScramblePresentMovement Movement)>();
        foreach (var person in people)
        {
            if (!person.Save.Rounds.TryGetValue(roundNumber, out var original) || original.Team == 0) continue;
            if (original.Team is < 1 or > 3 || original.Contribution < 0 || original.JoinedAt >= phase.EndAt)
                throw new ScrambleException("Invalid round participation.");
            var round = person.Save.Copy().Round(roundNumber);
            // Older saves contain only aggregate counters. Remove the recorded
            // movements before calculating that historical baseline, otherwise
            // the same gifts would be counted in both it and the new ledger.
            foreach (var receipt in person.Save.Receipts.Where(r => r.Value.Round == roundNumber && r.Value.PresentMovement != null))
            {
                var movement = receipt.Value.PresentMovement!;
                if (movement.Presents < 0 || movement.EffectiveAt < phase.StartAt || movement.EffectiveAt >= phase.EndAt ||
                    movement.Source is not (ScramblePresentSource.Battle or ScramblePresentSource.Capture or ScramblePresentSource.Plunder) ||
                    (movement.Source == ScramblePresentSource.Battle ? movement.TargetTeam != 0 :
                        movement.TargetTeam is < 1 or > 3 || movement.TargetTeam == round.Team))
                    throw new ScrambleException("Invalid team present movement.");
                switch (movement.Source)
                {
                    case ScramblePresentSource.Battle: round.BattlePresents = checked(round.BattlePresents - movement.Presents); break;
                    case ScramblePresentSource.Capture: round.CapturePresents = checked(round.CapturePresents - movement.Presents); break;
                    case ScramblePresentSource.Plunder: round.PlunderPresents = checked(round.PlunderPresents - movement.Presents); break;
                }
                if (movement.TargetTeam != 0)
                {
                    long transferred = round.StolenFromTeams.GetValueOrDefault(movement.TargetTeam);
                    round.StolenFromTeams[movement.TargetTeam] = checked(transferred - movement.Presents);
                }
                if (movement.EffectiveAt <= cutoff) movements.Add((round.Team, person.UserId, receipt.Key, movement));
            }
            if (round.BattlePresents < 0 || round.CapturePresents < 0 || round.PlunderPresents < 0)
                throw new ScrambleException("The team present ledger does not match the saved counters.");
            balances[round.Team - 1] = checked(balances[round.Team - 1] + round.BattlePresents + round.CapturePresents + round.PlunderPresents);
            foreach (var transfer in round.StolenFromTeams)
            {
                if (transfer.Key is < 1 or > 3 || transfer.Key == round.Team || transfer.Value < 0)
                    throw new ScrambleException("Invalid team transfer.");
                balances[transfer.Key - 1] = checked(balances[transfer.Key - 1] - transfer.Value);
            }
            // Completed expeditions count at their finish time even while the
            // owner is offline. Their inventory remains behind the claim receipt.
            // Use the same movement identity/time before and after collection.
            foreach (var trip in person.Save.Expeditions.Values.Where(t => t.Round == roundNumber &&
                         t.Team == round.Team && !t.Claimed && !t.Cancelled && t.FinishAt <= cutoff && t.FinishAt < phase.EndAt))
            {
                if (trip.TargetTeam is < 1 or > 3 || trip.TargetTeam == round.Team || trip.Power < 0 || trip.Multiplier <= 0)
                    throw new ScrambleException("Invalid pending expedition.");
                long presents = checked((long)trip.Power * trip.Multiplier);
                long contribution = checked((long)trip.Power * 10 * (100000L + trip.ContributionBonusUnits) / 100000);
                round.Contribution = checked(round.Contribution + contribution);
                movements.Add((round.Team, person.UserId, $"expedition:{trip.Id}",
                    new(trip.Plunder ? ScramblePresentSource.Plunder : ScramblePresentSource.Capture,
                        presents, trip.TargetTeam, trip.FinishAt)));
                round.LastContributionAt = Math.Max(round.LastContributionAt, trip.FinishAt);
            }
            players.Add(new(person.UserId, person.Name, person.IconId, person.TitleId, person.YoukaiId,
                round.Team, 0, round.Contribution, round.LastContributionAt));
        }
        // A displayed zero is a real zero, not a hidden negative debt. Debit
        // each theft at its event time and floor its victim immediately, so
        // later captures, plunders and battle gifts always credit their team.
        for (int i = 0; i < balances.Length; i++) balances[i] = Math.Max(0, balances[i]);
        foreach (var entry in movements.OrderBy(m => m.Movement.EffectiveAt)
                     .ThenBy(m => m.UserId, StringComparer.Ordinal).ThenBy(m => m.ReceiptId, StringComparer.Ordinal))
        {
            balances[entry.Team - 1] = checked(balances[entry.Team - 1] + entry.Movement.Presents);
            if (entry.Movement.TargetTeam != 0)
                balances[entry.Movement.TargetTeam - 1] = Math.Max(0,
                    checked(balances[entry.Movement.TargetTeam - 1] - entry.Movement.Presents));
        }
        var ordered = new List<ScramblePlayerStanding>();
        foreach (var team in players.GroupBy(p => p.Team))
        {
            int position = 0;
            foreach (var player in team.OrderByDescending(p => p.Contribution).ThenBy(p => p.LastContributionAt)
                         .ThenBy(p => p.UserId, StringComparer.Ordinal))
                ordered.Add(player with { Rank = player.Contribution > 0 ? ++position : 0 });
        }
        var teams = Enumerable.Range(1, 3).OrderByDescending(t => balances[t - 1]).ThenBy(t => t)
            .Select((t, i) => new ScrambleTeamStanding(t, phase.SummaryId(t), i + 1, Math.Max(0, balances[t - 1]))).ToArray();
        return new(calendar.StartedAt, roundNumber, cutoff, teams, ordered);
    }

    public static ScrambleMutation<IReadOnlyList<ScrambleReceipt>> ClaimRankingRewards(ScrambleSave source,
        ScrambleCalendar calendar, ScrambleStandingsSnapshot result, string userId, long now,
        IEnumerable<ScrambleRankingReward> catalog)
    {
        if (result.EventStartedAt != calendar.StartedAt || result.Round is < 1 or > 5 ||
            result.ClosedAt != calendar.Round(result.Round).EndAt || now < result.ClosedAt)
            throw new ScrambleException("Final round results are not available.");
        var save = source.Copy();
        var player = result.Players.SingleOrDefault(p => p.UserId == userId)
            ?? throw new ScrambleException("No participation exists in these results.");
        if (!save.Rounds.TryGetValue(result.Round, out var round) || round.Team != player.Team)
            throw new ScrambleException("The results do not match this account's team.");
        var rows = catalog.Where(r => r.Round == result.Round).ToArray();
        if (rows.Select(r => r.RewardNo).Distinct().Count() != rows.Length ||
            rows.Any(r => r.MinimumRank <= 0 || r.MaximumRank < r.MinimumRank))
            throw new ScrambleException("Invalid ranking reward catalog.");
        var receipts = new List<ScrambleReceipt>();
        foreach (var kind in Enum.GetValues<ScrambleRankingKind>())
        {
            int rank = kind == ScrambleRankingKind.Individual ? player.Rank :
                result.Teams.Single(t => t.Team == player.Team).Rank;
            if (rank == 0) continue;
            var eligible = rows.Where(r => r.Kind == kind && rank >= r.MinimumRank && rank <= r.MaximumRank).ToArray();
            if (eligible.Length > 1) throw new ScrambleException("Overlapping ranking reward brackets.");
            if (eligible.Length == 0) continue;
            var reward = eligible[0];
            if (reward.Grants.Any(g => g.Count <= 0 || g.Type is not (1 or 2 or 3 or 4 or 12 or 13)))
                throw new ScrambleException("Invalid ranking reward.");
            string id = $"ranking:{result.Round}:{kind}";
            if (save.Receipts.ContainsKey(id)) continue;
            var receipt = new ScrambleReceipt { Id = id, Round = result.Round, RewardNo = reward.RewardNo,
                CreatedAt = now, Grants = reward.Grants.ToList() };
            save.Receipts.Add(id, receipt); receipts.Add(receipt);
        }
        return new(save, receipts.SelectMany(r => r.Grants).ToArray(), receipts, receipts.Count == 0);
    }
}
