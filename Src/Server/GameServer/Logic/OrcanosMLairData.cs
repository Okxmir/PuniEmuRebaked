using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Independent sewer branch of Ultra Orcanos; not part of the ten-map mission sequence.</summary>
public static class OrcanosMLairData
{
    public const int MapId = 3011;
    public const int ParentMapId = 3003;
    public const long FirstStageId = 3011001;
    public const long LastStageId = 3011006;
    private static readonly int[][] Tribes = [[6, 1, 3], [4, 8, 10], [2, 5, 7], [2, 1, 4], [7, 6, 10], []];

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        if (!cache.TryRemove("orcanos_m_lair", out var raw)) throw new InvalidDataException("Missing Orcanos M Lair pack.");
        var pack = JObject.Parse(raw);
        if (pack.Value<int>("schema") != 1 || pack.Value<int>("mapId") != MapId ||
            ((JArray)pack["arrays"]!["ywp_mst_stage"]!).Count != 6)
            throw new InvalidDataException("Invalid Orcanos M Lair pack.");
        foreach (var (name, key) in new[] { ("ywp_mst_map", "mapId"), ("ywp_mst_stage", "stageId"), ("ywp_mst_stage_condition", "conditionId") })
        {
            var root = JObject.Parse(cache[name]);
            var rows = (JArray)root["data"]!;
            foreach (var row in (JArray)pack["arrays"]![name]!)
            {
                if (rows.Any(r => JToken.DeepEquals(r[key], row[key]))) throw new InvalidDataException($"Orcanos M collision: {name}/{row[key]}");
                rows.Add(row.DeepClone());
            }
            if (name == "ywp_mst_map") rows.Single(r => r.Value<int>("mapId") == ParentMapId)["reverseMapId"] = MapId;
            root["version"] = (root.Value<int>("version") + 1).ToString();
            cache[name] = root.ToString(Formatting.None);
        }
        foreach (var name in new[] { "ywp_mst_youkai_enemy_set", "ywp_mst_youkai_enemy_param", "ywp_mst_version_resource" })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var token in (JArray)pack["tables"]![name]!)
            {
                var row = token.Value<string>()!; var fields = row.Split('|');
                var index = rows.FindIndex(r => r.Split('|')[0] == fields[0]);
                if (index >= 0)
                {
                    if (name != "ywp_mst_version_resource" || fields[1] != "map_e_905.ez" || rows[index].Split('|')[1] != fields[1])
                        throw new InvalidDataException($"Orcanos M collision: {name}/{fields[0]}");
                    rows[index] = row;
                }
                else rows.Add(row);
            }
            root["tableData"] = string.Join('*', rows);
            root["version"] = (root.Value<int>("version") + 1).ToString();
            cache[name] = root.ToString(Formatting.None);
        }
        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var p in ((JObject)pack["stageData"]!).Properties())
        {
            if (battles.ContainsKey(p.Name)) throw new InvalidDataException("Orcanos M battle collision.");
            battles.Add(p.Name, p.Value.DeepClone());
        }
        cache["stage_data"] = battles.ToString(Formatting.None);
    }

    public static bool IsUnlocked(TableParser<YwpUserStage> stages) => TerrorEventData.IsUnlocked(ParentMapId, stages);
    public static bool IsLairStage(long stageId) => stageId >= FirstStageId && stageId <= LastStageId;
    public static bool HasClearedFive(TableParser<YwpUserStage> stages) => Enumerable.Range(0, 5).All(i =>
        stages.Items.Any(s => s.StageId == FirstStageId + i && (s.NumClear > 0 || s.StageStatus == 1)));
    public static bool CanStartStage(TableParser<YwpUserStage> stages, long stageId) =>
        IsLairStage(stageId) && IsUnlocked(stages) && (stageId != LastStageId || HasClearedFive(stages));

    public static void EnsureUnlocked(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages)
    {
        if (!IsUnlocked(stages)) { maps.Items.RemoveAll(m => m.MapId == MapId); return; }
        MapManager.AddMap(maps, MapId); MapManager.UpdateMap(maps, MapId, 1);
        for (int i = 0; i < 5; i++) Open(FirstStageId + i);
        if (HasClearedFive(stages)) Open(LastStageId);
        void Open(long id)
        {
            StageManager.AddStage(stages, id);
            var row = stages.Items.Single(s => s.StageId == id);
            if (row.StageStatus == 2) row.StageStatus = 0;
        }
    }

    public static bool IsAllowedDeck(long stageId, YwpUserYoukaiDeck? deck, IEnumerable<YwpMstYoukai> master)
    {
        if (!IsLairStage(stageId) || deck == null) return false;
        var allowed = Tribes[(int)(stageId - FirstStageId)];
        if (allowed.Length == 0) return true;
        long[] ids = [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId, deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
        var byId = master.ToDictionary(y => (long)y.YoukaiId);
        return ids.All(id => byId.TryGetValue(id, out var y) && allowed.Contains(y.YoukaiKind));
    }
}
