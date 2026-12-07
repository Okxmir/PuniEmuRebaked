using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class TerrorEventData
{
    public const int EventId = 4;
    public const int ZombieNightMapId = 3010;
    public const int ZombieNightNavigationStageId = 3010000;
    public const int ZombieNightSecretOriginStageId = 3010009;
    public const int ZombieNightSecretStageId = 3010011;

    public static bool CanUnlockFollowingStage(long stageId, int paidContinues) =>
        stageId / 1000 != ZombieNightMapId || paidContinues == 0;
    public static bool IsEnabled => !HalloweenRetirement.IsRetired;
    public static IReadOnlyList<int> OrderedMapIds { get; } = Array.AsReadOnly(
        new[] { 3004, 3007, 3001, 3005, 3008, 3002, 3006, 3009, 3003, ZombieNightMapId });

    public static bool IsEventMap(long mapId) => OrderedMapIds.Contains((int)mapId);

    public static bool IsSceneryOnlyMap(long mapId) =>
        IsEventMap(mapId) &&
        !MasterStageData.StageItems.Any(stage => stage.StageId / 1000 == mapId && stage.StageType is 1 or 2);

    public static bool IsNormalMap(long mapId) => mapId is 3004 or 3007 or 3001;

    public static bool IsSuperMap(long mapId) => mapId is 3005 or 3008 or 3002;

    public static bool IsUltraMap(long mapId) => mapId is 3006 or 3009 or 3003;

    public static bool UsesOwnRareStatistics(long stageId, long enemyId) =>
        (stageId is 3004009 or 3007010 or 3001006 or 3005004 or 3008009 or 3002003 or
                    3006003 or 3009008 or 3003003) &&
        enemyId == stageId * 100 + 9;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var pack = JObject.Parse(cache["terror_event"]);
        if (pack.Value<int>("schema") != 1 || pack.Value<int>("eventId") != EventId ||
            !pack["orderedMapIds"]!.Values<int>().SequenceEqual(OrderedMapIds))
            throw new InvalidDataException("Invalid Terror Time export.");

        var maps = JObject.Parse(cache["ywp_mst_map"]);
        var mapRows = (JArray)maps["data"]!;
        foreach (var row in (JArray)pack["maps"]!)
        {
            if (mapRows.Any(m => m.Value<int>("mapId") == row.Value<int>("mapId")))
                throw new InvalidDataException("Terror Time map already exists.");
            mapRows.Add(row.DeepClone());
        }
        maps["version"] = Math.Max(maps.Value<int>("version") + 1, 90).ToString();
        cache["ywp_mst_map"] = maps.ToString(Formatting.None);

        var stages = JObject.Parse(cache["ywp_mst_stage"]);
        var stageRows = (JArray)stages["data"]!;
        foreach (var row in (JArray)pack["stages"]!)
        {
            var existing = stageRows.Single(s => s.Value<int>("stageId") == row.Value<int>("stageId"));
            existing.Replace(row.DeepClone());
        }
        // The native client resolves the selected map through currentStageID.
        // This hidden reference has no route marker, user progression or battle.
        foreach (var row in (JArray)pack["navigationStages"]!)
        {
            if (row.Value<int>("stageId") != ZombieNightNavigationStageId ||
                row.Value<int>("mapId") != ZombieNightMapId || row.Value<int>("stageType") != 0 ||
                stageRows.Any(s => s.Value<int>("stageId") == row.Value<int>("stageId")))
                throw new InvalidDataException("Invalid Zombie Night navigation reference.");
            stageRows.Add(row.DeepClone());
        }
        foreach (var row in (JArray)pack["zombieNightStages"]!)
        {
            if (row.Value<int>("mapId") != ZombieNightMapId ||
                row.Value<int>("stageId") / 1000 != ZombieNightMapId || row.Value<int>("stageType") is not (1 or 2) ||
                row.Value<int>("stageNo") < 1 ||
                stageRows.Any(s => s.Value<int>("stageId") == row.Value<int>("stageId")))
                throw new InvalidDataException("Invalid Zombie Night battle stage.");
            stageRows.Add(row.DeepClone());
        }
        stages["version"] = Math.Max(stages.Value<int>("version") + 1, 1089).ToString();
        cache["ywp_mst_stage"] = stages.ToString(Formatting.None);

        var conditions = JObject.Parse(cache["ywp_mst_stage_condition"]);
        var conditionRows = (JArray)conditions["data"]!;
        var replacements = ((JArray)pack["normalStageConditions"]!).Concat((JArray)pack["superStageConditions"]!)
            .Concat((JArray)pack["ultraStageConditions"]!)
            .Concat((JArray)pack["zombieNightStageConditions"]!)
            .ToDictionary(r => r.Value<long>("conditionId"));
        foreach (var original in conditionRows.ToList())
        {
            long id = original.Value<long>("conditionId");
            if (!IsEventMap(id / 10000)) continue;
            if (replacements.Remove(id, out var replacement)) original.Replace(replacement.DeepClone());
            else original.Remove();
        }
        foreach (var replacement in replacements.Values) conditionRows.Add(replacement.DeepClone());
        conditions["version"] = Math.Max(conditions.Value<int>("version") + 1, 89).ToString();
        cache["ywp_mst_stage_condition"] = conditions.ToString(Formatting.None);

        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_param", "normalEnemyParams", 1087, IsNormalMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_set", "normalEnemySets", 1072, IsNormalMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_param", "superEnemyParams", 1088, IsSuperMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_set", "superEnemySets", 1073, IsSuperMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_param", "ultraEnemyParams", 1089, IsUltraMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_set", "ultraEnemySets", 1074, IsUltraMap);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_param", "zombieNightEnemyParams", 1093, map => map == ZombieNightMapId);
        ApplyEnemyRows(cache, pack, "ywp_mst_youkai_enemy_set", "zombieNightEnemySets", 1076, map => map == ZombieNightMapId);
        var rareEnemies = JArray.Parse(cache["rare_enemy"]);
        foreach (var row in (JArray)pack["normalRareEnemies"]!) rareEnemies.Add(row.DeepClone());
        foreach (var row in (JArray)pack["superRareEnemies"]!) rareEnemies.Add(row.DeepClone());
        foreach (var row in (JArray)pack["ultraRareEnemies"]!) rareEnemies.Add(row.DeepClone());
        cache["rare_enemy"] = rareEnemies.ToString(Formatting.None);

        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var entry in ((JObject)pack["stageData"]!).Properties())
        {
            if (battles.ContainsKey(entry.Name))
                throw new InvalidDataException($"Terror Time battle already exists: {entry.Name}.");
            battles.Add(entry.Name, entry.Value.DeepClone());
        }
        cache["stage_data"] = battles.ToString(Formatting.None);

        var events = JArray.Parse(cache["ywp_mst_event"]);
        if (events.Any(e => e.Value<int>("eventId") == EventId))
            throw new InvalidDataException("Terror Time event ID already exists.");
        if (!MysteryWayAccess.IsEnabled)
            foreach (var oldEvent in events.Where(e => e.Value<int>("eventId") == 1))
                oldEvent["eventButtonHiddenFlg"] = 1;
        events.Add(pack["event"]!.DeepClone());
        cache["ywp_mst_event"] = events.ToString(Formatting.None);

        var resources = JObject.Parse(cache["ywp_mst_version_resource"]);
        var rows = resources.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var replacement in pack["resourceRows"]!.Values<string>())
        {
            var fields = replacement!.Split('|');
            int index = rows.FindIndex(r => r.Split('|')[0] == fields[0]);
            if (index >= 0)
            {
                if (rows[index].Split('|')[1] != fields[1])
                    throw new InvalidDataException($"Terror Time resource ID collision: {fields[0]} / {rows[index].Split('|')[1]} / {fields[1]}.");
                rows[index] = replacement;
            }
            else
            {
                if (rows.Any(r => r.Split('|')[1] == fields[1]))
                    throw new InvalidDataException("Terror Time resource name collision.");
                rows.Add(replacement);
            }
        }
        resources["tableData"] = string.Join('*', rows);
        resources["version"] = Math.Max(resources.Value<int>("version") + 1, 2257).ToString();
        cache["ywp_mst_version_resource"] = resources.ToString(Formatting.None);
        cache.TryRemove("terror_event", out _);
    }

    private static void ApplyEnemyRows(ConcurrentDictionary<string, string> cache, JObject pack,
        string tableName, string packKey, int minimumVersion, Func<long, bool> isAllowedMap)
    {
        var master = JObject.Parse(cache[tableName]);
        var rows = master.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var replacement in pack[packKey]!.Values<string>())
        {
            long id = long.Parse(replacement!.Split('|')[0]);
            long mapId = id / (tableName == "ywp_mst_youkai_enemy_param" ? 100000 : 10000);
            if (!isAllowedMap(mapId)) throw new InvalidDataException("Enemy override outside configured Terror Time maps.");
            int index = rows.FindIndex(row => row.Split('|')[0] == id.ToString());
            if (index >= 0) rows[index] = replacement;
            else rows.Add(replacement);
        }
        master["tableData"] = string.Join('*', rows);
        master["version"] = Math.Max(master.Value<int>("version") + 1, minimumVersion).ToString();
        cache[tableName] = master.ToString(Formatting.None);
    }

    public static bool IsUnlocked(long mapId, TableParser<YwpUserStage> stages)
    {
        int index = OrderedMapIds.ToList().IndexOf((int)mapId);
        return IsEnabled && index >= 0 && OrderedMapIds.Take(index).All(previous =>
            stages.Items.Any(s => s.StageId == previous * 1000L + 15 &&
                                  (s.StageStatus == 1 || s.NumClear > 0)));
    }

    public static bool CanStartStage(TableParser<YwpUserStage> stages, long stageId) =>
        stageId != ZombieNightNavigationStageId &&
        !IsSceneryOnlyMap(stageId / 1000) && IsUnlocked(stageId / 1000, stages) &&
        stages.Items.Any(s => s.StageId == stageId && s.StageStatus != 2);

    public static void EnsureUnlocked(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages,
        TableParser<YwpUserEvent>? events = null)
    {
        if (!IsEnabled)
        {
            maps.Items.RemoveAll(map => HalloweenRetirement.IsMap(map.MapId));
            stages.Items.RemoveAll(stage => HalloweenRetirement.IsStage(stage.StageId));
            events?.Items.RemoveAll(row => HalloweenRetirement.IsEvent(row.EventId));
            return;
        }
        // The native Event button searches for the last existing user_map row
        // along nextMapId; it does not check IsUnlocked. Keep future maps in
        // the master only, including when repairing saves from the first release.
        maps.Items.RemoveAll(map => IsEventMap(map.MapId) && !IsUnlocked(map.MapId, stages));
        foreach (int mapId in OrderedMapIds)
        {
            if (!IsUnlocked(mapId, stages)) continue;
            MapManager.AddMap(maps, mapId);
            MapManager.UpdateMap(maps, mapId, 1);
            if (!IsSceneryOnlyMap(mapId)) StageManager.AddStage(stages, mapId * 1000L + 1);
        }
        OrcanosMLairData.EnsureUnlocked(maps, stages);
        if (events != null && !events.Items.Any(e => e.EventId == EventId && e.EventNo == 1))
            events.AddItem(new YwpUserEvent
            {
                EventId = EventId, EventNo = 1, GeneralIntValue1 = 1,
                ChanceTimeSec = "", ChanceTimeOpenFlg = "",
                GeneralStringValue1 = "", GeneralStringValue2 = "", GeneralStringValue3 = "",
                GeneralStringValue4 = "", GeneralStringValue5 = ""
            });
    }
}
