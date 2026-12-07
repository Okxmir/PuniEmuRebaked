using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic;

// Three native event scopes share one server wallet. Event 4 remains the
// existing navigation button; these hidden events supply Exchange and assists.
public static class TerrorPointData
{
    public static readonly int[] EventIds = [104, 105, 106];
    public const int MaximumBalls = 3;
    public const int BallRate = 5000; // 5% per refill opportunity, no initial ball.
    public record Goods(string Name, int Type, long Id, int Count, int Price, int Limit);
    public static readonly Goods[] Shop = [
        new("Komasan",2,2159000,1,300,5), new("Usapyon",2,2597000,1,500,5),
        new("Jibanyan Blaster",2,2455000,1,3000,3), new("Komajiro Blaster",2,2456010,1,10000,1),
        new("Count Dracunyan",2,2300010,1,15000,3), new("Blaster Gun",1,20100,1,2500,3),
        new("Spooky Coin",1,90053,1,500,50), new("Demonic Coin",1,90054,1,1000,10),
        new("Pumpkin Coin",1,90055,1,4000,5), new("Soul Secrets",1,20703,1,2000,10),
        new("Holy Exporb",1,20505,1,800,20), new("Marbled Beef",1,11204,1,500,10),
        new("Soul",4,0,1,50,-1), new("Soul x50",4,0,50,2000,-1),
        // Append to preserve existing trade codes and saved purchase limits.
        new("Zomboy",2,2803000,1,12500,-1),
        new("Shard of Evil",1,20914,1,2500,3), new("Glacial Clip",1,20907,1,2500,3),
        new("General's Soul",1,20903,1,2500,3), new("Dragon Orb",1,20101,1,3500,3),
        new("Unbeatable Soul",1,20102,1,3500,3), new("Wicked Coin",1,90056,1,700,10),
        new("Wicked Coin G",1,90057,1,1800,3), new("Skill Secrets",1,28001,1,2200,3)
    ];
    // Master row order controls the native shop. Keep offer indices stable:
    // they also identify purchases already saved in the shared wallet.
    public static readonly int[] ShopDisplayOrder = [0,1,2,3,4,14,5,15,16,17,18,19,6,7,8,20,21,9,22,10,11,12,13];
    public static int TradeCode(int index, int scope = 104) => scope * 100 + 1 + index;
    public static int EventForMap(long map) => !TerrorEventData.IsEnabled ? 0 : map switch {
        3010 => 105, 3011 => 106, _ => TerrorEventData.IsEventMap(map) ? 104 : 0
    };
    public static bool IsPointStage(long stage) => EventForMap(stage / 1000) != 0 && stage % 1000 > 0;
    public static bool DropsBalls(long stage) => IsPointStage(stage) && stage / 1000 != 3011;
    public static int FlatPoints(long stage) => !TerrorEventData.IsEnabled ? 0 : stage switch {
        3004015=>10,3007015=>20,3001015=>30,3005015=>50,3008015=>60,3002015=>70,
        3006015=>100,3009015=>110,3003015=>120,3011006=>200,3010010=>200,_=>0
    };
    public static bool IsOni(long id) => id is 2360000 or 2361000 or 2362000;
    public static int PointUnits(IEnumerable<long> team) => !TerrorEventData.IsEnabled ? 0 : team.Distinct().Take(5).Sum(id => id switch {
        2360000 or 2361000 or 2362000 or 2212000=>25000,2360010 or 9000154 or 9000049=>50000,_=>0
    });
    public static int Boost(int raw, int units) => checked(raw + (int)MathF.Ceiling(raw * (units / 100000f)));
    public static bool TryPoints(long stage, int reported, IEnumerable<long> team, out int earned)
    {
        earned = 0;
        if (!IsPointStage(stage)) return reported == 0;
        int units = PointUnits(team);
        // Native gameEnd reports the point-assist bonus already applied.
        // Zero to three orbs, each worth 20, 30 or 60 points.
        int[] sums = DropsBalls(stage) ? [0,20,30,40,50,60,70,80,90,100,110,120,140,150,180] : [0];
        foreach (int raw in sums)
            if (Boost(raw,units) == reported) { earned=Boost(raw+FlatPoints(stage),units); return true; }
        return false;
    }
    // Verification pause: native point/rounding mismatches must not reject the
    // whole victory. Preserve exact rewards for matching results; otherwise
    // retain the reported orb points within the three-ball event cap.
    public static int PointsWithoutVerification(long stage, int reported, IEnumerable<long> team)
    {
        if (TryPoints(stage, reported, team, out int earned)) return earned;
        if (!IsPointStage(stage)) return 0;
        int units = PointUnits(team);
        int orbCap = DropsBalls(stage) ? Boost(MaximumBalls * 60, units) : 0;
        int orbPoints = Math.Clamp(reported, 0, orbCap);
        return checked(orbPoints + Boost(FlatPoints(stage), units));
    }
    public static int ReductionPercent(long stage, long enemy, IEnumerable<long> team)
    {
        int scope=EventForMap(stage/1000);
        if (scope==0) return 0;
        int global = team.Distinct().Take(5).Sum(id => id is 2224000 or 2212000 ? 10 : 0);
        // The new general protection covers every enemy. Existing Terror
        // bonuses keep their original Oni-only targets.
        if (scope==104 && !IsOni(enemy)) return global;
        return Math.Clamp(global + team.Distinct().Take(5).Sum(id => scope switch {
            104 => id switch {2456010=>10,2471000=>5,9000049=>15,_=>0},
            105 => id switch {9001678=>10,9000049=>15,_=>0},
            106 => id switch {2456010=>20,2471000=>10,9000049=>30,_=>0},_=>0
        }), 0, 100);
    }
    public static readonly long[] GeneralDamageMembers = [2222000,2223000,2226000,2197000,2803000];
    public static int DamageUnits(int scope, long member)
    {
        if (!TerrorEventData.IsEnabled || !EventIds.Contains(scope)) return 0;
        return member switch {
            2222000 or 2223000 => 20000,
            2226000 => scope==106 ? 200000 : 100000,
            2197000 => scope==106 ? 100000 : 50000,
            2803000 => scope==106 ? 100000 : scope==105 ? 50000 : 0,
            _ => scope switch {
                104 => member switch {2455000 or 2456000=>50000,2471000=>30000,_=>0},
                105 => member==9001678 ? 30000 : 0,
                106 => member switch {2455000=>300000,2456000 or 2471000=>200000,_=>0},_=>0
            }
        };
    }
    public static int TeamHpPercent(int scope, IEnumerable<long> team) => !TerrorEventData.IsEnabled || !EventIds.Contains(scope) ? 0 :
        team.Distinct().Take(5).Sum(id => id switch {
            2225000 or 2329000=>10,2803000=>scope==106?20:scope==105?10:0,_=>0
        });
    // Gilgaros's percentage applies to Gilgaros's HP; explicitly collective
    // percentages above apply to every team member. Lair values replace base.
    public static int MemberHpPercent(int scope, long member) => TerrorEventData.IsEnabled && EventIds.Contains(scope) && member==2226000
        ? scope==106?20:10 : 0;
    public static int FlatTeamHp(int scope, long member) => !TerrorEventData.IsEnabled || !EventIds.Contains(scope) ? 0 : member switch {
        2330000 or 2331000=>300,2197000=>scope==106?600:300,_=>0
    };
    public static float CaptureBonus(long stage, long enemy, IEnumerable<long> team) =>
        EventForMap(stage/1000)==104 && IsOni(enemy) && team.Contains(2152010) ? 0.01f : 0f;

    public static void AppendToMasterCache(ConcurrentDictionary<string,string> cache)
    {
        if (!TerrorEventData.IsEnabled) return;
        JObject Table(string name)=>JObject.Parse(cache[name]);
        void Save(string name,JToken value)=>cache[name]=value.ToString(Formatting.None);
        var events=JArray.Parse(cache["ywp_mst_event"]);
        var template=(JObject)events.First(x=>x.Value<int>("eventId")==52).DeepClone();
        foreach(int id in EventIds)
        {
            if(events.Any(x=>x.Value<int>("eventId")==id)) throw new InvalidDataException("Oni event ID collision");
            var row=(JObject)template.DeepClone();
            row["eventId"]=id; row["eventNo"]=1; row["eventType"]=1; row["eventStatus"]=1;
            row["teamEventStatus"]=0; row["eventButtonHiddenFlg"]=1; row["mapIconName"]="";
            row["generalStringParam1"]="itemicon_006.png"; row["description"]="Oni Orbs";
            events.Add(row);
        }
        Save("ywp_mst_event",events);
        var maps=Table("ywp_mst_map");
        foreach(var map in (JArray)maps["data"]!) if(EventForMap(map.Value<long>("mapId")) is int id && id!=0) map["eventId"]=id;
        Save("ywp_mst_map",maps);
        var trades=Table("ywp_mst_event_point_trade"); var tradeRows=(JArray)trades["data"]!;
        if(tradeRows.Any(r=>int.TryParse(r.Value<string>("tradeCode"),out int code) && EventIds.Any(id=>code>=TradeCode(0,id) && code<=TradeCode(Shop.Length-1,id))))
            throw new InvalidDataException("Oni trade code collision");
        foreach(int id in EventIds) foreach(int i in ShopDisplayOrder)
        {
            var goods=Shop[i]; tradeRows.Add(new JObject {
                ["description"]=goods.Name,["effectDetailResName"]="",["effectResName"]="",
                ["eventId"]=id,["eventNo"]=1,["needPoint"]=goods.Price,["tradeCode"]=TradeCode(i,id).ToString(),
                ["tradeItemCnt"]=goods.Count,["tradeItemId"]=goods.Id,["tradeItemType"]=goods.Type,
                ["tradeLimitNum"]=goods.Limit,["tradeType"]=1
            });
        }
        Save("ywp_mst_event_point_trade",trades);
        var assists=Table("ywp_mst_event_stage_assist"); var assistRows=(JArray)assists["data"]!;
        var baseAssist=(JObject)assistRows.First(x=>x.Value<int>("spBlockType")==1).DeepClone();
        foreach(var row in assistRows.Where(x=>EventForMap(x.Value<long>("stageId")/1000)!=0).ToArray()) row.Remove();
        foreach(var stage in (JArray)Table("ywp_mst_stage")["data"]!)
        {
            long sid=stage.Value<long>("stageId"); if(!IsPointStage(sid)) continue;
            bool balls=DropsBalls(sid); var row=(JObject)baseAssist.DeepClone();
            row["eventId"]=EventForMap(sid/1000); row["eventNo"]=1; row["stageId"]=sid;
            row["spBlockType"]=balls?11:0; row["spBlockRate"]=balls?BallRate:1;
            // Type 0 exits native checkBlockRate before any spawn. Rate 1 only
            // makes the map footer visible in the Lair; its limit stays zero.
            row["spBlockLimit"]=balls?MaximumBalls:0; row["initialSpBlockCount"]=0;
            row["normalConcurrentSpBlockCount"]=balls?MaximumBalls:0;
            row["specialConcurrentSpBlockCount"]=balls?MaximumBalls:0;
            foreach(string key in new[]{"generalIntParam1","generalIntParam2","generalIntParam3","needObjectCnt","needObjectType","shockWaveId"}) row[key]=0;
            row["generalStringParam1"]=""; row["generalStringParam2"]="0"; row["generalStringParam3"]="0";
            assistRows.Add(row);
        }
        Save("ywp_mst_event_stage_assist",assists);
        var blocks=Table("ywp_mst_event_block");var blockRows=(JArray)blocks["data"]!;
        var oni=(JObject)blockRows.First(x=>x.Value<int>("spBlockType")==1).DeepClone();
        var points=blockRows.Where(x=>x.Value<int>("spBlockType")==11).OrderBy(x=>x.Value<int>("spBlockId")).ToArray();
        int[] amounts=[20,30,60]; int[] weights=[50000,40000,10000];
        for(int i=0;i<points.Length;i++)
        {
            int id=points[i].Value<int>("spBlockId");var row=(JObject)oni.DeepClone();row["spBlockType"]=11;row["spBlockId"]=id;
            row["appearRate"]=i<3?weights[i]:0;row["generalParam1"]=i<3?amounts[i]:0;
            row["blockSize"]=2;row["disappearCnt"]=1;row["generalParam2"]=2;
            points[i].Replace(row);
        }
        Save("ywp_mst_event_block",blocks);
        var bonuses=Table("ywp_mst_event_youkai_assist");var bonusRows=(JArray)bonuses["data"]!;
        var enemyIds=Table("ywp_mst_youkai_enemy_param").Value<string>("tableData")!.Split('*')
            .Where(x=>x.Contains('|')).Select(x=>x.Split('|')).ToDictionary(x=>long.Parse(x[0]),x=>long.Parse(x[1]));
        var stageData=JObject.Parse(cache["stage_data"]);
        int index=104000;
        void Add(int scope,long member,int type,int units,long target=0)=>bonusRows.Add(new JObject{
            ["youkaiId"]=member,["idx"]=index++,["eventId"]=scope,["eventNo"]=1,["effectType"]=type,
            ["effectParam1"]=units,["effectParam2"]=0,["effectParam3"]=0,["generalParam1"]=target,["generalParam2"]=0,["generalParam3"]=0,
            ["effectFileName"]=type==3?"event_skill_oni_pts_01.dat":"event_skill_general_01.dat",
            ["generalStringParam1"]=type==3?"event_skill_balloon_og.png":$"event_skill_balloon_{type:00}.png",
            ["generalStringParam2"]="",["generalStringParam3"]="",["generalStringParam4"]="",["generalStringParam5"]=""
        });
        foreach(int scope in EventIds)
        {
            foreach(long member in new long[]{2360000,2361000,2362000,2360010,9000154,9000049}) Add(scope,member,3,PointUnits([member]));
            var targets=scope==104 ? new long[]{2360000,2361000,2362000} : stageData.Properties()
                .Where(p=>EventForMap(long.Parse(p.Name)/1000)==scope)
                .SelectMany(p=>p.Value["enemy"]!).Select(e=>enemyIds[e.Value<long>("id")]).Distinct().ToArray();
            foreach(long member in new long[]{2455000,2456000,2471000,9001678})
                if(DamageUnits(scope,member)>0) foreach(long target in targets) Add(scope,member,1,DamageUnits(scope,member),target);
        }
        // Append after the existing rows to preserve their idx identifiers.
        // A damage assist belongs to one attacking Yo-kai, never the deck.
        foreach(int scope in EventIds)
        {
            Add(scope,2212000,3,PointUnits([2212000]));
            var targets=enemyIds.Where(p=>EventForMap(p.Key/100000)==scope)
                .Select(p=>p.Value).Distinct().Order().ToArray();
            foreach(long member in GeneralDamageMembers)
                if(DamageUnits(scope,member)>0) foreach(long target in targets)
                    Add(scope,member,1,DamageUnits(scope,member),target);
        }
        Save("ywp_mst_event_youkai_assist",bonuses);
    }
}
