using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Battle integration. The host installs it only after validating the full event configuration.</summary>
public sealed class ScrambleRuntimeBattles(ScrambleWorkflow workflow, ScrambleRuntimeRepository repository,
    ScrambleStageCatalog stages, ScrambleChristmasBonuses bonuses, ScrambleFriendBonus friendBonus,
    IReadOnlyList<ScrambleReward> rewards, Func<bool> drawInvasion,
    Func<ScrambleStageDefinition, bool>? drawRare = null, Func<int, int>? chooseInvasionStage = null)
{
    public static ScrambleRuntimeBattles? Current { get; private set; }
    public ScrambleWorkflow Workflow => workflow;
    public ScrambleRuntimeMasters? Masters { get; init; }
    public ScrambleSpiritCommunity? SpiritCommunity { get; init; }
    public int InvasionMarker(int stageId)
    {
        var stage = stages.Get(stageId);
        int team = stage.InvaderSummaryId - 94 - (stage.Round - 1) * 3;
        if (team is < 0 or > 2) throw new InvalidDataException("Missing invasion team.");
        return new[] { 2152000, 2159000, 2159010 }[team];
    }
    public async Task<ScrambleSave> ReadSaveAsync(string key) => (await repository.ReadAsync(key)).Save;

    // Login, mapWarp and getEventMaster also send this optional table. Its
    // stored legacy value is not authoritative: remaining seconds must be
    // calculated at response time from the durable expedition deadline.
    public async Task<JArray> ProgressTableAsync(string key, long now) =>
        ScrambleProgressWire.Table(await ReadSaveAsync(key), now);

    public async Task<ScrambleSave> RequireMapAsync(string key, int mapId, long now)
    {
        var account = await repository.ReadAsync(key);
        if (Masters == null) throw new ScrambleException("The Christmas maps are not configured yet.");
        Masters.RequireMap(account.Save, mapId, now);
        return account.Save;
    }

    public static void Install(ScrambleRuntimeBattles instance)
    {
        if (Current != null && !ReferenceEquals(Current, instance)) throw new InvalidOperationException("A Christmas event is already installed.");
        Current = instance;
    }

    public async Task RequireAvailableMembersAsync(string key, IReadOnlyList<long> team)
    {
        var account = await repository.ReadAsync(key);
        if (ScrambleRules.ReservedYoukai(account.Save).Intersect(team).Any())
            throw new ScrambleException("A Yo-kai in this team is still away on a capture. Collect or cancel it first.");
    }

    public async Task<ScrambleBattle> PrepareAsync(string key, int stageId, IReadOnlyList<long> team,
        IEnumerable<string> visibleFriends, long now)
    {
        var account = await repository.ReadAsync(key);
        var phase = workflow.Calendar.At(now);
        var stage = stages.RequireAccessible(stageId, account.Save, phase, now);
        if (ScrambleRules.ReservedYoukai(account.Save).Intersect(team).Any())
            throw new ScrambleException("A Yo-kai in this team is still away on a capture.");
        bool invasion = stage.InvasionEnemies.Length > 0 && account.Save.Round(phase.Round).StageInvasions.GetValueOrDefault(stageId);
        long rare = !invasion && stage.RareEnemyId != 0 && drawRare?.Invoke(stage) == true ? stage.RareEnemyId : 0;
        long[] enemies = invasion ? stage.InvasionEnemies : rare == 0 ? stage.Enemies :
            stage.Enemies.Where(id => id % 100 != rare % 100).Append(rare).OrderBy(id => id % 100).ToArray();
        int bonus = bonuses.BattleContributionUnits(team, phase.Round), friends = friendBonus.Presents(visibleFriends);
        int defense = invasion ? stage.DefenseContribution : 0;
        // This is the representable native integer ceiling, not a historical
        // gameplay drop cap. Physical result validation is separate.
        long contributionCeilingBeforeBonus = (long)int.MaxValue * 100000 / (100000L + bonus);
        int maximum = checked((int)Math.Max(0, (contributionCeilingBeforeBonus - defense) / 10 - friends));
        return new ScrambleBattle { Round = phase.Round, Team = stage.Team, StageId = stageId,
            StartedAt = now, RoundEndAt = phase.EndAt, FriendBonus = friends, ContributionBonusUnits = bonus,
            MaximumPresents = maximum, DefenseContribution = defense,
            InvaderSummaryId = invasion ? stage.InvaderSummaryId : 0,
            EnemyIds = enemies.ToArray(), RareEnemyId = rare, ChristmasNightMatch = stages.IsChristmasNightMatch(enemies, team) };
    }

    public StageData StageData(int stageId, ScrambleBattle? battle = null)
    {
        var stage = stages.Get(stageId);
        if (battle != null && battle.StageId != stageId) throw new ScrambleException("Battle stage mismatch.");
        return new StageData { Enemy = (battle?.EnemyIds ?? stage.Enemies).Select(id => new EnemyStageEntry { EnemyId = id }).ToList(),
            FirstReward = [], ItemDrops = [], Menufunc = [], TutorialEdit = new(),
            AltUnlock = [stage.NextStageId],
            LockedStage = stage.HiddenStageId == 0 ? [] : [new LockedStageResultList {
                StageId = stage.HiddenStageId, OriginStageId = stageId, ConditionType = 1, Title = "Hidden Stage", Description = "" }] };
    }

    public int ReducedAttack(int attack, long enemyYoukaiId, IReadOnlyList<long> team, int round) =>
        bonuses.ReducedEnemyAttack(attack, enemyYoukaiId, team, round);

    // Caller must hold its account lease AND Workflow.EnterBattleCommitAsync,
    // and have activated an AccountTableEdit. This method stages, never flushes.
    public async Task ApplyFinishAsync(string key, ScrambleBattle battle, string requestId, long now,
        bool won, int collectedPresents, GameEndResponse response)
    {
        if (Puniemu.Src.UserDataManager.Logic.AccountTableEdit.Current?.For(key) == null)
            throw new InvalidOperationException("Christmas battle results require a detached account transaction.");
        var source = await repository.ReadAsync(key);
        var result = ScrambleRules.RecordBattle(source.Save, battle, requestId, now, won, collectedPresents);
        if (won && now < battle.RoundEndAt)
        {
            int hidden = stages.Get(battle.StageId).HiddenStageId;
            if (hidden != 0 && response.LockedStageResultList.Any(r => r.StageId == hidden))
                result.Save.Round(battle.Round).HiddenStages.Add(hidden);
        }
        var finishedSave = result.Save;
        if (won && battle.ChristmasNightMatch && now < battle.RoundEndAt && !result.Replay)
            finishedSave.FoughtKomaSantaWithSantaTeam = true;
        int? newDefense = ScrambleInvasions.AfterBattle(source.Save, result, battle, now, won, stages, drawInvasion,
            chooseInvasionStage ?? RandomNumberGenerator.GetInt32);
        finishedSave = workflow.PrepareTargets(finishedSave, now);
        var current = await UDM.GetEntireUserData(key);
        var patch = ScrambleRuntimeUserTables.Build(current, finishedSave, rewards);
        patch[ScrambleSave.StorageTable] = finishedSave;
        await UDM.SetYwpUserDictAsync(key, patch);
        response.EventPoint = 0;
        response.EventSubPoint = checked((int)result.Value.Contribution);
        response.EventTeamPoint = checked((int)result.Value.Presents);
        response.NatureEventPoint = won && now < battle.RoundEndAt ?
            result.Value.Presents * 10 + (battle.InvaderSummaryId != 0 ? battle.DefenseContribution : 0) : 0;
        // The native map reads this pair from ProtocolGameEnd on return from
        // battle: status 1 plays the attack cut-in for the specified stage.
        // The persistent defense marker remains in ywp_user_stage instead.
        response.EventStatus = newDefense.HasValue ? 1 : 0;
        response.EventStatusCode = newDefense.GetValueOrDefault();
        response.TeamEventButtonHiddenFlg = 0;
        response.ResponseCodeTeamEvent = ScrambleRoundTransition.Notification(workflow.Calendar, finishedSave, now);
        var rankingView = await workflow.BattleResultViewOnLeaseAsync(source.PublicId, finishedSave, battle.Round, now);
        response.ChristmasResultFields = rankingView.Properties().ToDictionary(p => p.Name, p => p.Value);
        // Refresh the APK's expedition cache in the same result that adds the
        // capture user-stage row. No event re-entry is required after the boss.
        response.ChristmasResultFields["ywp_user_steal_progress"] = ScrambleProgressWire.Table(finishedSave, now);
    }
}
