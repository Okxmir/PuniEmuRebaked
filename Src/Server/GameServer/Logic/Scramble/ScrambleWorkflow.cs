namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScramblePlayerAccount(string PublicId, ScrambleSave Save,
    IReadOnlyDictionary<string, object?> Tables, IReadOnlySet<long> ActiveBattleMembers);
public sealed record ScrambleOwnedExpeditionTeam(IReadOnlyList<ScrambleRosterMember> Members,
    ScrambleExpeditionParameters Parameters);

public interface IScrambleRepository
{
    Task<IAsyncDisposable> LockAccountAsync(string accountKey);
    Task<ScramblePlayerAccount> ReadAsync(string accountKey);
    Task CommitAsync(string accountKey, ScramblePlayerAccount before, ScrambleSave save, IReadOnlyList<ScrambleGrant> grants, int? enterMapId = null);
    Task<IReadOnlyList<ScrambleParticipant>> ReadParticipantsAsync();
    ScrambleOwnedExpeditionTeam ResolveOwnedTeam(ScramblePlayerAccount account, ScramblePoint point, int watchId, IReadOnlyList<long> requestedIds);
}

/// <summary>
/// Shared workflow used by native requests. Account locking spans reads,
/// authoritative calculations and the durable wallet+receipt write. The event
/// gate prevents final ranking settlement from racing a contribution commit.
/// </summary>
public sealed class ScrambleWorkflow(ScrambleCalendar calendar,
    IScrambleRepository repository, ScrambleStandingsArchive archive, IReadOnlyList<ScrambleReward> contributionRewards,
    IReadOnlyList<ScrambleRankingReward> rankingRewards, IReadOnlyList<ScrambleMission> missions,
    Func<int, int, ScramblePoint> resolvePoint, Func<ScramblePoint, ScrambleExpeditionEstimate, ScrambleOutcome> rollOutcome,
    Func<int> drawTribe, bool capturesAbandonBattles = false)
{
    private readonly SemaphoreSlim _eventGate = new(1, 1);
    public ScrambleCalendar Calendar => calendar;

    // GameEnd already owns the common account lease. Keep the event gate
    // through its detached ordinary-loot + contribution + replay commit too.
    public async Task<IAsyncDisposable> EnterBattleCommitAsync()
    {
        await _eventGate.WaitAsync();
        return new EventLease(_eventGate);
    }

    private sealed class EventLease(SemaphoreSlim gate) : IAsyncDisposable
    {
        private bool disposed;
        public ValueTask DisposeAsync() { if (!disposed) { disposed = true; gate.Release(); } return ValueTask.CompletedTask; }
    }

    public Task<ScrambleMutation<int>> SelectTeamAsync(string key, int summaryId, long now)
    {
        var phase = calendar.At(now);
        int team = summaryId - (94 + (phase.Round - 1) * 3) + 1;
        // The APK's SGS callback reloads the map from the saved nowStageId;
        // returning mapId alone does not move it. Commit location with selection.
        return Change(key, account => ScrambleRules.SelectTeam(
                ScrambleRoundTransition.RefreshLocation(account.Save, phase, account.Tables), phase, now, team),
            enterMapId: team is >= 1 and <= 3 ? phase.MapId(team) : null);
    }

    public Task<ScrambleMutation<ScrambleExpedition>> StartAsync(string key, int pointId, int watchId,
        IReadOnlyList<long> ids, long now) => Change(key, account =>
    {
        var point = resolvePoint(pointId, ScrambleTargets.Get(account.Save, pointId));
        var team = repository.ResolveOwnedTeam(account, point, watchId, ids);
        return ScrambleRules.StartExpedition(account.Save, calendar.At(now), now, point, watchId,
            team.Members, capturesAbandonBattles ? new HashSet<long>() : account.ActiveBattleMembers, team.Parameters,
            () => rollOutcome(point, ScrambleRules.Estimate(point, team.Parameters)));
    });

    public Task<ScrambleMutation<ScrambleExpedition>> StopAsync(string key, int point, long now) =>
        Change(key, account => ScrambleRules.StopExpedition(account.Save, point, now));

    public Task<ScrambleMutation<ScrambleExpedition>> ClaimExpeditionAsync(string key, int point, long now) =>
        Change(key, account =>
        {
            var claimed = ScrambleRules.ClaimExpedition(account.Save, point, now);
            return claimed with { Save = ScrambleTargets.AfterClaim(claimed, drawTribe) };
        });

    public Task<ScrambleMutation<IReadOnlyList<ScrambleReceipt>>> ClaimContributionAsync(string key, int round, int? rewardNo, long now) =>
        Change(key, account => ScrambleRules.ClaimContributionRewards(account.Save, round, now, contributionRewards, rewardNo));

    public Task<ScrambleMutation<IReadOnlyList<ScrambleReceipt>>> ClaimMissionsAsync(string key, int round, int? missionId, long now) =>
        Change(key, account => ScrambleRules.ClaimMissionRewards(account.Save, round, now, missions, missionId));

    // The legacy Claim All handler already owns the same account lease. Keep
    // each Christmas wallet/replay receipt durable without taking it twice.
    public Task<ScrambleMutation<IReadOnlyList<ScrambleReceipt>>> ClaimMissionsOnLeaseAsync(string key, int round, int? missionId, long now) =>
        Change(key, account => ScrambleRules.ClaimMissionRewards(account.Save, round, now, missions, missionId), true);

    public Task<ScrambleMutation<IReadOnlyList<ScrambleReceipt>>> ClaimDecemberMissionsAsync(string key,
        int? missionId, long now, long globalSpirits, bool accountLeaseHeld = false) =>
        Change(key, account => ScrambleDecemberMissions.Claim(account.Save, account.Tables, calendar, now, globalSpirits, missionId), accountLeaseHeld);

    public Task<ScrambleMutation<bool>> MarkResultsReadAsync(string key, int round, long now) => Change<bool>(key, account =>
    {
        if (now < calendar.Round(round).EndAt || !account.Save.Rounds.TryGetValue(round, out var previous) || previous.Team == 0)
            throw new ScrambleException("No completed round results exist for this account.");
        var save = account.Save.Copy();
        bool replay = save.Round(round).ResultsRead;
        save.Round(round).ResultsRead = true;
        return new(save, [], true, replay);
    });

    public Task<ScrambleMutation<bool>> RememberTutorialAsync(string key, int eventNo, int tutorialId, int status,
        IReadOnlySet<(int EventNo, int TutorialId)> serverDefinitions, long now) => Change<bool>(key, account =>
    {
        var phase = calendar.At(now);
        if ((eventNo != 0 && eventNo != phase.Round) || !serverDefinitions.Contains((eventNo, tutorialId)) || status is < 0 or > 2)
            throw new ScrambleException("Unknown event tutorial.");
        var save = account.Save.Copy();
        string id = $"{eventNo}:{tutorialId}";
        int current = save.TutorialStates.GetValueOrDefault(id);
        if (status < current) throw new ScrambleException("A completed tutorial cannot be reset.");
        save.TutorialStates[id] = status;
        return new(save, [], true, current == status);
    });

    // GameEnd already owns the account/event leases. Share the same target
    // preparation with menu refreshes without acquiring either lease again.
    internal ScrambleSave PrepareTargets(ScrambleSave source, long now)
    {
        var phase = calendar.At(now);
        var unlocked = new List<int>();
        if (phase.IsOpen && source.Rounds.TryGetValue(phase.Round, out var round) && round.Team != 0)
        {
            int map = phase.MapId(round.Team);
            if (round.ClearedStages.Contains(map * 1000 + 23))
            {
                unlocked.Add(map * 1000 + 25);
                if (phase.IsLastDay(now)) unlocked.Add(map * 1000 + 27);
            }
            if (round.ClearedStages.Contains(map * 1000 + 24))
            {
                unlocked.Add(map * 1000 + 26);
                if (phase.IsLastDay(now)) unlocked.Add(map * 1000 + 28);
            }
        }
        return ScrambleTargets.Ensure(source, unlocked, drawTribe);
    }

    public Task<ScrambleMutation<ScrambleSave>> RefreshAsync(string key, long now) => Change<ScrambleSave>(key, account =>
    {
        var save = ScrambleRoundTransition.RefreshLocation(PrepareTargets(account.Save, now), calendar.At(now), account.Tables);
        string stageTable = account.Tables.TryGetValue("ywp_user_stage", out var rawStages) && rawStages != null
            ? Newtonsoft.Json.Linq.JToken.FromObject(rawStages).ToObject<string>() ?? "" : "";
        string stageRows = "*" + stageTable;
        bool needsStageRepair = ScrambleTargets.UnlockedStageIds(save).Any(id =>
            !stageRows.Contains("*" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|", StringComparison.Ordinal));
        bool unchanged = save.TargetTribes.Count == account.Save.TargetTribes.Count && !needsStageRepair &&
            save.StoryStageId == account.Save.StoryStageId && save.MapAccessRound == account.Save.MapAccessRound &&
            !ScrambleRoundTransition.NeedsStoryReturn(account.Tables, save) &&
            !ScrambleDevDecember.NeedsStoryReturn(account.Tables, save) && !ScrambleDevDecember.NeedsMirrorInitialization(account.Tables);
        return new(save, [], save, unchanged);
    });

    public async Task<ScrambleStandingsSnapshot> StandingsAsync(int round, long now)
    {
        await _eventGate.WaitAsync();
        try { return await StandingsLocked(round, now); }
        finally { _eventGate.Release(); }
    }

    // GameEnd already owns the event gate. Include its detached, not-yet-published
    // contribution in this display view without reacquiring the gate or creating
    // a final archive before the durable battle commit succeeds.
    internal async Task<Newtonsoft.Json.Linq.JObject> BattleResultViewOnLeaseAsync(
        string publicId, ScrambleSave finished, int round, long now)
    {
        var participants = (await repository.ReadParticipantsAsync()).Select(p =>
            p.UserId == publicId ? p with { Save = finished } : p).ToArray();
        var standings = ScrambleStandings.Live(calendar, round, now, participants);
        return ScrambleBattleResultProjection.Build(standings, publicId, rankingRewards, calendar.Round(round).EndAt, now);
    }

    public async Task<(ScrambleSave Save, IReadOnlyList<ScrambleGrant> Grants, ScrambleStandingsSnapshot? Standings)> OpenEventAsync(string key, long now)
    {
        await RefreshAsync(key, now);
        int unread;
        ScrambleSave save;
        int[] finishedPreviousTrips;
        await using (var lease = await repository.LockAccountAsync(key))
        {
            save = (await repository.ReadAsync(key)).Save;
            finishedPreviousTrips = save.Expeditions.Values.Where(t => !t.Claimed && !t.Cancelled && now >= t.RoundEndAt && now >= t.FinishAt)
                .Select(t => t.PointId).ToArray();
            unread = ScrambleRoundTransition.UnreadRound(calendar, save, now);
        }
        // Old maps close at the round boundary. Collect their finished trips
        // before opening results so the reserved roster cannot get stranded.
        foreach (int point in finishedPreviousTrips)
            save = (await ClaimExpeditionAsync(key, point, now)).Save;
        if (unread == 0)
        {
            await EnterCurrentMapAsync(key, now);
            return (save, [], null);
        }
        var claimed = await ClaimRankingAsync(key, unread, now);
        return (claimed.Save, claimed.Grants, await StandingsAsync(unread, now));
    }

    public async Task<ScrambleMutation<IReadOnlyList<ScrambleReceipt>>> ClaimRankingAsync(string key, int round, long now)
    {
        await using var accountLock = await repository.LockAccountAsync(key);
        await _eventGate.WaitAsync();
        try
        {
            if (now < calendar.Round(round).EndAt) throw new ScrambleException("The round has not closed yet.");
            var snapshot = await StandingsLocked(round, now);
            var account = await repository.ReadAsync(key);
            var result = ScrambleStandings.ClaimRankingRewards(account.Save, calendar, snapshot, account.PublicId, now, rankingRewards);
            if (!result.Replay) await repository.CommitAsync(key, account, result.Save, result.Grants);
            return result;
        }
        finally { _eventGate.Release(); }
    }

    private async Task<ScrambleStandingsSnapshot> StandingsLocked(int round, long now)
    {
        // No other account locks are taken while holding the event gate.
        var participants = await repository.ReadParticipantsAsync();
        return now < calendar.Round(round).EndAt ? ScrambleStandings.Live(calendar, round, now, participants) :
            archive.OpenOrCreate(round, now, () => ScrambleStandings.CloseRound(calendar, round, now, participants));
    }

    private async Task EnterCurrentMapAsync(string key, long now)
    {
        await using var accountLock = await repository.LockAccountAsync(key);
        await _eventGate.WaitAsync();
        try
        {
            var phase = calendar.At(now);
            var account = await repository.ReadAsync(key);
            if (phase.IsOpen && account.Save.Rounds.TryGetValue(phase.Round, out var round) && round.Team is >= 1 and <= 3)
                await repository.CommitAsync(key, account, account.Save, [], phase.MapId(round.Team));
        }
        finally { _eventGate.Release(); }
    }

    private async Task<ScrambleMutation<T>> Change<T>(string key, Func<ScramblePlayerAccount, ScrambleMutation<T>> transition,
        bool accountLeaseHeld = false, int? enterMapId = null)
    {
        await using var accountLock = accountLeaseHeld ? null : await repository.LockAccountAsync(key);
        await _eventGate.WaitAsync();
        try
        {
            var account = await repository.ReadAsync(key);
            var result = transition(account);
            // Selection retries also repair accounts that joined with the old
            // DLL, without resetting their chosen team or event progression.
            if (!result.Replay || enterMapId != null)
                await repository.CommitAsync(key, account, result.Save, result.Grants, enterMapId);
            return result;
        }
        finally { _eventGate.Release(); }
    }
}
