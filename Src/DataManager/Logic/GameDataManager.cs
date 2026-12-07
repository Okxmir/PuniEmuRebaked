using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.DataManager.Logic;

public class GameDataManager
{
    public ConcurrentDictionary<string, string> GamedataCache = new();
    public GameDataManager()
    {
        CacheGamedataFromResources();
    }
    private readonly ConcurrentDictionary<string, (string Source, string Data)> _tableDataCache = new();
    private readonly ConcurrentDictionary<(string Name, Type Type, bool Extract), (string Source, object Table)> _parsedMasterCache = new();
    private readonly object _masterCacheLock = new();

    public string GetTableStringFromJson(string tableId)
    {
        var raw = GamedataCache[tableId];
        if (_tableDataCache.TryGetValue(tableId, out var cached) && ReferenceEquals(cached.Source, raw))
            return cached.Data;
        var json = JsonConvert.DeserializeObject<Dictionary<string, object>>(raw);
        var data = (string)json!["tableData"];
        _tableDataCache[tableId] = (raw, data);
        return data;
    }

    public TableParser<T> GetMasterTable<T>(string tableId, bool extractTableData = true) where T : class, new()
    {
        var source = extractTableData ? GetTableStringFromJson(tableId) : GamedataCache[tableId];
        if (!TableParser<T>.CanCopyMasterRows)
            return new TableParser<T>(source);
        var key = (tableId, typeof(T), extractTableData);
        lock (_masterCacheLock)
        {
            if (!_parsedMasterCache.TryGetValue(key, out var cached) || !ReferenceEquals(cached.Source, source))
            {
                cached = (source, new TableParser<T>(source));
                _parsedMasterCache[key] = cached;
            }
            return ((TableParser<T>)cached.Table).CopyMasterTable();
        }
    }
    // Exists only while the constructor applies overlays. Reuse the already
    // parsed JSON of a committed master instead of rebuilding large object trees.
    private ConditionalWeakTable<string, JObject>? _startupJsonCache;
    private JObject ParseMasterObject(string raw)
    {
        if (_startupJsonCache?.TryGetValue(raw, out var parsed) == true) return parsed;
        return JObject.Parse(raw);
    }
    private string SerializeMasterObject(JToken value)
    {
        string raw = value.ToString(Formatting.None);
        if (_startupJsonCache != null && value is JObject root)
            _startupJsonCache.Add(raw, root);
        return raw;
    }
    private void CacheGamedataFromResources()
    {
        var assembly = Assembly.GetExecutingAssembly();
        string rootNamespace = assembly.GetName().Name!;
        string[] resourceNames = assembly.GetManifestResourceNames();

        foreach (var resourceName in resourceNames.Where(name =>
                     name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            using (Stream stream = assembly.GetManifestResourceStream(resourceName)!)
            {
                if (stream != null)
                {
                    using (StreamReader reader = new StreamReader(stream, encoding: Encoding.UTF8))
                    {
                        string content = reader.ReadToEnd();
                        var filteredName = resourceName
                            .Replace($"{rootNamespace}.Resources.", "")
                            .Replace(".txt", "");

                        // Gacha dates, price and display configuration are read
                        // directly from the versioned embedded master.

                        GamedataCache[filteredName] = content;
                    }
                }
            }
        }

        _startupJsonCache = new();
        int sourceResourceVersion = ParseMasterObject(GamedataCache["ywp_mst_version_resource"]).Value<int>("version");

        PatchMtWildwoodEmenyanStage();
        PatchUptownSpringdaleRubinyanStage();
        PatchDowntownSpringdaleSapphinyanStage();
        PatchBlossomHeightsTopanyanStage();
        PatchRubinyanStableNormalBattle();
        PatchMtWildwoodRouteResourceVersion();
        PatchUptownSpringdaleRouteResourceVersion();
        PatchDowntownSpringdaleRouteResourceVersion();
        PatchBlossomHeightsRouteResourceVersion();
        PatchYoKaiCirclesLocalizationResourceVersion();
        PatchYoKaiCirclesIconResourceVersion();
        PatchGemnyanSecretStageMusic();
        PatchGemnyanSecretBgmResourceVersion();
        PatchDeveloperProfileIcons();
        PatchDeveloperOnlyProfileTitles();
        PatchMuseumLegendMedalliumPage();
        PatchMysteryWayUltraBlingosAttack();
        PatchOldMansionExteriorMap();
        PatchSewerRareEncounterEnemyParameters();
        HospitalMapData.AppendToMasterCache(GamedataCache);
        MuseumMapData.AppendToMasterCache(GamedataCache);
        MuseumMapData.AppendPortalResources(GamedataCache);
        // Map overlays must not downgrade a newer supplied resource manifest.
        var resourceManifest = ParseMasterObject(GamedataCache["ywp_mst_version_resource"]);
        resourceManifest["version"] = Math.Max(sourceResourceVersion, resourceManifest.Value<int>("version")).ToString();
        GamedataCache["ywp_mst_version_resource"] = SerializeMasterObject(resourceManifest);
        PatchHitodamaShopMasterVersion();

        // The shipped mission master stops its tribe boss series at
        // McKraken. Add the later story bosses after every resource has been
        // cached so GetMaster exposes the same rows that MissionManager uses.
        Server.GameServer.Logic.OldMansionMissionData
            .AppendToMasterCache(GamedataCache);
        Server.GameServer.Logic.ManorUsapyonMissionData
            .AppendToMasterCache(GamedataCache);
        MuseumMissionData.AppendToMasterCache(GamedataCache);
        Server.GameServer.Logic.ExtendedTribeMissionData
            .AppendToMasterCache(GamedataCache);
        Server.GameServer.Logic.BetrayalMissionData
            .AppendToMasterCache(GamedataCache);
        Server.GameServer.Logic.InfiniteInfernoMissionData
            .AppendToMasterCache(GamedataCache);
        Server.GameServer.Logic.DivineParadiseMissionData
            .AppendToMasterCache(GamedataCache);
        DidgeaiBossTestData.AppendToMasterCache(GamedataCache);
        ManorInteriorMapData.AppendToMasterCache(GamedataCache);
        TerrorEventData.AppendToMasterCache(GamedataCache);
        OrcanosMLairData.AppendToMasterCache(GamedataCache);
        TerrorPointData.AppendToMasterCache(GamedataCache);
        TerrorMissionData.AppendToMasterCache(GamedataCache);
        PublishScoreAttackResourceVersions();
        PublishCurrentMasterVersions();
        HalloweenRetirement.ApplyToMasterCache(GamedataCache);
        WalnutVillageData.AppendToMasterCache(GamedataCache);
        LibertynyanScoreAttackData.AppendToMasterCache(GamedataCache);
        PandanokoScoreAttackData.AppendToMasterCache(GamedataCache);
        ScrambleChristmasItems.AppendToMasterCache(GamedataCache);
        _startupJsonCache = null;
    }

    private void PublishCurrentMasterVersions()
    {
        const int currentMasterVersion = MuseumMapData.DinoDnaFusionMasterVersion;
        var versions = new Dictionary<string, int>
        {
            ["ywp_mst_deck"] = 2,
            ["ywp_mst_conflate"] = 12,
            ["ywp_mst_youkai"] = 2055000653,
            ["ywp_mst_youkai_skill"] = 2055000653,
            ["ywp_mst_youkai_skill_level"] = 2055000653,
            ["ywp_mst_youkai_bonus_effect"] = 2055000653,
            ["ywp_mst_youkai_bonus_effect_level"] = 2055000653,
            ["ywp_mst_player_icon"] = 25,
            ["ywp_mst_player_title"] = 25,
            ["ywp_mst_player_plate"] = 31,
            ["ywp_mst_item"] = 47,
            // Supersede revision 101, which omitted the Halloween coin machines.
            ["ywp_mst_gacha"] = 103,
            ["ywp_mst_version_resource"] = MuseumMapData.BattleBackgroundResourceVersion,
            ["ywp_mst_login_stamp_reward"] = 233,
            ["ywp_mst_map"] = MuseumMapData.InteriorResourceVersion,
            ["ywp_mst_mission"] = MuseumMissionData.MasterVersion,
            ["ywp_mst_youkai_legend_release"] = 13,
            ["ywp_mst_stage"] = MuseumMapData.BattleMusicMasterVersion,
            ["ywp_mst_stage_condition"] = 97,
            ["ywp_mst_youkai_enemy_set"] = 1080,
            ["ywp_mst_youkai_enemy_param"] = 1104,
            ["ywp_mst_score_attack_reward"] = 28,
            ["ywp_mst_event_block"] = 33,
            ["ywp_mst_event_point_trade"] = 36,
            ["ywp_mst_event_stage_assist"] = 43,
            ["ywp_mst_event_youkai_assist"] = 46,
            ["ywp_mst_daily_event_mission"] = 9,
            // Refresh the index for the current Oni Bingo-kai catalogue.
            ["ywp_mst_version_master"] = currentMasterVersion,
            ["ywp_mst_version_master_unchecked"] = currentMasterVersion,
        };
        foreach (var entry in versions)
        {
            var table = ParseMasterObject(GamedataCache[entry.Key]);
            table["version"] = Math.Max(table.Value<int>("version"), entry.Value).ToString();
            GamedataCache[entry.Key] = SerializeMasterObject(table);
        }
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = ParseMasterObject(GamedataCache[name]);
            index["tableData"] = string.Join('*', index.Value<string>("tableData")!.Split('*').Select(row =>
            {
                var fields = row.Split('|');
                if (fields.Length != 2) return row;
                if (fields[0] == "ywp_mst_event") return fields[0] + "|" + Math.Max(int.Parse(fields[1]), 61);
                return versions.ContainsKey(fields[0])
                    ? fields[0] + "|" + ParseMasterObject(GamedataCache[fields[0]]).Value<int>("version") : row;
            }));
            GamedataCache[name] = SerializeMasterObject(index);
        }
        GamedataCache["mstVersionMaster"] = Math.Max(
            int.Parse(GamedataCache["mstVersionMaster"]), currentMasterVersion).ToString();
    }

    /// <summary>
    /// Keeps every part of the active Score Attack rotation in sync. The
    /// opponent shown on the menu, the enemy used by the final wave and the
    /// weekly ranking rewards must all describe the same Yo-kai. The matching
    /// tribe G Coin is changed in the reward table at the same time.
    /// </summary>
    private void PublishScoreAttackResourceVersions()
    {
        // Map overlays also touch these tables. Refresh them after all overlays,
        // so clients actually reacquire the active boss after a rotation.
        var versions = new Dictionary<string, string>();
        foreach (var name in new[] { "ywp_mst_youkai_enemy_param", "ywp_mst_version_resource" })
        {
            var table = ParseMasterObject(GamedataCache[name]);
            // Refresh the active Score Attack rotation after these overlays.
            // Existing image resources remain at their current versions.
            int revision = name == "ywp_mst_youkai_enemy_param" ? 2 : 1;
            var version = (table.Value<int>("version") + revision).ToString();
            table["version"] = version;
            GamedataCache[name] = SerializeMasterObject(table);
            versions[name] = version;
        }
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var table = ParseMasterObject(GamedataCache[name]);
            var rows = table.Value<string>("tableData")!.Split('*');
            for (int i = 0; i < rows.Length; i++)
            {
                var fields = rows[i].Split('|');
                if (fields.Length == 2 && versions.TryGetValue(fields[0], out var version))
                    rows[i] = fields[0] + "|" + version;
            }
            table["tableData"] = string.Join('*', rows);
            GamedataCache[name] = SerializeMasterObject(table);
        }
    }

    /// <summary>
    /// Lowers only the Blingos encounter at the end of Ultra Mystery Way
    /// (map 4003, stage 15) from 1039 attack to the intended 890.
    /// </summary>
    private void PatchMysteryWayUltraBlingosAttack()
    {
        const string tableName = "ywp_mst_youkai_enemy_param";
        const string ultraBlingosParameterId = "400301501";

        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawTable);
        if (table == null || !table.TryGetValue("tableData", out string? rawRows))
            return;

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 4 || fields[0] != ultraBlingosParameterId)
                continue;

            fields[3] = "890";
            rows[index] = string.Join('|', fields);
            table["tableData"] = string.Join('*', rows);
            GamedataCache[tableName] = JsonConvert.SerializeObject(table);
            return;
        }
    }

    /// <summary>
    /// Adds a third independent hidden stage to Blossom Heights, linked from
    /// displayed Stage 44 (internal 1003009). It is unlocked by clearing that
    /// stage with exactly one Rank A, B, C, D and E Yo-kai in the team and
    /// using Stunner-type Soultimates at least three times in that fight.
    /// </summary>
    private void PatchBlossomHeightsTopanyanStage()
    {
        const string stageTableName = "ywp_mst_stage";
        if (GamedataCache.TryGetValue(stageTableName, out string? rawStageTable))
        {
            var root = ParseMasterObject(rawStageTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray stages &&
                !stages.Any(row => row.Value<long>("stageId") == 1003028))
            {
                var originalHiddenStage = stages
                    .FirstOrDefault(row => row.Value<long>("stageId") == 1003026)
                    as Newtonsoft.Json.Linq.JObject;

                if (originalHiddenStage != null)
                {
                    var topanyanStage = (Newtonsoft.Json.Linq.JObject)
                        originalHiddenStage.DeepClone();
                    topanyanStage["stageId"] = 1003028;
                    topanyanStage["stageNo"] = 3;
                    topanyanStage["stageName"] = "Hidden Stage EX";
                    topanyanStage["enemySetId"] = 10030280;
                    topanyanStage["bossFlg"] = 0;
                    topanyanStage["recommendLevel"] = 50;
                    // Only Eerie/Sinistre (7) and Slippery/Insaisissable (8)
                    // Yo-kai are allowed. Both tribes may be mixed freely.
                    topanyanStage["deckForbidFlags"] = "11111100111";
                    topanyanStage["starGetConditionId1"] = 10030281;
                    topanyanStage["starGetConditionId2"] = 10030282;
                    topanyanStage["starGetConditionId3"] = 10030283;
                    stages.Add(topanyanStage);
                }
            }

            root["version"] = 59;
            GamedataCache[stageTableName] = SerializeMasterObject(root);
        }

        const string enemySetTableName = "ywp_mst_youkai_enemy_set";
        if (GamedataCache.TryGetValue(enemySetTableName, out string? rawEnemySetTable))
        {
            var enemySetTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemySetTable);
            if (enemySetTable != null &&
                enemySetTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("10030280|", StringComparison.Ordinal)))
                    rows.Add("10030280|100302801|0|0");

                enemySetTable["tableData"] = string.Join('*', rows);
                enemySetTable["version"] = "49";
                GamedataCache[enemySetTableName] = JsonConvert.SerializeObject(enemySetTable);
            }
        }

        const string enemyTableName = "ywp_mst_youkai_enemy_param";
        if (GamedataCache.TryGetValue(enemyTableName, out string? rawEnemyTable))
        {
            var enemyTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawEnemyTable);
            if (enemyTable != null && enemyTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("100302801|", StringComparison.Ordinal)))
                {
                    // Topanyan S: 50,000 HP, 500 attack every 7 seconds.
                    rows.Add("100302801|2156940|50000|500|7|0|0|3333|0|0");
                }

                enemyTable["tableData"] = string.Join('*', rows);
                enemyTable["version"] = "59";
                GamedataCache[enemyTableName] = JsonConvert.SerializeObject(enemyTable);
            }
        }

        const string conditionTableName = "ywp_mst_stage_condition";
        if (GamedataCache.TryGetValue(conditionTableName, out string? rawConditionTable))
        {
            var root = ParseMasterObject(rawConditionTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray conditions)
            {
                if (!conditions.Any(row => row.Value<long>("conditionId") == 10030094))
                {
                    conditions.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["conditionId"] = 10030094,
                        ["conditionType"] = 30,
                        ["conditionVal1"] = 5,
                        ["conditionVal2"] = 1,
                        ["conditionVal3"] = 3,
                        ["description"] = "Use one Rank A, B, C, D and E Yo-kai and 3 stun Soultimates",
                        ["openStageIdList"] = "Hidden Stage EX",
                        ["responseTableInfo"] =
                            "10030094|30|Use one Rank A, B, C, D and E Yo-kai and 3 stun Soultimates|5|1|3",
                    });
                }

                for (int star = 1; star <= 3; star++)
                {
                    long sourceConditionId = 10030260 + star;
                    long targetConditionId = 10030280 + star;
                    if (conditions.Any(row =>
                            row.Value<long>("conditionId") == targetConditionId))
                        continue;

                    var source = conditions.FirstOrDefault(row =>
                        row.Value<long>("conditionId") == sourceConditionId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (source == null)
                        continue;

                    var clone = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
                    clone["conditionId"] = targetConditionId;
                    string response = clone.Value<string>("responseTableInfo") ?? "";
                    int separator = response.IndexOf('|');
                    clone["responseTableInfo"] = separator >= 0
                        ? targetConditionId + response[separator..]
                        : targetConditionId.ToString();
                    conditions.Add(clone);
                }

                // The copied second star originally required Enerfly, a
                // Heartful Yo-kai that cannot be selected because this stage
                // only permits Eerie and Slippery tribes. Flumpy is Eerie and
                // therefore makes the condition achievable with a legal team.
                var topanyanSecondStar = conditions.FirstOrDefault(row =>
                    row.Value<long>("conditionId") == 10030282)
                    as Newtonsoft.Json.Linq.JObject;
                if (topanyanSecondStar != null)
                {
                    topanyanSecondStar["conditionType"] = 2;
                    topanyanSecondStar["conditionVal1"] = 2151010;
                    topanyanSecondStar["conditionVal2"] = 0;
                    topanyanSecondStar["conditionVal3"] = 0;
                    topanyanSecondStar["description"] = "Clear the Stage With Flumpy";
                    topanyanSecondStar["responseTableInfo"] =
                        "10030282|2|Clear the Stage With Flumpy|2151010|0|0";
                }
            }

            root["version"] = 78;
            GamedataCache[conditionTableName] = SerializeMasterObject(root);
        }
    }

    /// <summary>
    /// Adds an independent third hidden stage to Downtown Springdale. Displayed
    /// Stage 76 (internal 1004016) unlocks it by making a size-80 Wib Wob.
    /// Sapphinyan S has a fixed 2% befriending rate and no repeat item drops.
    /// </summary>
    private void PatchDowntownSpringdaleSapphinyanStage()
    {
        const string stageTableName = "ywp_mst_stage";
        if (GamedataCache.TryGetValue(stageTableName, out string? rawStageTable))
        {
            var root = ParseMasterObject(rawStageTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray stages &&
                !stages.Any(row => row.Value<long>("stageId") == 1004028))
            {
                var originalHiddenStage = stages
                    .FirstOrDefault(row => row.Value<long>("stageId") == 1004026)
                    as Newtonsoft.Json.Linq.JObject;

                if (originalHiddenStage != null)
                {
                    var sapphinyanStage = (Newtonsoft.Json.Linq.JObject)
                        originalHiddenStage.DeepClone();
                    sapphinyanStage["stageId"] = 1004028;
                    sapphinyanStage["stageNo"] = 3;
                    sapphinyanStage["stageName"] = "Hidden Stage EX";
                    sapphinyanStage["enemySetId"] = 10040280;
                    sapphinyanStage["bossFlg"] = 0;
                    sapphinyanStage["recommendLevel"] = 50;
                    // Allow only Mysterious (position 2) and Tough (position 3).
                    // Both tribes can be freely mixed in the same team.
                    sapphinyanStage["deckForbidFlags"] = "10011111111";
                    sapphinyanStage["starGetConditionId1"] = 10040281;
                    sapphinyanStage["starGetConditionId2"] = 10040282;
                    sapphinyanStage["starGetConditionId3"] = 10040283;
                    stages.Add(sapphinyanStage);
                }
            }

            root["version"] = 57;
            GamedataCache[stageTableName] = SerializeMasterObject(root);
        }

        const string enemySetTableName = "ywp_mst_youkai_enemy_set";
        if (GamedataCache.TryGetValue(enemySetTableName, out string? rawEnemySetTable))
        {
            var enemySetTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemySetTable);
            if (enemySetTable != null &&
                enemySetTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("10040280|", StringComparison.Ordinal)))
                    rows.Add("10040280|100402801|0|0");

                enemySetTable["tableData"] = string.Join('*', rows);
                enemySetTable["version"] = "48";
                GamedataCache[enemySetTableName] = JsonConvert.SerializeObject(enemySetTable);
            }
        }

        const string enemyTableName = "ywp_mst_youkai_enemy_param";
        if (GamedataCache.TryGetValue(enemyTableName, out string? rawEnemyTable))
        {
            var enemyTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawEnemyTable);
            if (enemyTable != null && enemyTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("100402801|", StringComparison.Ordinal)))
                {
                    // enemyId | youkaiId | HP | attack | action turn | ...
                    rows.Add("100402801|2156910|42000|420|8|0|0|3333|0|0");
                }

                enemyTable["tableData"] = string.Join('*', rows);
                enemyTable["version"] = "57";
                GamedataCache[enemyTableName] = JsonConvert.SerializeObject(enemyTable);
            }
        }

        const string conditionTableName = "ywp_mst_stage_condition";
        if (GamedataCache.TryGetValue(conditionTableName, out string? rawConditionTable))
        {
            var root = ParseMasterObject(rawConditionTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray conditions)
            {
                if (!conditions.Any(row => row.Value<long>("conditionId") == 10040164))
                {
                    conditions.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["conditionId"] = 10040164,
                        ["conditionType"] = 11,
                        ["conditionVal1"] = 80,
                        ["conditionVal2"] = 0,
                        ["conditionVal3"] = 0,
                        ["description"] = "Get a Wib Wob to Size 80 or Bigger",
                        ["openStageIdList"] = "Hidden Stage EX",
                        ["responseTableInfo"] =
                            "10040164|11|Get a Wib Wob to Size 80 or Bigger|80|0|0",
                    });
                }

                for (int star = 1; star <= 3; star++)
                {
                    long sourceConditionId = 10040260 + star;
                    long targetConditionId = 10040280 + star;
                    if (conditions.Any(row =>
                            row.Value<long>("conditionId") == targetConditionId))
                        continue;

                    var source = conditions.FirstOrDefault(row =>
                        row.Value<long>("conditionId") == sourceConditionId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (source == null)
                        continue;

                    var clone = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
                    clone["conditionId"] = targetConditionId;
                    string response = clone.Value<string>("responseTableInfo") ?? "";
                    int separator = response.IndexOf('|');
                    clone["responseTableInfo"] = separator >= 0
                        ? targetConditionId + response[separator..]
                        : targetConditionId.ToString();
                    conditions.Add(clone);
                }
            }

            root["version"] = 71;
            GamedataCache[conditionTableName] = SerializeMasterObject(root);
        }
    }

    /// <summary>
    /// Keeps the original Hidden Stage 2 intact and adds an independent second
    /// hidden stage to Mt. Wildwood. The matching secret_002 anchor is shipped
    /// in the patched map_n_002 route resource; stageNo 2 binds the stage to it.
    /// Drops remain intentionally empty in stage_data.
    /// </summary>
    private void PatchMtWildwoodEmenyanStage()
    {
        const string stageTableName = "ywp_mst_stage";
        if (GamedataCache.TryGetValue(stageTableName, out string? rawStageTable))
        {
            var root = ParseMasterObject(rawStageTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray stages &&
                !stages.Any(row => row.Value<long>("stageId") == 1002022))
            {
                var originalHiddenStage = stages
                    .FirstOrDefault(row => row.Value<long>("stageId") == 1002021)
                    as Newtonsoft.Json.Linq.JObject;

                if (originalHiddenStage != null)
                {
                    var emenyanStage = (Newtonsoft.Json.Linq.JObject)
                        originalHiddenStage.DeepClone();
                    emenyanStage["stageId"] = 1002022;
                    emenyanStage["stageNo"] = 2;
                    emenyanStage["stageName"] = "Hidden Stage EX";
                    emenyanStage["enemySetId"] = 10020220;
                    emenyanStage["recommendLevel"] = 50;
                    // Only Brave (1) and Heartful (5) Yo-kai are allowed.
                    // The two tribes can be freely mixed in the same deck.
                    emenyanStage["deckForbidFlags"] = "01110111111";
                    emenyanStage["starGetConditionId1"] = 10020221;
                    emenyanStage["starGetConditionId2"] = 10020222;
                    emenyanStage["starGetConditionId3"] = 10020223;
                    stages.Add(emenyanStage);
                }
            }

            root["version"] = 52;
            GamedataCache[stageTableName] = SerializeMasterObject(root);
        }

        const string enemySetTableName = "ywp_mst_youkai_enemy_set";
        if (GamedataCache.TryGetValue(enemySetTableName, out string? rawEnemySetTable))
        {
            var enemySetTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemySetTable);
            if (enemySetTable != null &&
                enemySetTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("10020220|", StringComparison.Ordinal)))
                    rows.Add("10020220|100202201|0|0");

                enemySetTable["tableData"] = string.Join('*', rows);
                enemySetTable["version"] = "44";
                GamedataCache[enemySetTableName] = JsonConvert.SerializeObject(enemySetTable);
            }
        }

        const string enemyTableName = "ywp_mst_youkai_enemy_param";
        if (GamedataCache.TryGetValue(enemyTableName, out string? rawEnemyTable))
        {
            var enemyTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawEnemyTable);
            if (enemyTable != null && enemyTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("100202201|", StringComparison.Ordinal)))
                {
                    // enemyId | youkaiId | HP | attack | action turn | ...
                    rows.Add("100202201|2156920|50000|650|6|0|0|3333|0|0");
                }

                enemyTable["tableData"] = string.Join('*', rows);
                enemyTable["version"] = "54";
                GamedataCache[enemyTableName] = JsonConvert.SerializeObject(enemyTable);
            }
        }

        const string conditionTableName = "ywp_mst_stage_condition";
        if (GamedataCache.TryGetValue(conditionTableName, out string? rawConditionTable))
        {
            var root = ParseMasterObject(rawConditionTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray conditions)
            {
                // Displayed stage 23 is internal stage 1002008. Its fourth
                // condition unlocks the new second pedestal. The original
                // 10020174 combo condition for Hidden Stage 2 is untouched.
                if (!conditions.Any(row => row.Value<long>("conditionId") == 10020084))
                {
                    conditions.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["conditionId"] = 10020084,
                        ["conditionType"] = 15,
                        ["conditionVal1"] = 10,
                        ["conditionVal2"] = 0,
                        ["conditionVal3"] = 0,
                        ["description"] = "Get 10 or More Bonus Balls",
                        ["openStageIdList"] = "Hidden Stage EX",
                        ["responseTableInfo"] =
                            "10020084|15|Get 10 or More Bonus Balls|10|0|0",
                    });
                }

                for (int star = 1; star <= 3; star++)
                {
                    long sourceConditionId = 10020210 + star;
                    long targetConditionId = 10020220 + star;
                    if (conditions.Any(row =>
                            row.Value<long>("conditionId") == targetConditionId))
                        continue;

                    var source = conditions.FirstOrDefault(row =>
                        row.Value<long>("conditionId") == sourceConditionId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (source == null)
                        continue;

                    var clone = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
                    clone["conditionId"] = targetConditionId;
                    string response = clone.Value<string>("responseTableInfo") ?? "";
                    int separator = response.IndexOf('|');
                    clone["responseTableInfo"] = separator >= 0
                        ? targetConditionId + response[separator..]
                        : targetConditionId.ToString();
                    conditions.Add(clone);
                }
            }

            root["version"] = 63;
            GamedataCache[conditionTableName] = SerializeMasterObject(root);
        }
    }

    /// <summary>
    /// Adds a second, independent hidden stage to Uptown Springdale. Stage 13
    /// unlocks it after four Fever Times. Rubinyan S uses the same fixed 2%
    /// befriending rule as Emanyan S, while stage_data intentionally contains
    /// no repeat item or coin drops.
    /// </summary>
    private void PatchUptownSpringdaleRubinyanStage()
    {
        const string stageTableName = "ywp_mst_stage";
        if (GamedataCache.TryGetValue(stageTableName, out string? rawStageTable))
        {
            var root = ParseMasterObject(rawStageTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray stages &&
                !stages.Any(row => row.Value<long>("stageId") == 1001017))
            {
                var originalHiddenStage = stages
                    .FirstOrDefault(row => row.Value<long>("stageId") == 1001016)
                    as Newtonsoft.Json.Linq.JObject;

                if (originalHiddenStage != null)
                {
                    var rubinyanStage = (Newtonsoft.Json.Linq.JObject)
                        originalHiddenStage.DeepClone();
                    rubinyanStage["stageId"] = 1001017;
                    rubinyanStage["stageNo"] = 2;
                    rubinyanStage["stageName"] = "Hidden Stage EX";
                    rubinyanStage["enemySetId"] = 10010170;
                    rubinyanStage["bossFlg"] = 0;
                    rubinyanStage["recommendLevel"] = 50;
                    // Only Charming (4) and Shady (6) Yo-kai are allowed.
                    // The two tribes can be freely mixed in the same deck.
                    rubinyanStage["deckForbidFlags"] = "11101011111";
                    rubinyanStage["starGetConditionId1"] = 10010171;
                    rubinyanStage["starGetConditionId2"] = 10010172;
                    rubinyanStage["starGetConditionId3"] = 10010173;
                    stages.Add(rubinyanStage);
                }
            }

            root["version"] = 52;
            GamedataCache[stageTableName] = SerializeMasterObject(root);
        }

        const string enemySetTableName = "ywp_mst_youkai_enemy_set";
        if (GamedataCache.TryGetValue(enemySetTableName, out string? rawEnemySetTable))
        {
            var enemySetTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemySetTable);
            if (enemySetTable != null &&
                enemySetTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("10010170|", StringComparison.Ordinal)))
                    rows.Add("10010170|100101701|0|0");

                enemySetTable["tableData"] = string.Join('*', rows);
                enemySetTable["version"] = "45";
                GamedataCache[enemySetTableName] = JsonConvert.SerializeObject(enemySetTable);
            }
        }

        const string enemyTableName = "ywp_mst_youkai_enemy_param";
        if (GamedataCache.TryGetValue(enemyTableName, out string? rawEnemyTable))
        {
            var enemyTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawEnemyTable);
            if (enemyTable != null && enemyTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                if (!rows.Any(row => row.StartsWith("100101701|", StringComparison.Ordinal)))
                {
                    // enemyId | youkaiId | HP | attack | action turn | ...
                    rows.Add("100101701|2156930|45000|400|7|0|0|3333|0|0");
                }

                enemyTable["tableData"] = string.Join('*', rows);
                enemyTable["version"] = "54";
                GamedataCache[enemyTableName] = JsonConvert.SerializeObject(enemyTable);
            }
        }

        const string conditionTableName = "ywp_mst_stage_condition";
        if (GamedataCache.TryGetValue(conditionTableName, out string? rawConditionTable))
        {
            var root = ParseMasterObject(rawConditionTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray conditions)
            {
                if (!conditions.Any(row => row.Value<long>("conditionId") == 10010134))
                {
                    conditions.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["conditionId"] = 10010134,
                        ["conditionType"] = 16,
                        ["conditionVal1"] = 4,
                        ["conditionVal2"] = 0,
                        ["conditionVal3"] = 0,
                        ["description"] = "Enter Fever Time 4 Times or More",
                        ["openStageIdList"] = "Hidden Stage EX",
                        ["responseTableInfo"] =
                            "10010134|16|Enter Fever Time 4 Times or More|4|0|0",
                    });
                }

                for (int star = 1; star <= 3; star++)
                {
                    long sourceConditionId = 10010160 + star;
                    long targetConditionId = 10010170 + star;
                    if (conditions.Any(row =>
                            row.Value<long>("conditionId") == targetConditionId))
                        continue;

                    var source = conditions.FirstOrDefault(row =>
                        row.Value<long>("conditionId") == sourceConditionId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (source == null)
                        continue;

                    var clone = (Newtonsoft.Json.Linq.JObject)source.DeepClone();
                    clone["conditionId"] = targetConditionId;
                    string response = clone.Value<string>("responseTableInfo") ?? "";
                    int separator = response.IndexOf('|');
                    clone["responseTableInfo"] = separator >= 0
                        ? targetConditionId + response[separator..]
                        : targetConditionId.ToString();
                    conditions.Add(clone);
                }
            }

            root["version"] = 64;
            GamedataCache[conditionTableName] = SerializeMasterObject(root);
        }
    }

    /// <summary>
    /// Restores Rubinyan S as a stable normal enemy. The client crashes when a
    /// normal Rubinyan model is forced through Massiface's boss-only runtime.
    /// Version bumps also purge the previous experimental rows from caches.
    /// </summary>
    private void PatchRubinyanStableNormalBattle()
    {
        const string youkaiTableName = "ywp_mst_youkai";
        if (GamedataCache.TryGetValue(youkaiTableName, out string? rawYoukaiTable))
        {
            var youkaiTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawYoukaiTable);
            if (youkaiTable != null &&
                youkaiTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                rows.RemoveAll(row =>
                    row.StartsWith("2156931|", StringComparison.Ordinal));

                youkaiTable["tableData"] = string.Join('*', rows);
                youkaiTable["version"] = Math.Max(72, int.Parse(youkaiTable["version"])).ToString();
                GamedataCache[youkaiTableName] = JsonConvert.SerializeObject(youkaiTable);
            }
        }

        const string enemyGimmickTableName = "ywp_mst_youkai_enemy_gimmick";
        if (GamedataCache.TryGetValue(enemyGimmickTableName, out string? rawEnemyGimmicks))
        {
            var root = ParseMasterObject(rawEnemyGimmicks);
            if (root["data"] is Newtonsoft.Json.Linq.JArray enemyGimmicks)
            {
                foreach (var existing in enemyGimmicks
                             .Where(row =>
                                 row.Value<long>("youkaiId") is 2156930 or 2156931)
                             .ToList())
                {
                    existing.Remove();
                }
            }

            root["version"] = 12;
            GamedataCache[enemyGimmickTableName] = SerializeMasterObject(root);
        }

        const string bossTableName = "ywp_mst_youkai_boss";
        if (GamedataCache.TryGetValue(bossTableName, out string? rawBossTable))
        {
            var bossTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawBossTable);
            if (bossTable != null && bossTable.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                rows.RemoveAll(row =>
                    row.Split('|') is { Length: >= 10 } fields &&
                    fields[^2] == "100101701");

                bossTable["tableData"] = string.Join('*', rows);
                bossTable["version"] = "20";
                GamedataCache[bossTableName] = JsonConvert.SerializeObject(bossTable);
            }
        }

        const string bossGimmickTableName = "ywp_mst_youkai_boss_gimmick";
        if (GamedataCache.TryGetValue(bossGimmickTableName, out string? rawBossGimmicks))
        {
            var bossGimmicks = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawBossGimmicks);
            if (bossGimmicks != null &&
                bossGimmicks.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                rows.RemoveAll(row =>
                    row.Split('|') is { Length: >= 13 } fields &&
                    fields[^2] == "100101701");

                bossGimmicks["tableData"] = string.Join('*', rows);
                bossGimmicks["version"] = "17";
                GamedataCache[bossGimmickTableName] =
                    JsonConvert.SerializeObject(bossGimmicks);
            }
        }
    }

    /// <summary>
    /// Forces clients that already cached the original Mt. Wildwood route to
    /// download the patched route containing node-dummy_secret_002.
    /// </summary>
    private void PatchMtWildwoodRouteResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !string.Equals(fields[1], "map_n_002.ez", StringComparison.Ordinal))
            {
                continue;
            }

            fields[3] = "2026080603";
            rows[index] = string.Join('|', fields);
            break;
        }

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "80";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Forces clients to download the Uptown Springdale route containing the
    /// new node-dummy_secret_002 anchor and its path from Stage 13.
    /// </summary>
    private void PatchUptownSpringdaleRouteResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !string.Equals(fields[1], "map_n_001.ez", StringComparison.Ordinal))
            {
                continue;
            }

            fields[3] = "2026080606";
            rows[index] = string.Join('|', fields);
            break;
        }

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "85";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Forces clients to download the Downtown Springdale route containing the
    /// new node-dummy_secret_003 anchor and its path from displayed Stage 76.
    /// </summary>
    private void PatchDowntownSpringdaleRouteResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !string.Equals(fields[1], "map_n_004.ez", StringComparison.Ordinal))
            {
                continue;
            }

            fields[3] = "2026080609";
            rows[index] = string.Join('|', fields);
            break;
        }

        resourceTable["tableData"] = string.Join('*', rows);
        // Keep this version monotonic so clients discard superseded custom
        // map and master caches while retaining the current Downtown route.
        resourceTable["version"] = "94";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Forces clients to download the Blossom Heights route containing the
    /// third hidden-stage anchor connected to displayed Stage 44.
    /// </summary>
    private void PatchBlossomHeightsRouteResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        var publishedResources = new Dictionary<string, string>
        {
            ["map_n_003.ez"] = "2026090418",
            ["map_icon_next02.png"] = "2026090418",
            ["map_icon_next03.png"] = "2026090418",
            ["map_ef_stage_next03.dat"] = "2026090418",
        };
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !publishedResources.TryGetValue(fields[1], out string? version))
            {
                continue;
            }

            // Publish the route and fresh copies of the untouched native
            // airplane resources so clients evict cached hatch overrides.
            fields[3] = version;
            rows[index] = string.Join('|', fields);
        }

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "164";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Forces clients that cached the restored Japanese label for native menu
    /// application 11 to download the server-side "Yo-kai Circles" label.
    /// </summary>
    private void PatchYoKaiCirclesLocalizationResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !string.Equals(
                    fields[1],
                    "LocalizableDownload.strings",
                    StringComparison.Ordinal))
            {
                continue;
            }

            fields[3] = "2026081702";
            rows[index] = string.Join('|', fields);
            break;
        }

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "103";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Forces clients that cached the former native application 11 artwork to
    /// download the dedicated Yo-kai Circles menu icon.
    /// </summary>
    private void PatchYoKaiCirclesIconResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        string[] rows = rawRows.Split('*');
        for (int index = 0; index < rows.Length; index++)
        {
            string[] fields = rows[index].Split('|');
            if (fields.Length < 6 ||
                !string.Equals(
                    fields[1],
                    "ypad_btn_ypad01_n17.png",
                    StringComparison.Ordinal))
            {
                continue;
            }

            fields[3] = "2026082002";
            rows[index] = string.Join('|', fields);
            break;
        }

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "105";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Uses the dedicated Gemnyan S battle theme only in the four Gemnyan S
    /// hidden stages. Every normal, boss and other hidden stage keeps its
    /// original music.
    /// </summary>
    private void PatchGemnyanSecretStageMusic()
    {
        const string tableName = "ywp_mst_stage";
        const string gemnyanBgm = "ywp_bgm_puzzle_gemnyan_s.m4a";
        long[] gemnyanSecretStageIds =
        {
            1001017, // Rubinyan S
            1002022, // Emenyan S
            1003028, // Topanyan S
            1004028, // Sapphinyan S
        };

        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var root = ParseMasterObject(rawTable);
        if (root["data"] is not Newtonsoft.Json.Linq.JArray stages)
            return;

        var stageIds = gemnyanSecretStageIds.ToHashSet();
        foreach (Newtonsoft.Json.Linq.JObject stage in stages.OfType<Newtonsoft.Json.Linq.JObject>())
        {
            if (stageIds.Contains(stage.Value<long>("stageId")))
                stage["bgmFileName"] = gemnyanBgm;
        }

        root["version"] = 62;
        GamedataCache[tableName] = SerializeMasterObject(root);
    }

    /// <summary>
    /// Advertises the encrypted Gemnyan S theme to the client Data Download.
    /// The stage master references the matching .m4a playback name while the
    /// downloadable encrypted asset uses the game's customary .m4 suffix.
    /// </summary>
    private void PatchGemnyanSecretBgmResourceVersion()
    {
        const string tableName = "ywp_mst_version_resource";
        const string resourceId = "17611";
        const string fileName = "ywp_bgm_puzzle_gemnyan_s.m4";
        const string resourceVersion = "2026082101";

        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawTable);
        if (resourceTable == null ||
            !resourceTable.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        var rows = rawRows.Split('*').ToList();
        int existingIndex = rows.FindIndex(row =>
        {
            string[] fields = row.Split('|');
            return fields.Length >= 2 &&
                   string.Equals(fields[1], fileName, StringComparison.Ordinal);
        });

        string resourceRow =
            $"{resourceId}|{fileName}|sound/|{resourceVersion}|1|4.0.6";
        if (existingIndex >= 0)
            rows[existingIndex] = resourceRow;
        else
            rows.Add(resourceRow);

        resourceTable["tableData"] = string.Join('*', rows);
        resourceTable["version"] = "106";
        GamedataCache[tableName] = JsonConvert.SerializeObject(resourceTable);
    }

    /// <summary>
    /// Publishes the private developer profile icons to the client masters and
    /// Data Download. Ownership is deliberately not granted here: only saves
    /// whose ywp_user_player_icon table explicitly contains the matching ID
    /// can select one of them.
    /// </summary>
    private void PatchDeveloperProfileIcons()
    {
        const string iconTableName = "ywp_mst_player_icon";
        const string resourceTableName = "ywp_mst_version_resource";
        // Keep private icons inside the profile icon range understood by the
        // original client (1..160). IDs 6, 8, 12, 13, 14, 80, 103..112, 122, 128..129, 154 and 156 are deliberately
        // repurposed because no active default, mission, stage, login-stamp or
        // present source grants them. Appended IDs such as 161 are ignored by
        // the original icon picker.
        var privateIcons = new[]
        {
            (Id: "3", Name: "Artist", File: "friend_icon003.png",
                ResourceId: "17617", ResourceVersion: "2026083101", PackageVersion: "4.0.6"),
            (Id: "4", Name: "Dragon", File: "friend_icon004.png",
                ResourceId: "17612", ResourceVersion: "2026082501", PackageVersion: "4.0.6"),
            (Id: "6", Name: "Miles", File: "friend_icon006.png",
                ResourceId: "559", ResourceVersion: "2026083101", PackageVersion: "4.0.6"),
            (Id: "8", Name: "Shadow", File: "friend_icon008.png",
                ResourceId: "561", ResourceVersion: "2026083102", PackageVersion: "4.0.6"),
            (Id: "12", Name: "Rimuru", File: "friend_icon012.png",
                ResourceId: "565", ResourceVersion: "2026083102", PackageVersion: "4.0.6"),
            (Id: "13", Name: "God of Hell", File: "friend_icon013.png",
                ResourceId: "566", ResourceVersion: "2026083103", PackageVersion: "4.0.6"),
            (Id: "14", Name: "Barcola", File: "friend_icon014.png",
                ResourceId: "567", ResourceVersion: "2026083104", PackageVersion: "4.0.6"),
            (Id: "80", Name: "Lova", File: "friend_icon080.png",
                ResourceId: "633", ResourceVersion: "2026090101", PackageVersion: "4.0.6"),
            (Id: "103", Name: "Togedemaru", File: "friend_icon103.png",
                ResourceId: "3958", ResourceVersion: "2026090102", PackageVersion: "4.0.6"),
            (Id: "104", Name: "petite démone", File: "friend_icon104.png",
                ResourceId: "3959", ResourceVersion: "2026090301", PackageVersion: "4.0.6"),
            (Id: "105", Name: "Demon lord", File: "friend_icon105.png",
                ResourceId: "3960", ResourceVersion: "2026090302", PackageVersion: "4.0.4"),
            (Id: "106", Name: "BDG", File: "friend_icon106.png",
                ResourceId: "3961", ResourceVersion: "2026090303", PackageVersion: "4.0.4"),
            (Id: "107", Name: "Private 107", File: "friend_icon107.png",
                ResourceId: "7143", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "108", Name: "Private 108", File: "friend_icon108.png",
                ResourceId: "7144", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "109", Name: "Private 109", File: "friend_icon109.png",
                ResourceId: "7145", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "110", Name: "Private 110", File: "friend_icon110.png",
                ResourceId: "7146", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "111", Name: "Private 111", File: "friend_icon111.png",
                ResourceId: "7147", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "112", Name: "Private 112", File: "friend_icon112.png",
                ResourceId: "3967", ResourceVersion: "2026090304", PackageVersion: "4.0.4"),
            (Id: "122", Name: "Bucket Hat Cat", File: "friend_icon122.png",
                ResourceId: "4158", ResourceVersion: "2026090601", PackageVersion: "4.0.4"),
            (Id: "128", Name: "proud Serbian", File: "friend_icon128.png",
                ResourceId: "4164", ResourceVersion: "2026090701", PackageVersion: "4.0.4"),
            (Id: "129", Name: "El gato", File: "friend_icon129.png",
                ResourceId: "4165", ResourceVersion: "2026090801", PackageVersion: "4.0.4"),
            (Id: "154", Name: "Gestionnaire", File: "friend_icon154.png",
                ResourceId: "5190", ResourceVersion: "2026100901", PackageVersion: "4.0.7"),
            (Id: "156", Name: "Rabin", File: "friend_icon156.png",
                ResourceId: "5192", ResourceVersion: "2026101114", PackageVersion: "4.0.7"),
        };

        if (GamedataCache.TryGetValue(iconTableName, out string? rawIconTable))
        {
            var iconTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawIconTable);
            if (iconTable != null &&
                iconTable.TryGetValue("tableData", out string? rawIconRows))
            {
                var rows = rawIconRows.Split('*').ToList();
                foreach (var icon in privateIcons)
                {
                    int existingIndex = rows.FindIndex(row =>
                    {
                        string[] fields = row.Split('|');
                        return fields.Length >= 1 && fields[0] == icon.Id;
                    });

                    string iconRow =
                        $"{icon.Id}|{icon.Name}|{icon.File}|0|{icon.Id}";
                    if (existingIndex >= 0)
                        rows[existingIndex] = iconRow;
                    else
                        rows.Add(iconRow);
                }

                iconTable["tableData"] = string.Join('*', rows);
                iconTable["version"] = "25";
                GamedataCache[iconTableName] = JsonConvert.SerializeObject(iconTable);
            }
        }

        if (GamedataCache.TryGetValue(resourceTableName, out string? rawResourceTable))
        {
            var resourceTable = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawResourceTable);
            if (resourceTable != null &&
                resourceTable.TryGetValue("tableData", out string? rawResourceRows))
            {
                var rows = rawResourceRows.Split('*').ToList();
                foreach (var icon in privateIcons)
                {
                    int existingIndex = rows.FindIndex(row =>
                    {
                        string[] fields = row.Split('|');
                        return fields.Length >= 2 &&
                               (fields[0] == icon.ResourceId ||
                                string.Equals(
                                    fields[1],
                                    icon.File,
                                    StringComparison.Ordinal));
                    });

                    string resourceRow =
                        $"{icon.ResourceId}|{icon.File}|image/friend/|" +
                        $"{icon.ResourceVersion}|1|{icon.PackageVersion}";
                    if (existingIndex >= 0)
                        rows[existingIndex] = resourceRow;
                    else
                        rows.Add(resourceRow);
                }

                resourceTable["tableData"] = string.Join('*', rows);
                resourceTable["version"] = "121";
                GamedataCache[resourceTableName] = JsonConvert.SerializeObject(resourceTable);
            }
        }
    }

    /// <summary>
    /// Publishes the private developer profile titles. They are deliberately
    /// absent from every default save and reward: ownership is granted only
    /// through their dedicated developer SQL scripts.
    /// </summary>
    private void PatchDeveloperOnlyProfileTitles()
    {
        const string tableName = "ywp_mst_player_title";

        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
        {
            return;
        }

        var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawTable);
        if (table == null ||
            !table.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        var rows = rawRows.Split('*').ToList();
        var privateTitles = new[]
        {
            (Id: "46", Name: "Artist"),
            (Id: "47", Name: "L'éminence"),
            (Id: "48", Name: "God of hell"),
            (Id: "49", Name: "Lova"),
            (Id: "50", Name: "Togedemaru"),
            (Id: "51", Name: "L'Ange d'Argent"),
            (Id: "52", Name: "Bogoss"),
            (Id: "53", Name: "petite démone"),
            (Id: "54", Name: "Demon lord"),
            (Id: "58", Name: "BDG"),
            (Id: "59", Name: "proud Serbian"),
            (Id: "60", Name: "El gato"),
            (Id: "61", Name: "Gestionnaire"),
            (Id: "62", Name: "Rabin"),
        };

        foreach (var title in privateTitles)
        {
            rows.RemoveAll(row =>
                row.Split('|') is { Length: >= 1 } fields && fields[0] == title.Id);
            rows.Add($"{title.Id}|{title.Name}|0|{title.Id}");
        }

        table["tableData"] = string.Join('*', rows);
        table["version"] = "25";
        GamedataCache[tableName] = JsonConvert.SerializeObject(table);
    }

    /// <summary>
    /// Publishes the eight normal Old Mansion stages and Monkeynyan's hidden
    /// branch. All enemy compositions, star objectives and first-clear
    /// rewards are defined here so the client and server use the same data.
    /// </summary>
    private void PatchOldMansionExteriorMap()
    {
        const long blossomMapId = 1003;
        const long downtownMapId = 1004;
        const long yoppleMapId = 1015;
        const long mansionMapId = 1017;
        const long monkeynyanStageId = 1017009;
        const long monkeynyanEnemySetId = 10170090;
        const long monkeynyanEnemyParameterId = 101700901;
        const long monkeynyanYoukaiId = 2453000;
        const string mansionResourceVersion = "2052160301";
        const string mansionSceneryResourceVersion = "2026111101";
        const string mansionBattleMusicResourceVersion = "2026090430";
        const string normalBattleBgm =
            "ywp_bgm_puzzle_old_mansion_normal.m4a";
        const string bossBattleBgm =
            "ywp_bgm_puzzle_old_mansion_boss.m4a";
        const string secretBattleBgm =
            "ywp_bgm_puzzle_old_mansion_secret.m4a";

        var stageSpecs = new[]
        {
            (No: 1, Name: "30-1", Score: 85001,
                Type2: 10, Value2: 11, Text2: "Link 11 or More Wib Wobs",
                FinishId: 2149000L, FinishName: "Cadin",
                RewardId: 20501L, RewardType: 1),
            (No: 2, Name: "30-2", Score: 87001,
                Type2: 3, Value2: 100, Text2: "Finish Within 100 Seconds",
                FinishId: 2105000L, FinishName: "Mochismo",
                RewardId: 11302L, RewardType: 1),
            (No: 3, Name: "30-3", Score: 89001,
                Type2: 8, Value2: 0, Text2: "Finish With a Soultimate Move",
                FinishId: 2151000L, FinishName: "Buhu",
                RewardId: 20502L, RewardType: 1),
            (No: 4, Name: "30-4", Score: 91001,
                Type2: 15, Value2: 3, Text2: "Get 3 or More Bonus Balls",
                FinishId: 2172000L, FinishName: "Enerfly",
                RewardId: 0L, RewardType: 4),
            (No: 5, Name: "30-5", Score: 93001,
                Type2: 14, Value2: 7, Text2: "Get a Combo of 7 or More",
                FinishId: 2118000L, FinishName: "Snotsolong",
                RewardId: 10203L, RewardType: 1),
            (No: 6, Name: "30-6", Score: 95001,
                Type2: 16, Value2: 2, Text2: "Enter Fever Time 2 Times or More",
                FinishId: 2113010L, FinishName: "Quaken",
                RewardId: 11203L, RewardType: 1),
            (No: 7, Name: "30-7", Score: 97001,
                Type2: 14, Value2: 8, Text2: "Get a Combo of 8 or More",
                FinishId: 2101000L, FinishName: "Pandle",
                RewardId: 25019L, RewardType: 1),
            (No: 8, Name: "30-8", Score: 99001,
                Type2: 10, Value2: 12, Text2: "Link 12 or More Wib Wobs",
                FinishId: 2106000L, FinishName: "Cutta-nah",
                RewardId: 20703L, RewardType: 1),
        };

        var enemySpecs = new Dictionary<int,
            (long YoukaiId, int Hp, int Attack, int AttackSeconds)[]>
        {
            [1] =
            [
                (2140000, 2296, 102, 5),
                (2140000, 1708, 82, 7),
            ],
            [2] =
            [
                (2118000, 1711, 89, 5),
                (2105010, 2029, 107, 8),
                (2219000, 1580, 99, 6),
            ],
            [3] =
            [
                (2149000, 1570, 94, 7),
                (2149000, 2362, 156, 6),
                (2149000, 1787, 82, 5),
            ],
            [4] =
            [
                (2106000, 2088, 141, 6),
                (2172000, 1958, 97, 5),
            ],
            [5] =
            [
                (2118010, 2310, 118, 6),
                (2118000, 3349, 201, 8),
            ],
            [6] =
            [
                (2238000, 2242, 60, 5),
                (2238000, 4692, 220, 8),
            ],
            [7] =
            [
                (2106000, 2167, 135, 7),
                (2182000, 2173, 82, 6),
                (2106000, 1632, 75, 5),
            ],
            [8] =
            [
                (2107000, 6474, 241, 7),
            ],
        };

        if (GamedataCache.TryGetValue("ywp_mst_map", out string? rawMapTable))
        {
            var root = ParseMasterObject(rawMapTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray maps)
            {
                var yopple = maps.FirstOrDefault(row =>
                    row.Value<long>("mapId") == yoppleMapId)
                    as Newtonsoft.Json.Linq.JObject;
                if (yopple != null)
                {
                    var blossom = maps.FirstOrDefault(row =>
                        row.Value<long>("mapId") == blossomMapId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (blossom != null)
                    {
                        // Keep the native Next sign beside the boss and its
                        // normal Downtown destination. Old Mansion uses a
                        // separate extra-map ladder branch that becomes
                        // available only after Secret Stage 6 (Grumples).
                        blossom["nextMapId"] = downtownMapId;
                        blossom["extraMapId"] =
                            Puniemu.Src.Server.GameServer.Logic
                                .OldMansionAccess.IsEnabled
                                ? mansionMapId
                                : 0;
                    }

                    var mansion = maps.FirstOrDefault(row =>
                        row.Value<long>("mapId") == mansionMapId)
                        as Newtonsoft.Json.Linq.JObject;
                    if (mansion == null)
                    {
                        mansion = (Newtonsoft.Json.Linq.JObject)yopple.DeepClone();
                        maps.Add(mansion);
                    }

                    mansion["attributeBitNum"] = 0;
                    mansion["backGroundName"] = "map_m_061.ez";
                    mansion["bgmName"] = "ywp_bgm_map_010.m4a";
                    mansion["description"] =
                        "A forgotten manor beyond a bamboo-lined path.";
                    mansion["extraMapId"] = 0;
                    mansion["mapId"] = mansionMapId;
                    mansion["mapName"] = "Old Mansion";
                    // Old Mansion is displayed as a secondary-map chapter.
                    // The client uses mapSubType + reverseMapViewInfo to draw
                    // compound stage numbers ("30-1", "30-2", ...). Merely
                    // changing stageName leaves the native global 61/62/... UI.
                    mansion["mapSubType"] = 2;
                    mansion["miniBackGroundName"] = "map_image_n017.png";
                    mansion["needFriendPoint"] = 0;
                    mansion["needYmoney"] = 0;
                    mansion["needYoukaiId"] = 0;
                    mansion["needYoukaiLevel"] = 0;
                    mansion["nextMapId"] = 0;
                    mansion["reverseMapViewInfo"] = "30";
                    mansion["routeName"] = "map_n_017.ez";
                    mansion["screenEffectType"] = 0;
                    mansion["sort"] = 17;
                    mansion["tagName"] = "map_text_n017.png";
                    mansion["textUnlock"] = "";
                }
            }

            root["version"] = 62;
            GamedataCache["ywp_mst_map"] = SerializeMasterObject(root);
        }

        if (GamedataCache.TryGetValue(
                "ywp_mst_stage",
                out string? rawStageTable))
        {
            var root = ParseMasterObject(rawStageTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray stages)
            {
                foreach (var obsoleteStage in stages
                             .Where(row => row.Value<long>("mapId") == mansionMapId)
                             .ToList())
                {
                    obsoleteStage.Remove();
                }

                var source = stages.FirstOrDefault(row =>
                    row.Value<long>("stageId") == 1003001)
                    as Newtonsoft.Json.Linq.JObject;
                if (source != null)
                {
                    foreach (var spec in stageSpecs)
                    {
                        long stageId = mansionMapId * 1000 + spec.No;
                        var stage =
                            (Newtonsoft.Json.Linq.JObject)source.DeepClone();
                        stage["bossFlg"] = spec.No == 8 ? 1 : 0;
                        stage["bgmFileName"] = spec.No == 8
                            ? bossBattleBgm
                            : normalBattleBgm;
                        stage["enemySetId"] = stageId * 10;
                        stage["firstStageFlg"] = spec.No == 1 ? 1 : 0;
                        stage["hideStageRelationCode"] = spec.No == 7
                            ? $"H{stageId}"
                            : "";
                        stage["mapId"] = mansionMapId;
                        stage["nextStageRelationCode"] = spec.No < 8
                            ? $"N{stageId}"
                            : "";
                        stage["recommendLevel"] = 30;
                        stage["stageId"] = stageId;
                        stage["stageName"] = spec.Name;
                        stage["stageNo"] = spec.No;
                        stage["stageType"] = 1;
                        stage["starGetConditionId1"] = stageId * 10 + 1;
                        stage["starGetConditionId2"] = stageId * 10 + 2;
                        stage["starGetConditionId3"] = stageId * 10 + 3;
                        stage["useActionId"] = 0;
                        stage["useActionPoint"] = 1;
                        stage["useActionType"] = 0;
                        stages.Add(stage);
                    }

                    var hiddenSource = stages.FirstOrDefault(row =>
                        row.Value<long>("stageId") == 1003026)
                        as Newtonsoft.Json.Linq.JObject;
                    var monkeynyanStage = (Newtonsoft.Json.Linq.JObject)
                        (hiddenSource ?? source).DeepClone();
                    monkeynyanStage["bossFlg"] = 0;
                    monkeynyanStage["bgmFileName"] = secretBattleBgm;
                    monkeynyanStage["enemySetId"] = monkeynyanEnemySetId;
                    monkeynyanStage["firstStageFlg"] = 0;
                    monkeynyanStage["hideStageRelationCode"] = "";
                    monkeynyanStage["mapId"] = mansionMapId;
                    monkeynyanStage["nextStageRelationCode"] = "";
                    monkeynyanStage["recommendLevel"] = 30;
                    monkeynyanStage["stageId"] = monkeynyanStageId;
                    monkeynyanStage["stageName"] =
                        "Secret Stage - Monkeynyan";
                    monkeynyanStage["stageNo"] = 1;
                    monkeynyanStage["stageType"] = 2;
                    monkeynyanStage["starGetConditionId1"] =
                        monkeynyanStageId * 10 + 1;
                    monkeynyanStage["starGetConditionId2"] =
                        monkeynyanStageId * 10 + 2;
                    monkeynyanStage["starGetConditionId3"] =
                        monkeynyanStageId * 10 + 3;
                    monkeynyanStage["useActionId"] = 0;
                    monkeynyanStage["useActionPoint"] = 1;
                    monkeynyanStage["useActionType"] = 0;
                    stages.Add(monkeynyanStage);
                }
            }

            root["version"] = 68;
            GamedataCache["ywp_mst_stage"] = SerializeMasterObject(root);
        }

        if (GamedataCache.TryGetValue(
                "ywp_mst_youkai_enemy_set",
                out string? rawEnemySetTable))
        {
            var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemySetTable);
            if (table != null && table.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*')
                    .Where(value =>
                    {
                        string idText = value.Split('|')[0];
                        return !long.TryParse(idText, out long setId) ||
                               setId / 10 / 1000 != mansionMapId;
                    })
                    .ToList();
                foreach (var spec in stageSpecs)
                {
                    long stageId = mansionMapId * 1000 + spec.No;
                    long setId = stageId * 10;
                    var parameterIds = enemySpecs[spec.No]
                        .Select((_, index) => stageId * 100 + index + 1)
                        .ToArray();
                    // The native client expects exactly three enemy parameter
                    // slots in every set row. Short rows (such as the two-
                    // Noway first stage) are rejected by the map preview and
                    // leave the source map's orange spirit visible instead.
                    // Zero-pad unused slots while stage_data keeps the real
                    // battle composition and enemy count.
                    var paddedParameterIds = parameterIds
                        .Concat(Enumerable.Repeat(0L, 3))
                        .Take(3);
                    rows.Add(
                        $"{setId}|" + string.Join('|', paddedParameterIds));
                }

                rows.Add($"{monkeynyanEnemySetId}|" +
                         $"{monkeynyanEnemyParameterId}|0|0");

                table["tableData"] = string.Join('*', rows);
                table["version"] = "56";
                GamedataCache["ywp_mst_youkai_enemy_set"] =
                    JsonConvert.SerializeObject(table);
            }
        }

        if (GamedataCache.TryGetValue(
                "ywp_mst_youkai_enemy_param",
                out string? rawEnemyParameterTable))
        {
            var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawEnemyParameterTable);
            if (table != null && table.TryGetValue("tableData", out string? rawRows))
            {
                var sourceRows = rawRows.Split('*')
                    .Select(value => value.Split('|'))
                    .ToList();
                var rows = sourceRows
                    .Where(fields =>
                        fields.Length == 0 ||
                        !long.TryParse(fields[0], out long parameterId) ||
                        parameterId / 100 / 1000 != mansionMapId)
                    .Select(fields => string.Join('|', fields))
                    .ToList();

                foreach (var spec in stageSpecs)
                {
                    long stageId = mansionMapId * 1000 + spec.No;
                    var enemies = enemySpecs[spec.No];
                    for (int index = 0; index < enemies.Length; index++)
                    {
                        var enemy = enemies[index];
                        long parameterId = stageId * 100 + index + 1;
                        string[] fields = sourceRows.FirstOrDefault(value =>
                                value.Length >= 10 &&
                                value[1] == enemy.YoukaiId.ToString())
                            ?.ToArray() ??
                            [
                                parameterId.ToString(),
                                enemy.YoukaiId.ToString(),
                                "1", "1", "1", "0", "0", "5000", "0", "0",
                            ];
                        fields[0] = parameterId.ToString();
                        fields[1] = enemy.YoukaiId.ToString();
                        fields[2] = enemy.Hp.ToString();
                        fields[3] = enemy.Attack.ToString();
                        // The client reads the visible attack countdown from
                        // YoukaiActionTurn (field 4). Field 7 is unrelated;
                        // writing milliseconds there left the inherited
                        // 1-2 second action turns unchanged.
                        fields[4] = enemy.AttackSeconds.ToString();
                        rows.Add(string.Join('|', fields));
                    }
                }

                string[] monkeynyanFields = sourceRows.FirstOrDefault(value =>
                        value.Length >= 10 &&
                        value[1] == monkeynyanYoukaiId.ToString())
                    ?.ToArray() ??
                    [
                        monkeynyanEnemyParameterId.ToString(),
                        monkeynyanYoukaiId.ToString(),
                        "1", "1", "1", "0", "0", "5000", "0", "0",
                    ];
                monkeynyanFields[0] = monkeynyanEnemyParameterId.ToString();
                monkeynyanFields[1] = monkeynyanYoukaiId.ToString();
                monkeynyanFields[2] = "8402";
                monkeynyanFields[3] = "395";
                monkeynyanFields[4] = "8";
                rows.Add(string.Join('|', monkeynyanFields));

                table["tableData"] = string.Join('*', rows);
                table["version"] = "69";
                GamedataCache["ywp_mst_youkai_enemy_param"] =
                    JsonConvert.SerializeObject(table);
            }
        }

        if (GamedataCache.TryGetValue(
                "ywp_mst_stage_condition",
                out string? rawConditionTable))
        {
            var root = ParseMasterObject(rawConditionTable);
            if (root["data"] is Newtonsoft.Json.Linq.JArray conditions)
            {
                foreach (var obsoleteCondition in conditions
                             .Where(row =>
                             {
                                 long conditionId =
                                     row.Value<long>("conditionId");
                                 return conditionId / 10 / 1000 == mansionMapId;
                             })
                             .ToList())
                {
                    obsoleteCondition.Remove();
                }

                void AddCondition(
                    long conditionId,
                    int conditionType,
                    int value,
                    string description,
                    string openStageIdList = "")
                {
                    conditions.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["conditionId"] = conditionId,
                        ["conditionType"] = conditionType,
                        ["conditionVal1"] = value,
                        ["conditionVal2"] = 0,
                        ["conditionVal3"] = 0,
                        ["description"] = description,
                        ["openStageIdList"] = openStageIdList,
                        ["responseTableInfo"] =
                            $"{conditionId}|{conditionType}|{description}|{value}|0|0",
                    });
                }

                foreach (var spec in stageSpecs)
                {
                    long stageId = mansionMapId * 1000 + spec.No;
                    AddCondition(
                        stageId * 10 + 1,
                        1,
                        spec.Score,
                        $"Score {spec.Score} Points or More");
                    AddCondition(
                        stageId * 10 + 2,
                        spec.Type2,
                        spec.Value2,
                        spec.Text2);
                    AddCondition(
                        stageId * 10 + 3,
                        2,
                        checked((int)spec.FinishId),
                        $"Clear the Stage With {spec.FinishName}");
                }

                AddCondition(
                    OldMansionAccess.MonkeynyanUnlockStageId * 10 + 4,
                    11,
                    20,
                    "Get a Wib Wob to Size 20 or Bigger",
                    "Secret Stage - Monkeynyan");
                AddCondition(
                    monkeynyanStageId * 10 + 1,
                    1,
                    119001,
                    "Score 119001 Points or More");
                AddCondition(
                    monkeynyanStageId * 10 + 2,
                    4,
                    130,
                    "Pop 130 Wib Wobs or Less");
                AddCondition(
                    monkeynyanStageId * 10 + 3,
                    2,
                    2152000,
                    "Clear the Stage With Jibanyan");
            }

            root["version"] = 81;
            GamedataCache["ywp_mst_stage_condition"] =
                SerializeMasterObject(root);
        }

        if (GamedataCache.TryGetValue("stage_data", out string? rawStageData))
        {
            var stages = ParseMasterObject(rawStageData);
            foreach (var obsoleteStage in stages.Properties()
                         .Where(property =>
                             long.TryParse(property.Name, out long stageId) &&
                             stageId / 1000 == mansionMapId)
                         .ToList())
            {
                obsoleteStage.Remove();
            }

            foreach (var spec in stageSpecs)
            {
                long stageId = mansionMapId * 1000 + spec.No;
                var enemies = enemySpecs[spec.No]
                    .Select((_, index) =>
                        new Puniemu.Src.Server.GameServer.DataClasses
                            .EnemyStageEntry
                        {
                            EnemyId = stageId * 100 + index + 1,
                            DefaultBefriends = 0,
                        })
                    .ToList();
                stages[stageId.ToString()] =
                    Newtonsoft.Json.Linq.JObject.FromObject(
                    new Puniemu.Src.Server.GameServer.DataClasses.StageData
                    {
                        Enemy = enemies,
                        Menufunc = [],
                        FirstReward =
                        [
                            new Puniemu.Src.Server.GameServer.DataClasses
                                .FirstRewardEntry
                            {
                                ItemId = spec.RewardId,
                                ItemType = spec.RewardType,
                                ItemCount = 1,
                            },
                        ],
                        ItemDrops = [],
                        TutorialEdit = new()
                        {
                            TutorialReq = null,
                            TutorialResp = null,
                        },
                        AltUnlock = [-1],
                        LockedStage = [],
                    });
            }

            stages[monkeynyanStageId.ToString()] =
                Newtonsoft.Json.Linq.JObject.FromObject(
                new Puniemu.Src.Server.GameServer.DataClasses.StageData
                {
                    Enemy =
                    [
                        new Puniemu.Src.Server.GameServer.DataClasses
                            .EnemyStageEntry
                        {
                            EnemyId = monkeynyanEnemyParameterId,
                            DefaultBefriends = 0,
                        },
                    ],
                    Menufunc = [],
                    FirstReward =
                    [
                        new Puniemu.Src.Server.GameServer.DataClasses
                            .FirstRewardEntry
                        {
                            ItemId = 24004,
                            ItemType = 1,
                            ItemCount = 1,
                        },
                    ],
                    ItemDrops = [],
                    TutorialEdit = new()
                    {
                        TutorialReq = null,
                        TutorialResp = null,
                    },
                    AltUnlock = [-1],
                    LockedStage = [],
                });
            GamedataCache["stage_data"] = SerializeMasterObject(stages);
        }

        if (GamedataCache.TryGetValue(
                "ywp_mst_version_resource",
                out string? rawResourceTable))
        {
            var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                rawResourceTable);
            if (table != null && table.TryGetValue("tableData", out string? rawRows))
            {
                var rows = rawRows.Split('*').ToList();
                var resources = new[]
                {
                    (Id: "17613", File: "map_m_061.ez", Path: "map/",
                        Version: mansionSceneryResourceVersion, Package: "4.0.7"),
                    (Id: "17614", File: "map_n_017.ez", Path: "map/",
                        Version: mansionSceneryResourceVersion, Package: "4.0.7"),
                    (Id: "17615", File: "map_image_n017.png", Path: "image/map/",
                        Version: mansionSceneryResourceVersion, Package: "4.0.7"),
                    (Id: "17616", File: "map_text_n017.png", Path: "image/map/",
                        Version: mansionResourceVersion, Package: "4.0.6"),
                    (Id: "17618", File: "ywp_bgm_puzzle_old_mansion_normal.m4",
                        Path: "sound/", Version: mansionBattleMusicResourceVersion, Package: "4.0.6"),
                    (Id: "17619", File: "ywp_bgm_puzzle_old_mansion_boss.m4",
                        Path: "sound/", Version: mansionBattleMusicResourceVersion, Package: "4.0.6"),
                    (Id: "17620", File: "ywp_bgm_puzzle_old_mansion_secret.m4",
                        Path: "sound/", Version: mansionBattleMusicResourceVersion, Package: "4.0.6"),
                };

                foreach (var resource in resources)
                {
                    rows.RemoveAll(value =>
                        value.Split('|') is { Length: >= 2 } fields &&
                        (fields[0] == resource.Id || fields[1] == resource.File));
                    rows.Add(
                        $"{resource.Id}|{resource.File}|{resource.Path}|" +
                        $"{resource.Version}|1|{resource.Package}");
                }

                table["tableData"] = string.Join('*', rows);
                table["version"] = "172";
                GamedataCache["ywp_mst_version_resource"] =
                    JsonConvert.SerializeObject(table);
            }
        }
    }

    /// <summary>
    /// Replaces the temporary ninth Medallium release without changing earlier slots or saves.
    /// </summary>
    private void PatchMuseumLegendMedalliumPage()
    {
        const string tableName = "ywp_mst_youkai_legend_release";
        const string temporaryLegendId = "2231000"; // Lie-in / Roupilion.

        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawTable);
        if (table == null || !table.TryGetValue("tableData", out string? rawRows))
            return;

        const string morigamiRexId = "2935000";
        var rows = rawRows.Split('*', StringSplitOptions.RemoveEmptyEntries)
            .Where(row => !row.StartsWith(temporaryLegendId + "|", StringComparison.Ordinal) &&
                !row.StartsWith(morigamiRexId + "|", StringComparison.Ordinal))
            .ToList();
        rows.Insert(Math.Min(8, rows.Count), string.Join('|', new[]
        {
            morigamiRexId,
            "2166010", "2777000", "2107010", "2646000", "2304010", "2181010",
            "Befriend Flengu.", "Befriend Letsbifrenz.", "Befriend Slacka-slash.",
            "Befriend D-Stroy.", "Befriend AkiraMEN.", "Befriend Uncle Infinite.",
        }));

        table["tableData"] = string.Join('*', rows);
        GamedataCache[tableName] = JsonConvert.SerializeObject(table);
    }

    /// <summary>
    /// Adds stable, stage-independent enemy parameter rows for the four rare
    /// Sewer encounters. GameStart replaces their HP and attack with the
    /// current stage averages, so these rows only need to identify the Yo-kai
    /// and provide a valid action interval.
    /// </summary>
    private void PatchSewerRareEncounterEnemyParameters()
    {
        const string tableName = "ywp_mst_youkai_enemy_param";
        if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            return;

        var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawTable);
        if (table == null ||
            !table.TryGetValue("tableData", out string? rawRows))
        {
            return;
        }

        var rows = rawRows.Split('*').ToList();
        var encounters = new[]
        {
            (EnemyParameterId: 982002001L, YoukaiId: 2215000L), // Fishpicable
            (EnemyParameterId: 982003001L, YoukaiId: 2199010L), // Slush
            (EnemyParameterId: 982004001L, YoukaiId: 2199000L), // Droplette
            (EnemyParameterId: 982005001L, YoukaiId: 2199020L), // Gush (Sewer E)
        };

        foreach (var encounter in encounters)
        {
            string prefix = encounter.EnemyParameterId + "|";
            string row = string.Join('|', new[]
            {
                encounter.EnemyParameterId.ToString(),
                encounter.YoukaiId.ToString(),
                "1000", // Replaced with the regular opponents' average HP.
                "100",  // Replaced with the regular opponents' average attack.
                "4",
                "0",
                "0",
                "10000",
                "0",
                "0",
            });

            int index = rows.FindIndex(value => value.StartsWith(
                prefix,
                StringComparison.Ordinal));
            if (index >= 0)
                rows[index] = row;
            else
                rows.Add(row);
        }

        table["tableData"] = string.Join('*', rows);
        table["version"] = "70";
        GamedataCache[tableName] = JsonConvert.SerializeObject(table);
    }

    private void PatchHitodamaShopMasterVersion()
    {
        const string versionedTableName = "ywp_mst_shop_hitodama";
        const string expectedVersion = "9";
        // Bump the root master generation whenever one of the advertised
        // table versions below changes. The active Score Attack opponent moved
        // to Kingmera; the final release step refreshes its enemy table. Keeping the
        // previous root generation would let clients retain the previous boss.
        // Generation 119 publishes the three dedicated Old Mansion battle
        // themes and their per-stage assignments.
        // Generation 164 refreshes the B/S Dame Dedtime preview/ally scale.
        // Generation 168 publishes Dame Dedtime S's Wicked tribe passive.
        const int customMasterVersionOffset = 177;

        if (GamedataCache.TryGetValue(
                "mstVersionMaster",
                out string? masterVersion) &&
            int.TryParse(masterVersion, out int parsedMasterVersion))
        {
            GamedataCache["mstVersionMaster"] =
                (parsedMasterVersion + customMasterVersionOffset).ToString();
        }

        // Login-stamp data is edited directly in its embedded master files.
        // Always advertise the version stored in those payloads so changing
        // the calendar or its rewards actually makes clients reacquire them.
        var synchronizedPayloadVersions = new Dictionary<string, string>();
        foreach (string tableName in new[]
                 {
                     "ywp_mst_mission",
                     "ywp_mst_login_stamp",
                     "ywp_mst_login_stamp_reward",
                     "ywp_mst_gacha",
                     "ywp_mst_item",
                     "ywp_mst_youkai",
                     "ywp_mst_youkai_level",
                     "ywp_mst_youkai_skill",
                     "ywp_mst_youkai_skill_level",
                     "ywp_mst_youkai_bonus_effect",
                     "ywp_mst_youkai_bonus_effect_level",
                     "ywp_mst_player_codename",
                     "ywp_mst_player_plate",
                     "ywp_mst_player_effect",
                     "ywp_mst_version_resource",
                 })
        {
            if (!GamedataCache.TryGetValue(tableName, out string? rawTable))
            {
                continue;
            }

            var table = JsonConvert.DeserializeObject<Dictionary<string, string>>(rawTable);
            if (table != null &&
                table.TryGetValue("version", out string? tableVersion) &&
                int.TryParse(tableVersion, out _))
            {
                synchronizedPayloadVersions[tableName] = tableVersion;
            }
        }

        foreach (string versionTableName in new[]
                 {
                     "ywp_mst_version_master",
                     "ywp_mst_version_master_unchecked",
                 })
        {
            if (!GamedataCache.TryGetValue(
                    versionTableName,
                    out string? rawVersionTable))
            {
                continue;
            }

            var versionTable = JsonConvert.DeserializeObject<
                Dictionary<string, string>>(rawVersionTable);
            if (versionTable == null ||
                !versionTable.TryGetValue(
                    "tableData",
                    out string? rawRows))
            {
                continue;
            }

            string[] rows = rawRows.Split('*');
            var expectedTableVersions = new Dictionary<string, string>
            {
                [versionedTableName] = expectedVersion,
                ["ywp_mst_youkai_legend_release"] = "11",
                ["ywp_mst_map"] = "69",
                ["ywp_mst_youkai"] = "74",
                ["ywp_mst_youkai_skill"] = "46",
                ["ywp_mst_youkai_skill_level"] = "43",
                ["ywp_mst_stage"] = "72",
                ["ywp_mst_youkai_enemy_set"] = "60",
                ["ywp_mst_youkai_enemy_param"] = "76",
                ["ywp_mst_youkai_enemy_gimmick"] = "12",
                ["ywp_mst_youkai_boss"] = "20",
                ["ywp_mst_youkai_boss_gimmick"] = "17",
                ["ywp_mst_stage_condition"] = "85",
                ["ywp_mst_score_attack"] = "27",
                ["ywp_mst_big_boss"] = "19",
                ["ywp_mst_big_boss_effect"] = "9",
                ["ywp_mst_score_attack_reward"] = "28",
                ["ywp_mst_version_resource"] = "189",
                ["ywp_mst_player_icon"] = "23",
                ["ywp_mst_player_title"] = "23",
                ["ywp_mst_daily_event_mission"] = "2",
            };

            foreach ((string tableName, string tableVersion) in synchronizedPayloadVersions)
            {
                expectedTableVersions[tableName] = tableVersion;
            }

            for (int index = 0; index < rows.Length; index++)
            {
                string[] fields = rows[index].Split('|');
                if (fields.Length < 2 ||
                    !expectedTableVersions.TryGetValue(fields[0], out string? tableVersion))
                {
                    continue;
                }

                fields[1] = tableVersion;
                rows[index] = string.Join('|', fields);
            }

            // Original version masters omit later mission/profile catalogues.
            // Advertise their actual payload revisions for native discovery.
            foreach (string missingTableName in new[]
                     {
                         "ywp_mst_daily_event_mission",
                         "ywp_mst_player_codename",
                         "ywp_mst_player_plate",
                         "ywp_mst_player_effect",
                     })
            {
                if (expectedTableVersions.TryGetValue(missingTableName, out string? revision) &&
                    !rows.Any(row => row.Split('|')[0] == missingTableName))
                {
                    rows = rows.Append($"{missingTableName}|{revision}").ToArray();
                }
            }

            versionTable["tableData"] = string.Join('*', rows);
            if (versionTable.TryGetValue(
                    "version",
                    out string? payloadVersion) &&
                int.TryParse(payloadVersion, out int parsedPayloadVersion))
            {
                // This version belongs to the version table itself. Bumping it
                // by a constant 1 meant every successive custom release kept
                // advertising the exact same payload version, so clients did
                // not reacquire the changed stage/resource rows. Keep it in
                // step with the global custom master offset instead.
                versionTable["version"] =
                    (parsedPayloadVersion + customMasterVersionOffset).ToString();
            }

            GamedataCache[versionTableName] =
                JsonConvert.SerializeObject(versionTable);
        }
    }
}

