using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Event 4 missions. Only the first unclaimed step of each series is active.</summary>
public static class TerrorMissionData
{
    public const string StateTable = "server_terror_missions_v1";
    public sealed record Reward(string Name, RewardType Type, int Id, int Count);
    public sealed record Definition(int Id, int Order, string Name, string Description, int Chain,
        string Kind, int Target, int Map, int Stage, int Param, long[] Team, bool NoContinue,
        Reward Reward, string Metric = "");
    private sealed record Pack(int Schema, int EventId, long[] FruitTeam, Definition[] Missions);
    private static readonly Pack Data = Load();
    public static IReadOnlyList<Definition> Definitions { get; } = Array.AsReadOnly(Data.Missions.OrderBy(d => d.Order).ToArray());
    private static readonly IReadOnlyDictionary<int, Definition> ById = Definitions.ToDictionary(d => d.Id);
    // Stable mission IDs preserve claimed rewards. Display order follows the
    // pack, so a new mastery step can precede existing final/meta missions.
    private static readonly IReadOnlyDictionary<int, int> DisplayOrder = Definitions
        .Select((d, index) => (d.Id, Order: index + 1)).ToDictionary(d => d.Id, d => d.Order);
    public static int GetDisplayOrder(int id) => DisplayOrder.GetValueOrDefault(id, int.MaxValue);
    private static int SequenceNumber(int id) => 3976000 + GetDisplayOrder(id);
    private static readonly int[] Bosses = TerrorEventData.OrderedMapIds.Take(9).Select(m => m * 1000 + 15).ToArray();
    private static readonly int[] UltraBosses = [3006015, 3009015, 3003015];
    private static readonly int[] Secrets = TerrorEventData.OrderedMapIds.Take(9).Select(m => m * 1000 + 16).ToArray();
    private static readonly Lazy<Dictionary<long, YwpMstYoukai>> Youkai = new(() =>
        new TableParser<YwpMstYoukai>(JObject.Parse(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"])["tableData"]!.ToString())
        .Items.GroupBy(y => (long)y.YoukaiId).ToDictionary(g => g.Key, g => g.First()));
    public sealed class Progress
    {
        public Dictionary<string, long> Counters { get; set; } = new();
        public HashSet<int> BossesWithoutContinue { get; set; } = new();
        public HashSet<int> LowRankBosses { get; set; } = new();
        public Dictionary<int, List<long[]>> UltraTeams { get; set; } = new();
        public int DistinctTeamBossCount { get; set; }
    }
    private static Pack Load()
    {
        using var stream = typeof(TerrorMissionData).Assembly.GetManifestResourceStream("Puniemu.Resources.terror_missions.txt")!;
        using var reader = new StreamReader(stream);
        var data = JsonConvert.DeserializeObject<Pack>(reader.ReadToEnd())!;
        if (data.Schema != 1 || data.EventId != 4 || data.Missions.Length != 188 ||
            data.Missions.Select(d => d.Id).Distinct().Count() != 188 ||
            data.Missions.Any(d => d.Target <= 0 || d.Reward.Count <= 0))
            throw new InvalidDataException("Invalid Terror mission definitions");
        return data;
    }
    public static bool IsMission(int id) => ById.ContainsKey(id);
    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var table = JObject.Parse(cache["ywp_mst_daily_event_mission"]);
        var rows = table.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        rows.RemoveAll(r => int.TryParse(r.Split('|')[0], out int id) && IsMission(id));
        foreach (var d in Definitions)
        {
            MissionType icon = d.Kind switch
            {
                "befriend" => MissionType.BefriendSpecificYokai,
                "level" => MissionType.GetSpecificYokaiToLevel,
                "stars" => MissionType.CollectStarsInMap,
                "score" or "winningScore" => MissionType.CollectTotalScore,
                _ when d.Metric == "score" => MissionType.CollectTotalScore,
                _ => MissionType.CompleteStageInSeconds
            };
            rows.Add(string.Join('|', d.Id, 3, d.Name, d.Description, "", "", 1, 0, 0, 0, 0,
                (int)icon, 0, 0, 0, d.Reward.Name, (int)d.Reward.Type, d.Reward.Id, d.Reward.Count, 0));
        }
        table["tableData"] = string.Join('*', rows);
        cache["ywp_mst_daily_event_mission"] = table.ToString(Formatting.None);
    }
    public static bool EnsureUserMissions(TableParser<YwpUserMission> missions)
    {
        if (!TerrorEventData.IsEnabled) return missions.Items.RemoveAll(m => IsMission(m.MissionID)) > 0;
        bool changed = false;
        var rows = missions.Items.Where(m => IsMission(m.MissionID)).ToDictionary(m => m.MissionID);
        var blocked = new HashSet<int>();
        foreach (var d in Definitions)
        {
            rows.TryGetValue(d.Id, out var row);
            bool acquired = row?.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired;
            bool visible = !acquired && (d.Chain == 0 || !blocked.Contains(d.Chain));
            if (!acquired && d.Chain != 0) blocked.Add(d.Chain);
            if (row == null && visible)
            {
                row = new() { MissionID = d.Id, MissionParamTarget = d.Target, SeqNo = SequenceNumber(d.Id), IsAppear = 3 };
                missions.Items.Add(row); changed = true;
            }
            if (row == null) continue;
            // A larger star target must revoke an unclaimed legacy completion,
            // while keeping already collected rewards and earned stars intact.
            if (!acquired && row.MissionParamTarget != d.Target)
            {
                row.MissionParamProgress = Math.Clamp(row.MissionParamProgress, 0, d.Target);
                row.MissionCompleteStatus = row.MissionParamProgress >= d.Target
                    ? MissionCompleteStatus.CompletePendingReward : MissionCompleteStatus.NotComplete;
                changed = true;
            }
            int appear = visible ? 3 : 0;
            if (row.IsAppear != appear || row.SeqNo != SequenceNumber(d.Id) || row.MissionParamTarget != d.Target)
            {
                row.IsAppear = appear; row.SeqNo = SequenceNumber(d.Id); row.MissionParamTarget = d.Target; changed = true;
            }
        }
        return changed;
    }
    public static void UnlockNextMission(int claimedId, TableParser<YwpUserMission> missions)
    {
        if (!TerrorEventData.IsEnabled) return;
        // Only a reward claim announces a successor. Seeding or refreshing a save
        // must not announce every initial mission or replay an earlier popup.
        var claimed = missions.Items.FirstOrDefault(m => m.MissionID == claimedId);
        if (!ById.TryGetValue(claimedId, out var definition) ||
            claimed?.MissionCompleteStatus != MissionCompleteStatus.CompleteRewardAcquired)
            return;

        var next = definition.Chain == 0 ? null : Definitions.FirstOrDefault(d =>
            d.Chain == definition.Chain && d.Order > definition.Order);
        bool wasVisible = next != null && missions.Items.Any(m => m.MissionID == next.Id && m.IsAppear == 3);
        EnsureUserMissions(missions);
        if (next == null || wasVisible) return;

        var unlocked = missions.Items.FirstOrDefault(m => m.MissionID == next.Id && m.IsAppear == 3);
        if (unlocked != null) unlocked.NewStatus = MissionNewStatus.ShowNewPopup;
    }
    private static IEnumerable<YwpUserMission> Active(TableParser<YwpUserMission> missions) =>
        missions.Items.Where(m => IsMission(m.MissionID) && m.IsAppear == 3 && m.MissionCompleteStatus == MissionCompleteStatus.NotComplete);
    private static void Set(YwpUserMission row, long value)
    {
        row.MissionParamProgress = (int)Math.Clamp(Math.Max(row.MissionParamProgress, value), 0, row.MissionParamTarget);
        if (row.MissionParamProgress >= row.MissionParamTarget) row.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }
    public static void UpdateOwnedProgress(TableParser<YwpUserMission> missions, long id, int level = 0, bool befriended = false)
    {
        foreach (var row in Active(missions))
        {
            var d = ById[row.MissionID];
            if (d.Param != id) continue;
            if (d.Kind == "befriend" && befriended) Set(row, 1);
            if (d.Kind == "level") Set(row, level);
        }
    }
    public static async Task<bool> RefreshAsync(string gdkey, TableParser<YwpUserMission> missions,
        TableParser<YwpUserYoukai>? owned = null, TableParser<YwpUserStage>? stages = null)
    {
        if (!TerrorEventData.IsEnabled) return false;
        string before = missions.ToString();
        var state = await UDM.GetYwpUserAsync<Progress>(gdkey, StateTable) ?? new();
        owned ??= new(await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_youkai"));
        stages ??= new(await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_stage"));
        var dictionary = new TableParser<YwpUserDictionary>(await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_dictionary"));
        Refresh(missions, state, owned, stages, dictionary);
        return before != missions.ToString();
    }
    public static void Refresh(TableParser<YwpUserMission> missions, Progress state, TableParser<YwpUserYoukai> owned,
        TableParser<YwpUserStage> stages, TableParser<YwpUserDictionary> dictionary)
    {
        var friends = owned.Items.Select(y => y.YoukaiId).Concat(dictionary.Items.Where(y => y.IsBefriend == 1).Select(y => y.YoukaiId)).ToHashSet();
        var levels = owned.Items.GroupBy(y => y.YoukaiId).ToDictionary(g => g.Key, g => g.Max(y => y.Level));
        // Real stage IDs only: no navigation nodes, no unknown rows, no duplicate stars.
        var valid = MasterStageData.StageItems.Where(s =>
                (TerrorEventData.IsEventMap(s.StageId / 1000) || OrcanosMLairData.IsLairStage(s.StageId)) && s.StageType is 1 or 2)
            .Select(s => (long)s.StageId).ToHashSet();
        var groups = stages.Items.Where(s => valid.Contains(s.StageId)).GroupBy(s => s.StageId).ToList();
        var cleared = groups.Where(g => g.Any(s => s.StageStatus == 1 || s.NumClear > 0)).Select(g => g.Key).ToHashSet();
        foreach (var row in Active(missions))
        {
            var d = ById[row.MissionID];
            long value = d.Kind switch
            {
                "counter" => state.Counters.GetValueOrDefault(d.Metric + ":" + d.Map),
                "befriend" => friends.Contains(d.Param) ? 1 : 0,
                "level" => levels.GetValueOrDefault(d.Param),
                // Existing clears can prove the new plain lair objectives;
                // tribe/mastery requirements still need a verified team snapshot.
                "clear" when d.Map == OrcanosMLairData.MapId && !d.NoContinue =>
                    stages.Items.Any(s => s.StageId == d.Stage && (s.StageStatus == 1 || s.NumClear > 0)) ? 1 : 0,
                "stars" => groups.Where(g => d.Map == 0 || g.Key / 1000 == d.Map)
                    .Sum(g => g.Max(s => Math.Clamp(s.Star1, 0, 1)) + g.Max(s => Math.Clamp(s.Star2, 0, 1)) + g.Max(s => Math.Clamp(s.Star3, 0, 1))),
                "mapClear" => Enumerable.Range(1, d.Target).Count(n => cleared.Contains(d.Map * 1000L + n)),
                "bosses" => Bosses.Count(s => cleared.Contains(s)),
                "secrets" => Secrets.Count(s => cleared.Contains(s)),
                "noContinueBosses" => Bosses.Count(state.BossesWithoutContinue.Contains),
                "lowRanks" => UltraBosses.Count(state.LowRankBosses.Contains),
                "fifteen" => state.DistinctTeamBossCount,
                _ => 0
            };
            Set(row, value);
        }
        RefreshCompleted(missions);
    }
    public static void RefreshCompleted(TableParser<YwpUserMission> missions)
    {
        foreach (var row in Active(missions).Where(m => ById[m.MissionID].Kind == "completedMissions"))
            Set(row, missions.Items.Where(m => IsMission(m.MissionID) && m.MissionID != row.MissionID &&
                m.MissionCompleteStatus != MissionCompleteStatus.NotComplete).Select(m => m.MissionID).Distinct().Count());
    }
    public static async Task UpdateBattleAsync(string gdkey, TableParser<YwpUserMission> missions, GameEndRequest battle,
        bool won, int continues, IReadOnlyCollection<long> startedTeam, TableParser<YwpUserYoukai> owned, TableParser<YwpUserStage> stages)
    {
        if (!TerrorEventData.IsEnabled) return;
        var state = await UDM.GetYwpUserAsync<Progress>(gdkey, StateTable) ?? new();
        UpdateBattle(missions, state, battle, won, continues, startedTeam);
        await UDM.SetYwpUserAsync(gdkey, StateTable, state);
        var dict = new TableParser<YwpUserDictionary>(await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_dictionary"));
        Refresh(missions, state, owned, stages, dict);
    }
    public static void UpdateBattle(TableParser<YwpUserMission> missions, Progress state, GameEndRequest battle,
        bool won, int continues, IReadOnlyCollection<long> startedTeam)
    {
        var ids = startedTeam.Where(id => id > 0).Distinct().ToArray();
        var team = ids.Select(id => Youkai.Value.GetValueOrDefault(id)).ToArray();
        bool full = startedTeam.Count == 5 && ids.Length == 5 && team.All(y => y != null);
        bool OnlyTribe(int tribe) => full && team.All(y => y!.YoukaiKind == tribe);
        long soults = (battle.UserYoukaiResultList ?? []).Sum(y => (long)Math.Max(0, y.SkillUseNum));
        int map = battle.StageId / 1000;
        bool eventBattle = TerrorEventData.IsEventMap(map) && MasterStageData.StageItems.Any(s => s.StageId == battle.StageId && s.StageType is 1 or 2);
        void Add(string metric, int scope, long amount)
        {
            string key = metric + ":" + scope;
            state.Counters[key] = Math.Min(int.MaxValue, Math.Max(0, state.Counters.GetValueOrDefault(key)) + Math.Max(0, amount));
        }
        if (eventBattle)
        {
            Add("score", 0, battle.Score); Add("score", map, battle.Score);
            Add("bonus", map, battle.BonusBlockNum); Add("fever", map, battle.FeverTimeNum);
            Add("soults", map, soults); Add("pops", map, battle.EraseNumTotal);
            Add("healing", map, (battle.UserYoukaiResultList ?? []).Sum(y => (long)Math.Max(0, y.RecoveryActual)));
            if (won)
            {
                Add("wins", 0, 1); Add("wins", map, 1);
                Add("wonPops", 0, battle.EraseNumTotal); Add("wonSoults", 0, soults);
                Add("wonFever", 0, battle.FeverTimeNum); Add("wonBonus", 0, battle.BonusBlockNum);
                if (continues == 0 && Bosses.Contains(battle.StageId)) state.BossesWithoutContinue.Add(battle.StageId);
                if (continues == 0 && full && UltraBosses.Contains(battle.StageId))
                {
                    if (team.All(y => y!.YoukaiRarity is >= RarityType.RarityE and <= RarityType.RarityA)) state.LowRankBosses.Add(battle.StageId);
                    TrackDistinctTeams(state, battle.StageId, ids);
                }
            }
        }
        foreach (var row in Active(missions))
        {
            var d = ById[row.MissionID];
            if ((d.Stage != 0 && d.Stage != battle.StageId) || (d.Map != 0 && d.Map != map) || (d.NoContinue && continues != 0)) continue;
            bool done = won && (d.Kind switch
            {
                "withYoukai" => ids.Contains(d.Param),
                "clear" => true,
                "tribe" => OnlyTribe(d.Param),
                "fruit" => full && ids.All(Data.FruitTeam.Contains),
                "wickedLeader" => OnlyTribe(10) && ids.Contains(d.Param),
                "sameRank" => full && team.Select(y => y!.YoukaiRarity).Distinct().Count() == 1,
                "sameTribe" => full && team.Select(y => y!.YoukaiKind).Distinct().Count() == 1,
                "differentTribes" => full && team.Select(y => y!.YoukaiKind).Distinct().Count() == 5,
                "differentRanks" => full && team.Select(y => y!.YoukaiRarity).Distinct().Count() == 5,
                "contains" => d.Team.All(ids.Contains),
                "fewSoults" => soults < d.Param,
                _ => false
            });
            if (done) Set(row, d.Target);
            // Map performance challenges accept any verified result. Boss mastery requires victory.
            if (d.Stage != 0 && !won) continue;
            if (d.Kind == "score" && eventBattle) Set(row, battle.Score);
            if (d.Kind == "winningScore" && eventBattle && won) Set(row, battle.Score);
            if (d.Kind == "size") Set(row, battle.EraseSizeMax);
            if (d.Kind == "link") Set(row, battle.LinkSizeMax);
            if (d.Kind == "bonus" && won) Set(row, battle.BonusBlockNum);
            if (d.Kind == "fever" && won) Set(row, battle.FeverTimeNum);
        }
    }
    private static void TrackDistinctTeams(Progress state, int boss, long[] ids)
    {
        if (state.DistinctTeamBossCount == 3) return;
        ids = ids.Order().ToArray();
        if (!state.UltraTeams.TryGetValue(boss, out var teams)) state.UltraTeams[boss] = teams = new();
        if (teams.Any(t => t.SequenceEqual(ids))) return;
        teams.Add(ids);
        state.DistinctTeamBossCount = Math.Max(1, state.DistinctTeamBossCount);
        var others = UltraBosses.Where(b => b != boss).Select(b => state.UltraTeams.GetValueOrDefault(b) ?? new()).ToArray();
        foreach (var a in others[0])
        {
            if (a.Intersect(ids).Any()) continue;
            state.DistinctTeamBossCount = Math.Max(2, state.DistinctTeamBossCount);
            if (others[1].Any(b => !b.Intersect(ids).Any() && !b.Intersect(a).Any()))
            {
                state.DistinctTeamBossCount = 3;
                state.UltraTeams.Clear(); // No need to retain team history after proving completion.
                return;
            }
        }
        if (others[1].Any(b => !b.Intersect(ids).Any())) state.DistinctTeamBossCount = Math.Max(2, state.DistinctTeamBossCount);
    }
}
