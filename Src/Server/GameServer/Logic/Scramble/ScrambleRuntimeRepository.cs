using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Production account adapter. Construction does not open a database or event clock.</summary>
public sealed class ScrambleRuntimeRepository(ScrambleChristmasBonuses bonuses,
    ScrambleExpeditionCalculator calculator, IReadOnlyDictionary<long, (int Rank, int Tribe)> youkai,
    IReadOnlyDictionary<int, int> skillGroups, IReadOnlyList<ScrambleReward> contributionRewards, bool capturesAbandonBattles = false) : IScrambleRepository
{
    public async Task<IAsyncDisposable> LockAccountAsync(string key) => await BattleSessionManager.AcquireAsync(key);

    public async Task<ScramblePlayerAccount> ReadAsync(string key)
    {
        var account = await UDM.GetAccountFromGdkeyAsync(key);
        var tables = account.YwpUserTables ?? throw new ScrambleException("Account tables are missing.");
        var frozen = JObject.FromObject(tables).ToObject<Dictionary<string, object?>>()!;
        var registry = frozen.TryGetValue("server_active_battle_sessions_v2", out var stored) && stored != null
            ? JToken.FromObject(stored).ToObject<BattleSessionManager.BattleSessionRegistry>() : null;
        long cutoff = DateTimeOffset.UtcNow.AddHours(-12).ToUnixTimeMilliseconds();
        var active = registry?.Sessions.Where(s => s.StartedAtUnixMs >= cutoff)
            .SelectMany(s => s.TeamYoukaiIds ?? []).ToHashSet() ?? [];
        return new(PublicId(account.UserId, account.CharacterId), ReadSave(frozen), frozen, active);
    }

    public async Task CommitAsync(string key, ScramblePlayerAccount before, ScrambleSave save, IReadOnlyList<ScrambleGrant> grants, int? enterMapId = null)
    {
        // The workflow already holds the common battle/account lease. Never
        // publish wallet changes separately from their private claim receipt.
        var source = ScrambleDevDecember.PrepareAccountMirrors(before.Tables, save);
        var patch = await ScrambleRewardApplication.BuildPatchAsync(key, source, save, grants);
        if (capturesAbandonBattles && save.Expeditions.Values.Any(t => !t.Claimed && !t.Cancelled &&
            (!before.Save.Expeditions.TryGetValue(t.PointId, out var old) || old.Id != t.Id)) &&
            before.Tables.TryGetValue("server_active_battle_sessions_v2", out var registryRaw) && registryRaw != null)
        {
            // Opening a capture abandons an unfinished previous battle. The
            // invalidation is committed with the reservation; a late GameEnd
            // can no longer credit that abandoned fight or reuse its roster.
            var registry = JToken.FromObject(registryRaw).ToObject<BattleSessionManager.BattleSessionRegistry>()!;
            registry.Sessions.Clear();
            patch["server_active_battle_sessions_v2"] = registry;
        }
        var merged = source.ToDictionary(p => p.Key, p => p.Value);
        foreach (var table in patch) merged[table.Key] = table.Value;
        foreach (var table in ScrambleRuntimeUserTables.Build(merged, save, contributionRewards, enterMapId)) patch[table.Key] = table.Value;
        await UDM.SetYwpUserDictDurableAsync(key, patch);
    }

    public async Task<IReadOnlyList<ScrambleParticipant>> ReadParticipantsAsync()
    {
        await UDM.RecoverPendingTableCommitsAsync();
        var participants = new List<ScrambleParticipant>();
        foreach (var account in await UDM.GetChristmasScrambleAccountsAsync())
        {
            if (account.YwpUserTables?.ContainsKey(ScrambleSave.StorageTable) != true) continue;
            var save = ReadSave(account.YwpUserTables);
            var user = account.YwpUserTables.TryGetValue("ywp_user_data", out var raw) && raw != null
                ? JObject.FromObject(raw) : new JObject();
            participants.Add(new(PublicId(account.UserId, account.CharacterId), user.Value<string>("playerName") ?? "",
                user.Value<long>("iconId"), user.Value<long>("titleId"), user.Value<long>("youkaiId"), save));
        }
        return participants;
    }

    public ScrambleOwnedExpeditionTeam ResolveOwnedTeam(ScramblePlayerAccount account, ScramblePoint point,
        int watchId, IReadOnlyList<long> requestedIds)
    {
        if (requestedIds.Count is < 1 or > 5 || requestedIds.Distinct().Count() != requestedIds.Count ||
            requestedIds.Any(id => id <= 0)) throw new ScrambleException("Choose up to five different owned Yo-kai.");
        var owned = new TableParser<YwpUserYoukai>(Packed(account.Tables, "ywp_user_youkai")).Items.ToDictionary(y => y.YoukaiId);
        var skills = new TableParser<YwpUserYoukaiSkill>(Packed(account.Tables, "ywp_user_youkai_skill")).Items.ToDictionary(y => y.YoukaiId);
        var watches = account.Tables.TryGetValue("ywp_user_watch", out var rawWatches) && rawWatches != null
            ? JToken.FromObject(rawWatches).ToObject<List<YwpUserWatch>>() ?? [] : [];
        if (watchId < 0 || (watchId != 0 && !watches.Any(w => w.WatchID == watchId && w.WatchStatus == (int)WatchStatus.Unlocked)))
            throw new ScrambleException("This watch has not been created yet.");
        var members = new List<ScrambleRosterMember>();
        foreach (long id in requestedIds)
        {
            if (!owned.TryGetValue(id, out var member) || !skills.TryGetValue(id, out var skill) || !youkai.TryGetValue(id, out var master))
                throw new ScrambleException("A selected Yo-kai is not owned by this account.");
            members.Add(new(id, master.Rank, master.Tribe, member.Level, skill.Level, member.Hp, member.Atk));
        }
        var tribe = TribeUnityBonus.GetPercentages(requestedIds, Packed(account.Tables, "ywp_user_youkai_bonus_effect"));
        int hp = 0, attack = 0;
        foreach (var member in members)
        {
            int percent = tribe.GetValueOrDefault(member.Id);
            int memberHp = TribeUnityBonus.Apply(member.Hp, percent), memberAttack = TribeUnityBonus.Apply(member.Attack, percent);
            var watch = WatchEffectManager.GetBonus(watchId, member.Id, memberHp, memberAttack);
            hp = checked(hp + memberHp + watch.Hp);
            attack = checked(attack + memberAttack + watch.Attack);
        }
        if (!skillGroups.TryGetValue(point.PointId, out int group)) throw new ScrambleException("Missing expedition bonus group.");
        var parameters = calculator.Calculate(members, point.TargetBreed, group, hp, attack);
        return new(members, bonuses.ApplyExpeditionBonuses(parameters, members, point.Round));
    }

    public static ScrambleSave ReadSave(IReadOnlyDictionary<string, object?> tables)
    {
        if (!tables.TryGetValue(ScrambleSave.StorageTable, out var raw)) return new();
        if (raw is null) throw new InvalidDataException("The Scramble save is empty; restore it instead of resetting progress.");
        var token = JToken.FromObject(raw);
        if (token is not JObject) throw new InvalidDataException("Invalid private Scramble save.");
        var save = token.ToObject<ScrambleSave>() ?? throw new InvalidDataException("Invalid private Scramble save.");
        if (save.Edition != "christmas-2026-v1" || save.Rounds is null || save.Expeditions is null ||
            save.Receipts is null || save.TargetTribes is null || save.TutorialStates is null)
            throw new InvalidDataException("Unsupported private Scramble save.");
        return save;
    }

    private static string PublicId(string? userId, string? friendCode) =>
        !string.IsNullOrWhiteSpace(userId) ? userId : !string.IsNullOrWhiteSpace(friendCode) ? friendCode :
            throw new ScrambleException("A public player identifier is required.");

    private static string Packed(IReadOnlyDictionary<string, object?> tables, string name) =>
        tables.TryGetValue(name, out var value) && value != null ? JToken.FromObject(value).Value<string>() ?? "" : "";
}
