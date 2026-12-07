using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>The hospital export is embedded in the server; MapStudio stays independent.</summary>
public static class HospitalMapData
{
    public const int MapId = 1802;
    public const int YoppleMapId = 1015;
    public const long UnlockStageId = 1015028;
    public const long FirstStageId = 1802001;
    public static bool IsEnabled => false;
    public static bool IsUnavailableMap(long mapId) => !IsEnabled && mapId == MapId;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var pack = JObject.Parse(cache["hospital_map_1802"]);
        if (pack.Value<int>("schema") != 1 || pack.Value<int>("mapId") != MapId)
            throw new InvalidDataException("Invalid hospital map export.");

        foreach (var (name, key, version) in new[]
        {
            ("ywp_mst_map", "mapId", 65),
            ("ywp_mst_stage", "stageId", 69),
            ("ywp_mst_stage_condition", "conditionId", 82),
        })
        {
            var root = JObject.Parse(cache[name]);
            var rows = (JArray)root["data"]!;
            foreach (var row in (JArray)pack["arrays"]![name]!)
            {
                if (rows.Any(existing => JToken.DeepEquals(existing[key], row[key])))
                    throw new InvalidDataException($"Hospital export collides with {name}/{row[key]}.");
                rows.Add(row.DeepClone());
            }
            if (name == "ywp_mst_map")
            {
                // The existing native Next node reads this destination. reverseMapId
                // is a sewer/alternate-map link, not the destination of Back.
                rows.Single(row => row.Value<int>("mapId") == YoppleMapId)["nextMapId"] = IsEnabled ? MapId : 0;
            }
            root["version"] = version;
            cache[name] = root.ToString(Formatting.None);
        }

        foreach (var (name, version) in new[]
        {
            ("ywp_mst_youkai_enemy_set", 57),
            ("ywp_mst_youkai_enemy_param", 70),
            ("ywp_mst_version_resource", 176),
        })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            var ids = rows.Select(row => row.Split('|')[0]).ToHashSet();
            foreach (var token in (JArray)pack["tables"]![name]!)
            {
                string row = token.Value<string>() ?? throw new InvalidDataException("Empty hospital table row.");
                if (!ids.Add(row.Split('|')[0]))
                    throw new InvalidDataException($"Hospital export collides with {name}/{row.Split('|')[0]}.");
                rows.Add(row);
            }
            root["tableData"] = string.Join('*', rows);
            root["version"] = version.ToString();
            cache[name] = root.ToString(Formatting.None);
        }

        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var entry in ((JObject)pack["stageData"]!).Properties())
        {
            if (battles.ContainsKey(entry.Name))
                throw new InvalidDataException($"Hospital battle already exists: {entry.Name}.");
            battles.Add(entry.Name, entry.Value.DeepClone());
        }
        cache["stage_data"] = battles.ToString(Formatting.None);
        cache.TryRemove("hospital_map_1802", out _);
    }

    public static bool IsUnlocked(TableParser<YwpUserStage> stages) =>
        IsEnabled && stages.Items.Any(stage => stage.StageId == UnlockStageId &&
            (stage.StageStatus == 1 || stage.NumClear > 0));

    // Reconcile saves that finished Yopple before the hospital was installed.
    // Never reset scores, stars, completed stages, or the player's current map.
    public static void EnsureUnlocked(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages)
    {
        if (!IsEnabled)
        {
            // Hide Teleport access while retaining every saved stage and score.
            maps.Items.RemoveAll(map => map.MapId == MapId);
            return;
        }
        if (!IsUnlocked(stages)) return;
        MapManager.AddMap(maps, MapId);
        MapManager.UpdateMap(maps, MapId, 1);
        StageManager.AddStage(stages, FirstStageId);
    }

    public static bool ReturnToYoppleIfUnavailable(YwpUserData userData)
    {
        if (!IsUnavailableMap(userData.CurrentStageID / 1000)) return false;
        userData.CurrentStageID = (int)UnlockStageId;
        return true;
    }
}
