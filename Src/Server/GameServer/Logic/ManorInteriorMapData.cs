using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Approved manor export, reached through the exterior boss's Next sign.</summary>
public static class ManorInteriorMapData
{
    public const int MapId = 1800;
    public const long UnlockStageId = 1017008;
    public const long FirstStageId = 1800001;
    public const long TenguStageId = 1800005;
    public const long RestrictedStageId = 1800015;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        if (!cache.TryRemove("manor_interior_1800", out var raw))
            throw new InvalidDataException("Missing approved manor interior export.");
        var pack = JObject.Parse(raw);
        if (pack.Value<int>("schema") != 1 || pack.Value<int>("mapId") != MapId ||
            ((JArray)pack["arrays"]!["ywp_mst_stage"]!).Count != 15)
            throw new InvalidDataException("Invalid manor interior export.");
        var changed = new HashSet<string>();
        void Save(string name, JObject root)
        {
            int revision = name == "ywp_mst_version_resource" ? pack.Value<int?>("resourceMasterRevision") ?? 1
                : name == "ywp_mst_stage" ? pack.Value<int?>("stageMasterRevision") ?? 1 : 1;
            root["version"] = (root.Value<int>("version") + revision).ToString();
            cache[name] = root.ToString(Formatting.None);
            changed.Add(name);
        }
        foreach (var (name, key) in new[] {
            ("ywp_mst_map", "mapId"), ("ywp_mst_stage", "stageId"),
            ("ywp_mst_stage_condition", "conditionId") })
        {
            var root = JObject.Parse(cache[name]);
            var rows = (JArray)root["data"]!;
            foreach (var row in (JArray)pack["arrays"]![name]!)
            {
                if (rows.Any(r => JToken.DeepEquals(r[key], row[key])))
                    throw new InvalidDataException($"Manor collision: {name}/{row[key]}.");
                rows.Add(row.DeepClone());
            }
            if (name == "ywp_mst_map")
            {
                var exterior = rows.Single(r => r.Value<int>("mapId") == OldMansionAccess.MapId);
                exterior["mapName"] = "Old Mansion Path";
                exterior["nextMapId"] = MapId;
                // Back is resolved from the incoming nextMapId link. reverseMapId
                // describes an alternate/sewer map, not the Back destination.
                rows.Single(r => r.Value<int>("mapId") == MapId)["reverseMapId"] = 0;
            }
            Save(name, root);
        }
        var paramById = ((JArray)pack["tables"]!["ywp_mst_youkai_enemy_param"]!)
            .Values<string>().Select(r => r!.Split('|')).ToDictionary(r => r[0]);
        foreach (var name in new[] { "ywp_mst_youkai_enemy_set", "ywp_mst_youkai_enemy_param", "ywp_mst_version_resource" })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            var ids = rows.Select(r => r.Split('|')[0]).ToHashSet();
            foreach (var token in (JArray)pack["tables"]![name]!)
            {
                var fields = token.Value<string>()!.Split('|');
                if (!ids.Add(fields[0])) throw new InvalidDataException($"Manor collision: {name}/{fields[0]}.");
                if (name == "ywp_mst_youkai_enemy_set")
                {
                    var stageId = (long.Parse(fields[0]) / 10).ToString();
                    var marker = pack["stageData"]![stageId]!.Value<long>("mapYoukaiId");
                    int slot = Array.FindIndex(fields, 1, p => p != "0" && paramById[p][1] == marker.ToString());
                    if (slot > 1) (fields[1], fields[slot]) = (fields[slot], fields[1]);
                }
                rows.Add(string.Join('|', fields));
            }
            if (name == "ywp_mst_version_resource")
            {
                bool found = false;
                for (int i = 0; i < rows.Count; i++)
                {
                    var f = rows[i].Split('|');
                    if (f.Length >= 6 && f[1] == "map_n_017.ez" && f[2] == "map/")
                    {
                        f[3] = pack["exteriorNextResource"]!.Value<string>("version")!;
                        // Preserve old packs while accepting future 4.0.7 exports.
                        f[5] = pack["exteriorNextResource"]!.Value<string>("packageVersion") ?? "4.0.6";
                        rows[i] = string.Join('|', f); found = true;
                    }
                }
                if (!found) throw new InvalidDataException("Missing exterior route registration.");
            }
            root["tableData"] = string.Join('*', rows);
            Save(name, root);
        }
        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var p in ((JObject)pack["stageData"]!).Properties())
        {
            if (battles.ContainsKey(p.Name)) throw new InvalidDataException("Manor stage collision: " + p.Name);
            battles.Add(p.Name, p.Value.DeepClone());
        }
        cache["stage_data"] = battles.ToString(Formatting.None);
        // Applied after the Didgeai overlay: keep exact versions advertised.
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*').Select(r => r.Split('|')).ToList();
            foreach (var table in changed)
            {
                var version = JObject.Parse(cache[table])["version"]!.ToString();
                var row = rows.SingleOrDefault(r => r[0] == table);
                if (row == null) rows.Add(new[] { table, version }); else row[1] = version;
            }
            root["tableData"] = string.Join('*', rows.Select(r => string.Join('|', r)));
            cache[name] = root.ToString(Formatting.None);
        }
    }

    public static bool IsUnlocked(TableParser<YwpUserStage> stages) =>
        stages.Items.Any(s => s.StageId == UnlockStageId && (s.NumClear > 0 || s.StageStatus == 1));

    public static bool IsVisibleInMapList(long mapId, TableParser<YwpUserStage> stages) =>
        mapId != MapId || IsUnlocked(stages);

    public static void EnsureUnlocked(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages)
    {
        if (!IsUnlocked(stages)) return;
        MapManager.AddMap(maps, MapId);
        MapManager.UpdateMap(maps, MapId, 1);
        StageManager.AddStage(stages, FirstStageId);
    }

    public static bool CanStartStage(TableParser<YwpUserStage> stages, long stageId) =>
        IsUnlocked(stages) && stageId >= FirstStageId && stageId <= RestrictedStageId &&
        stages.Items.Any(s => s.StageId == stageId && s.StageStatus != 2);

    public static bool IsAllowedDeck(YwpUserYoukaiDeck? deck, IEnumerable<YwpMstYoukai> master)
    {
        if (deck == null) return false;
        long[] ids = [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId,
                      deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
        var byId = master.ToDictionary(y => (long)y.YoukaiId);
        return ids.All(id => byId.TryGetValue(id, out var y) && y.YoukaiKind is 1 or 2 or 4 or 10);
    }

    public static long? RollRareEnemy(long stageId, double roll) =>
        stageId == TenguStageId && roll >= 0 && roll < .1 ? 180000511L : null;
}
