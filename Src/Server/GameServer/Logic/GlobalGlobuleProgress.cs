using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;
using Catalog = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleCatalog;

namespace Puniemu.Src.Server.GameServer.Logic;

public sealed class GlobalGlobuleProgress
{
    public const string Table = "server_global_globule_2026_v1";
    public const long Maximum = 1_000_000_000_000;
    private static readonly int[] Tribes = [1, 2, 3, 4, 5, 6, 7, 8, 10];

    [JsonProperty("counts")]
    public Dictionary<string, long> Counts { get; set; } = new(StringComparer.Ordinal);
    public HashSet<int> ClearedTribes { get; set; } = [];
    public HashSet<long> UsedInWorldRun { get; set; } = [];
    public int WorldRunSteps { get; set; }

    public static async Task<GlobalGlobuleProgress> ReadAsync(string key) =>
        await UDM.GetYwpUserAsync<GlobalGlobuleProgress>(key, Table) ?? new();

    public void Add(string metric, long amount)
    {
        if (amount > 0) Counts[metric] = Math.Min(Maximum, Counts.GetValueOrDefault(metric) + Math.Min(Maximum, amount));
    }

    public void RecordBattle(GameEndRequest result, bool won, IReadOnlyCollection<long> team,
        IReadOnlyDictionary<long, YwpMstYoukai> roster)
    {
        var members = result.UserYoukaiResultList;
        if (result.CheatFlg != 0 || members == null || team.Count == 0 ||
            members.Select(x => x.YoukaiId).Distinct().Count() != members.Count ||
            members.Any(x => !team.Contains(x.YoukaiId))) return;

        Add("score", result.Score);
        Add("soultimates", members.Sum(x => (long)Math.Max(0, x.SkillUseNum)));
        Add("bonusBalls", result.BonusBlockNum);
        Add("healing", members.Sum(x => (long)Math.Max(0, x.RecoveryActual)));
        Add("damage", result.DamageTotal);
        Add("tanking", result.RecivedDamageTotal);
        Add("fever", result.FeverTimeNum);
        Add("pops", result.EraseNumTotal);
        Add("wibblekomaSoultimates", members.FirstOrDefault(x => x.YoukaiId == Catalog.Punikoma)?.SkillUseNum ?? 0);
        if (team.Contains(Catalog.MegaPuninyan))
            Counts["dekaBestScore"] = Math.Max(Counts.GetValueOrDefault("dekaBestScore"), result.Score);
        if (!won) return;
        if (result.StageId == Catalog.MeganyanStage && team.Count == Catalog.Stages.Length && team.All(Catalog.IsGlobule))
            Counts["meganyanPuniTeam"] = 1;
        if (!Catalog.IsStage(result.StageId)) return;

        if (result.StageId == Catalog.BossStage)
        {
            foreach (long youkai in team.Where(Catalog.IsGlobule)) Counts[Catalog.BossWith(youkai)] = 1;
            if (team.Count == 5 && team.All(id => roster.TryGetValue(id, out var entry) &&
                entry.YoukaiRarity is RarityType.RarityE or RarityType.RarityD)) Counts["lowRank"] = 1;
            foreach (int tribe in Tribes)
                if (team.Count == 5 && team.All(id => roster.TryGetValue(id, out var entry) && entry.YoukaiKind == tribe))
                    ClearedTribes.Add(tribe);
            Counts["tribes"] = ClearedTribes.Count;
        }

        if (team.Count != 5 || Counts.GetValueOrDefault("distinctTeams") >= 5) return;
        if (result.StageId == Catalog.FirstStage)
        {
            UsedInWorldRun.Clear();
            WorldRunSteps = 0;
        }
        if (result.StageId != Catalog.FirstStage + WorldRunSteps || UsedInWorldRun.Overlaps(team)) return;
        UsedInWorldRun.UnionWith(team);
        WorldRunSteps++;
        Counts["distinctTeams"] = WorldRunSteps;
    }

    public static async Task RefreshAsync(string key, TableParser<YwpUserMission> missions)
    {
        if (!GlobalGlobuleEvent.Enabled)
        {
            HideRetiredMissions(missions);
            return;
        }
        var progress = await ReadAsync(key);
        var stages = new TableParser<YwpUserStage>(await UDM.GetYwpUserAsync<string>(key, "ywp_user_stage"));
        var youkai = new TableParser<YwpUserYoukai>(await UDM.GetYwpUserAsync<string>(key, "ywp_user_youkai"));
        var totals = await PostgresStore.GetGlobalGlobuleTotalsAsync();
        Refresh(missions, progress, stages.Items, youkai.Items.Select(row => row.YoukaiId).ToHashSet(), totals);
    }

    public static void HideRetiredMissions(TableParser<YwpUserMission> missions)
    {
        foreach (var row in missions.Items.Where(row => Catalog.IsMission(row.MissionID)))
        { row.IsAppear = 0; row.NewStatus = MissionNewStatus.None; }
    }

    public static void Refresh(TableParser<YwpUserMission> missions, GlobalGlobuleProgress progress,
        IReadOnlyList<YwpUserStage> stages, IReadOnlySet<long> owned, IReadOnlyDictionary<string, long> totals)
    {
        var byId = missions.Items.Where(row => Catalog.IsMission(row.MissionID)).ToDictionary(row => row.MissionID);
        var pendingChains = new HashSet<int>();
        int Stars(YwpUserStage row) => row.Star1 + row.Star2 + row.Star3;
        foreach (var mission in Catalog.Missions)
        {
            byId.TryGetValue(mission.Id, out var row);
            if (row?.MissionCompleteStatus == MissionCompleteStatus.CompleteRewardAcquired) continue;
            if ((mission.Prerequisite is int prerequisite &&
                byId.GetValueOrDefault(prerequisite)?.MissionCompleteStatus != MissionCompleteStatus.CompleteRewardAcquired) ||
                (mission.Chain != 0 && !pendingChains.Add(mission.Chain)))
            {
                if (row != null) row.IsAppear = 0;
                continue;
            }
            if (row == null)
            {
                row = new() { MissionID = mission.Id, SeqNo = 3000000 + mission.Id };
                missions.Items.Add(row);
            }
            long count = mission.Objective switch
            {
                Catalog.Objective.Owned => owned.Contains(mission.Parameter) ? 1 : 0,
                Catalog.Objective.Clear => stages.Any(s => s.StageId == mission.Parameter && s.NumClear > 0) ? 1 : 0,
                Catalog.Objective.Stars => stages.Where(s => s.StageId == mission.Parameter).Sum(Stars),
                Catalog.Objective.AllStars => stages.Where(s => Catalog.IsStage(s.StageId)).Sum(Stars),
                Catalog.Objective.BossClears => mission.Global ? totals.GetValueOrDefault(mission.Metric)
                    : stages.FirstOrDefault(s => s.StageId == Catalog.BossStage)?.NumClear ?? 0,
                _ => (mission.Global ? totals : progress.Counts).GetValueOrDefault(mission.Metric),
            };
            long unit = mission.Target > int.MaxValue ? 1_000_000 : 1;
            row.MissionParamTarget = checked((int)(mission.Target / unit));
            row.MissionParamProgress = checked((int)(Math.Clamp(count, 0, mission.Target) / unit));
            row.IsAppear = 3;
            row.MissionCompleteStatus = count >= mission.Target ? MissionCompleteStatus.CompletePendingReward : MissionCompleteStatus.NotComplete;
            row.NewStatus = count >= mission.Target ? MissionNewStatus.ShowNewTag : MissionNewStatus.None;
        }
    }
}
