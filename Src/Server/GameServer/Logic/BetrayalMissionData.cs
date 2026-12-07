using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>The permanent Normal mission retained from the retired Mystery Way rotation.</summary>
public static class BetrayalMissionData
{
    public const int MissionId=960109;
    private static readonly HashSet<long> Generals=[2335000,2337000,2336000,2338000,2339000];
    public static void AppendToMasterCache(ConcurrentDictionary<string,string> cache) {
        var master=JObject.Parse(cache["ywp_mst_mission"]);
        var rows=master.Value<string>("tableData")!.Split('*',StringSplitOptions.RemoveEmptyEntries)
            .Where(r=>!r.StartsWith(MissionId+"|",StringComparison.Ordinal)).ToList();
        rows.Add("960109|1|Betrayal|Defeat <R>Dame Dedtime</R> with Unfairy, Untidy, Unkaind, Unpleasant, and Unkeen.|||1|0|0|0|0|10105|0|0|0|Five-Star Coin|1|25007|3|0");
        master["tableData"]=string.Join('*',rows.OrderBy(r=>int.Parse(r.Split('|')[0])));
        cache["ywp_mst_mission"]=master.ToString(Newtonsoft.Json.Formatting.None);
    }
    public static bool EnsureUserMissions(TableParser<YwpUserMission> missions) {
        var row=missions.Items.FirstOrDefault(m=>m.MissionID==MissionId);
        if(row==null) {
            missions.Items.Add(new YwpUserMission { MissionID=MissionId,SeqNo=1000000+MissionId,
                IsAppear=1,MissionParamTarget=1,NewStatus=MissionNewStatus.None });return true;
        }
        if(row.MissionCompleteStatus==MissionCompleteStatus.CompleteRewardAcquired)return false;
        bool changed=row.IsAppear!=1 || row.SeqNo!=1000000+MissionId || row.MissionParamTarget!=1;
        row.IsAppear=1;row.SeqNo=1000000+MissionId;row.MissionParamTarget=1;return changed;
    }
    public static void UpdateBattleProgress(TableParser<YwpUserMission> missions,int stage,IReadOnlyCollection<long> team) {
        if(stage!=1012032 || team.Count!=5 || !Generals.SetEquals(team))return;
        var row=missions.Items.FirstOrDefault(m=>m.MissionID==MissionId && m.IsAppear==1 && m.MissionCompleteStatus==MissionCompleteStatus.NotComplete);
        if(row==null)return;
        row.MissionParamProgress=1;row.MissionCompleteStatus=MissionCompleteStatus.CompletePendingReward;
    }
}
