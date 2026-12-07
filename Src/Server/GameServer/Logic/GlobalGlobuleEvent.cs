using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Catalog = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleCatalog;
using Data = Puniemu.Src.DataManager.Logic.DataManager;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class GlobalGlobuleEvent
{
    public const string Switch = "GlobalGlobuleEnabled";
    public const string TitleAsset = "map_text_globule.png";
    public const string MapButtonAsset = "map_btn_global_globule.png";
    public const int Version = 2055000625;
    private const int StoryStartMapId = 1001;
    private const string MapTable = "ywp_mst_map";
    private const string MissionTable = "ywp_mst_daily_event_mission";
    private const string ResourceTable = "ywp_mst_version_resource";
    private const string EventTable = "ywp_mst_event";
    private const int MissionVersion = 2055000652;
    private const int MapButtonVersion = 2055000629;
    private const int MapReturnVersion = 2055000638;
    private const int FriendMissionIcon = 5;
    private const string ResourceRevision = "2026110703";
    private const string MapButtonRevision = "2026111001";
    // The historical catalog remains available to tests/archives, not to the
    // live game. Old settings and service environment overrides cannot enable it.
    public static bool Enabled => false;
    public static bool IsPaused => Data.IsWibWob && !Enabled;

    public static void Configure(WebApplication app)
    {
        if (!Data.IsWibWob) return;
        GlobalGlobulePublication.CloseMasters(Data.GameDataManager.GamedataCache);
        app.Logger.LogInformation("[Global Globule retired] Mega Puninyan World removed; legacy settings are ignored.");
    }

    public static bool ReturnToStoryIfPaused(YwpUserData data)
    {
        if (!IsPaused || data.CurrentStageID / 1000 != Catalog.MapId) return false;
        data.CurrentStageID = StoryStartMapId * 1000 + 1;
        return true;
    }

    public static async Task<bool> ReturnAccountToStoryAsync(string? key)
    {
        if (!IsPaused || string.IsNullOrEmpty(key)) return false;
        var user = await UDM.GetYwpUserAsync<JObject>(key, "ywp_user_data");
        if (user == null || (user.Value<int?>("nowStageId") ?? 0) / 1000 != Catalog.MapId) return false;
        // Change just the location of the existing account; keep even fields
        // that are not declared in the typed user payload.
        user["nowStageId"] = StoryStartMapId * 1000 + 1;
        await UDM.SetYwpUserAsync(key, "ywp_user_data", user);
        return true;
    }

    public static string VisibleUserMaps(string? stored) => FilterRows(stored, id => id == Catalog.MapId);
    public static string VisibleUserStages(string? stored) => FilterRows(stored, id => id / 1000 == Catalog.MapId);
    private static string FilterRows(string? stored, Func<long, bool> hidden)
    {
        if (!IsPaused || string.IsNullOrEmpty(stored)) return stored ?? "";
        return string.Join('*', stored.Split('*').Where(row =>
            !long.TryParse(row.Split('|', 2)[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || !hidden(id)));
    }

    public static bool BossOpen(TableParser<YwpUserStage> stages) => Catalog.Stages.Take(4).All(stage =>
        stages.Items.Any(row => row.StageId == stage.Id && row.NumClear > 0));

    public static void EnsureMap(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages)
    {
        if (!Enabled) return;
        MapManager.AddMap(maps, Catalog.MapId);
        MapManager.UpdateMap(maps, Catalog.MapId, 1);
        foreach (var stage in Catalog.Stages)
            if (stage.Id != Catalog.BossStage || BossOpen(stages)) StageManager.AddStage(stages, stage.Id);
    }

    public static bool CanStart(long stageId, TableParser<YwpUserStage> stages, IReadOnlyCollection<long> team)
    {
        if (!Enabled || !Catalog.IsStage(stageId)) return false;
        if (stageId == Catalog.BossStage) return BossOpen(stages);
        return team.Contains(Catalog.Stages[(int)(stageId - Catalog.FirstStage)].Youkai);
    }

    public static string StageLockedMessage(long stageId)
    {
        if (stageId == Catalog.BossStage)
            return "Use the required Yo-kai, or\nclear the first four challenges\nto face Mega Puninyan.";

        var stage = Catalog.Stages[(int)(stageId - Catalog.FirstStage)];
        var quest = Catalog.Missions.Single(mission => mission.Global &&
            mission.Prize.Type == RewardType.Yokai && mission.Prize.Id == stage.Youkai);
        return $"Add {stage.Name} to your team.\nClaim the reward from\n{quest.Name}.";
    }

    public static float BefriendRate(IEnumerable<long> team) => .01f + team.Distinct().Sum(id =>
        id == Catalog.MegaPuninyan ? .01f : Catalog.IsGlobule(id) ? .005f : 0f);

    public static void AppendMasters(ConcurrentDictionary<string, string> cache, bool includeMapButton = true)
    {
        var changed = new Dictionary<string, string>();
        JObject Root(string table) => JObject.Parse(cache[table]);
        void Publish(string table, JObject root)
        {
            int revision = table switch
            {
                MapTable => MapReturnVersion,
                MissionTable => MissionVersion,
                ResourceTable when includeMapButton => MapButtonVersion,
                _ => Version
            };
            root["version"] = Math.Max(root.Value<int?>("version") ?? 0, revision);
            changed[table] = root.ToString(Formatting.None);
        }
        void Packed(string table, IEnumerable<string> rows, int keyFields = 1)
        {
            var root = Root(table);
            var current = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries);
            string Key(string row) => string.Join('|', row.Split('|').Take(keyFields));
            var ids = current.Select(Key).ToHashSet();
            var added = rows.ToArray();
            if (added.Any(row => !ids.Add(Key(row))))
                throw new InvalidDataException("Global Globule ID collision in " + table);
            root["tableData"] = string.Join('*', current.Concat(added));
            Publish(table, root);
        }
        void Structured(string table, string key, IEnumerable<JObject> rows)
        {
            var root = Root(table);
            var existing = (JArray)root["data"]!;
            foreach (var row in rows)
            {
                if (existing.Any(old => JToken.DeepEquals(old[key], row[key])))
                    throw new InvalidDataException("Global Globule ID collision in " + table);
                existing.Add(row);
            }
            Publish(table, root);
        }

        var mapMaster = Root(MapTable);
        var maps = (JArray)mapMaster["data"]!;
        var map = (JObject)maps.Single(row => row.Value<int>("mapId") == 2001).DeepClone();
        map["mapId"] = Catalog.MapId;
        map["mapType"] = 3;
        map["mapName"] = "Mega Puninyan World";
        map["description"] = "Four Globule challenges and one big showdown.";
        map["tagName"] = TitleAsset;
        map["sort"] = 200;
        if (maps.Any(row => row.Value<int>("mapId") == Catalog.MapId))
            throw new InvalidDataException("Global Globule ID collision in " + MapTable);
        // Back searches for an incoming map link. Springdale's Next and
        // sewer links are already in use; the spare extra link is for Back.
        maps.Single(row => row.Value<int>("mapId") == StoryStartMapId)["extraMapId"] = Catalog.MapId;
        maps.Add(map);
        Publish(MapTable, mapMaster);

        var stageRoot = Root("ywp_mst_stage");
        var stageTemplate = stageRoot["data"]!.Single(row => row.Value<int>("stageId") == 2001001);
        var bossTemplate = stageRoot["data"]!.Single(row => row.Value<int>("stageId") == Catalog.MeganyanStage);
        var stageRows = new List<JObject>();
        var conditions = new List<JObject>();
        var parameters = new List<string>();
        var sets = new List<string>();
        var battles = Root("stage_data");
        foreach (var stage in Catalog.Stages)
        {
            bool boss = stage.Id == Catalog.BossStage;
            var row = (JObject)(boss ? bossTemplate : stageTemplate).DeepClone();
            row["mapId"] = Catalog.MapId;
            row["stageId"] = stage.Id;
            row["stageNo"] = stage.Id - Catalog.FirstStage + 1;
            row["stageName"] = stage.Name;
            row["enemySetId"] = stage.Id * 10;
            row["firstStageFlg"] = stage.Id == Catalog.FirstStage ? 1 : 0;
            row["continueDisableFlg"] = boss ? 1 : 0;
            row["nextStageRelationCode"] = "";
            row["hideStageRelationCode"] = "";
            int enemy = stage.Id * 100 + 1;
            parameters.Add($"{enemy}|{stage.Youkai}|{stage.Hp}|{stage.Attack}|{stage.Seconds}|0|0|10000|0|0");
            sets.Add($"{stage.Id * 10}|{enemy}|0|0");
            for (int i = 0; i < stage.Stars.Length; i++)
            {
                int conditionId = stage.Id * 10 + i + 1;
                var star = stage.Stars[i];
                row[$"starGetConditionId{i + 1}"] = conditionId;
                conditions.Add(new JObject
                {
                    ["conditionId"] = conditionId, ["conditionType"] = (int)star.Type,
                    ["conditionVal1"] = star.Value, ["conditionVal2"] = 0, ["conditionVal3"] = 0,
                    ["description"] = star.Label, ["openStageIdList"] = "",
                    ["responseTableInfo"] = $"{conditionId}|{(int)star.Type}|{star.Label}|{star.Value}|0|0",
                });
            }
            stageRows.Add(row);
            var battleEnemy = new JObject
            {
                ["id"] = enemy, ["defBefriends"] = 0, ["befriendDisabled"] = false,
            };
            // GameStart applies the boss's team bonus to the normal food lottery.
            battleEnemy["baseBefriendRatePercent"] = boss ? 1 : 2;
            battles.Add(stage.Id.ToString(CultureInfo.InvariantCulture), JObject.FromObject(new
            {
                enemy = new[] { battleEnemy },
                first_reward = new[] { new { itemId = stage.FirstReward.Id, itemType = (int)stage.FirstReward.Type, itemCnt = stage.FirstReward.Count } },
                mapYoukaiId = stage.Youkai,
                menufunc_edit = Array.Empty<object>(),
                tutorial_edit = new { requests = (object?)null, response = (object?)null },
                altUnlock = new[] { -1 }, locked_stage = Array.Empty<object>(), item_drops = Array.Empty<object>(),
            }));
        }
        Structured("ywp_mst_stage", "stageId", stageRows);
        Structured("ywp_mst_stage_condition", "conditionId", conditions);
        Packed("ywp_mst_youkai_enemy_param", parameters);
        Packed("ywp_mst_youkai_enemy_set", sets);
        changed["stage_data"] = battles.ToString(Formatting.None);

        var roster = Root("ywp_mst_youkai");
        var names = Catalog.Stages.ToDictionary(stage => stage.Youkai.ToString(CultureInfo.InvariantCulture), stage => stage.Name);
        roster["tableData"] = string.Join('*', roster.Value<string>("tableData")!.Split('*').Select(row =>
        {
            var fields = row.Split('|');
            if (!names.TryGetValue(fields[0], out var name)) return row;
            fields[1] = name;
            return string.Join('|', fields);
        }));
        Publish("ywp_mst_youkai", roster);
        Packed("ywp_mst_youkai_bonus_effect", GlobalGlobuleCombat.Passives.Select(passive =>
            $"{passive.Id}|1|{passive.Description}|1|0|0|0|0|"), keyFields: 2);
        Packed("ywp_mst_youkai_bonus_effect_level", GlobalGlobuleCombat.Passives.SelectMany(passive =>
            Enumerable.Range(1, passive.Maximum).Select(level =>
                $"{passive.Id}|1|{level}|{GlobalGlobuleCombat.Description(passive.Id, level)}|0|0|0|")), keyFields: 3);
        Packed(MissionTable, Catalog.Missions.Select(mission =>
        {
            int icon = mission.Global ? FriendMissionIcon : 1;
            return $"{mission.Id}|3|{mission.Name}|{mission.Description}|||{icon}|0|0|0|0|1|0|0|0|{mission.Prize.Label}|{(int)mission.Prize.Type}|{mission.Prize.Id}|{mission.Prize.Count}|0";
        }));
        var resourceRows = new List<string> { $"160807|{TitleAsset}|image/map/|{ResourceRevision}|1|4.0.7" };
        JArray? events = null;
        if (includeMapButton)
        {
            resourceRows.Add($"160900|{MapButtonAsset}|image/map/|{MapButtonRevision}|1|4.0.7");
            events = JArray.Parse(cache[EventTable]);
            if (events.Any(row => row.Value<int>("eventId") == Catalog.MapId))
                throw new InvalidDataException("Global Globule map button event ID already exists.");

            // Use the native default map shortcut, also used by Mystery Way.
            // The game dispatches it by destination and the unlocked user map.
            var shortcut = (JObject)events.Single(row => row.Value<int>("eventId") == 1 && row.Value<int>("eventNo") == 1).DeepClone();
            shortcut["eventId"] = Catalog.MapId;
            shortcut["description"] = map["mapName"]!.DeepClone();
            shortcut["generalIntParam2"] = Catalog.MapId;
            shortcut["mapIconName"] = MapButtonAsset;
            shortcut["mapIconSort"] = 2;
            shortcut["eventButtonHiddenFlg"] = 0;
            events.Add(shortcut);
        }
        Packed(ResourceTable, resourceRows);

        var revisions = changed.Where(entry => entry.Key.StartsWith("ywp_mst_", StringComparison.Ordinal))
            .ToDictionary(entry => entry.Key, entry => JObject.Parse(entry.Value).Value<int>("version"));
        if (events != null) revisions.Add(EventTable, MapButtonVersion);

        foreach (string indexName in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = Root(indexName);
            var rows = index.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            rows.RemoveAll(row => revisions.ContainsKey(row.Split('|')[0]));
            rows.AddRange(revisions.Select(entry => $"{entry.Key}|{entry.Value}"));
            index["tableData"] = string.Join('*', rows);
            index["version"] = Math.Max(index.Value<int>("version"), MissionVersion);
            cache[indexName] = index.ToString(Formatting.None);
        }
        foreach (var entry in changed) cache[entry.Key] = entry.Value;
        if (events != null) cache[EventTable] = events.ToString(Formatting.None);
        cache["mstVersionMaster"] = Math.Max(int.Parse(cache["mstVersionMaster"]), MissionVersion).ToString(CultureInfo.InvariantCulture);
    }
}
