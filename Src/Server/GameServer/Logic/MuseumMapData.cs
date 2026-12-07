using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>The museum export is embedded in the server; MapStudio stays independent.</summary>
public static class MuseumMapData
{
    public const int MapId = 1803;
    public const long PreviousMapId = 1006;
    public const long UnlockStageId = 1006025;
    public const long RemovedDianyanStageId = 1006030;
    public const int PortalResourceVersion = 2055000661;
    private const int PortalArtVersion = 2055000660;
    public const int InteriorResourceVersion = 2055000662;
    public const int BattleBackgroundResourceVersion = 2055000664;
    public const int BattleBackgroundResourceId = 204002;
    public const string BattleBackgroundName = "pz_bg_t106b21_museum_day.png";
    public const int BattleMusicMasterVersion = 2055000665;
    public const int DinoDnaFusionMasterVersion = 2055000666;
    // These are the original OST tracks already shipped for Old Mansion.
    private const string NormalBattleMusic = "ywp_bgm_puzzle_old_mansion_normal.m4a";
    private const string BossBattleMusic = "ywp_bgm_puzzle_old_mansion_boss.m4a";
    private const string SecretBattleMusic = "ywp_bgm_puzzle_old_mansion_secret.m4a";
    public const long FirstStageId = 1803001;
    public const long BossStageId = 1803014;
    public const long FirstSecretStageId = 1803015;
    public const long SecondSecretStageId = 1803016;
    public static bool IsEnabled => true;
    public static bool IsUnavailableMap(long mapId) => !IsEnabled && mapId == MapId;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var pack = JObject.Parse(cache["museum_map_1803"]);
        if (pack.Value<int>("schema") != 1 || pack.Value<int>("mapId") != MapId ||
            pack.Value<long>("unlockStageId") != UnlockStageId ||
            pack.Value<int>("version") != InteriorResourceVersion ||
            ((JArray)pack["arrays"]!["ywp_mst_stage"]!).Count != 16)
            throw new InvalidDataException("Invalid museum map export.");

        foreach (var (name, key, version) in new[]
        {
            ("ywp_mst_map", "mapId", 69),
            ("ywp_mst_stage", "stageId", 72),
            ("ywp_mst_stage_condition", "conditionId", 85),
        })
        {
            var root = JObject.Parse(cache[name]);
            var rows = (JArray)root["data"]!;
            foreach (var row in (JArray)pack["arrays"]![name]!)
            {
                if (rows.Any(existing => JToken.DeepEquals(existing[key], row[key])))
                    throw new InvalidDataException($"Museum export collides with {name}/{row[key]}.");
                var installed = row.DeepClone();
                if (name == "ywp_mst_stage")
                {
                    // The stage master drives both the stage card and the arena on the client.
                    // Keep the portable museum export and all its layout resources as shipped.
                    installed["backGroundName"] = BattleBackgroundName;
                    installed["bgmFileName"] = row.Value<long>("stageId") switch
                    {
                        BossStageId => BossBattleMusic,
                        FirstSecretStageId or SecondSecretStageId => SecretBattleMusic,
                        _ => NormalBattleMusic,
                    };
                }
                rows.Add(installed);
            }
            if (name == "ywp_mst_map")
            {
                var breezy = (JObject)rows.Single(row => row.Value<long>("mapId") == PreviousMapId);
                // Native Back finds extraMapId. The dedicated event-door node
                // reads challengeMapId instead of hijacking the story Next.
                breezy["extraMapId"] = MapId;
                breezy["generalStringParam"] = $"challengeMapId:{MapId}";
            }
            root["version"] = version;
            cache[name] = root.ToString(Formatting.None);
        }

        foreach (var (name, version) in new[]
        {
            ("ywp_mst_youkai_enemy_set", 60),
            ("ywp_mst_youkai_enemy_param", 75),
            ("ywp_mst_version_resource", 189),
            ("ywp_mst_item", 47),
            ("ywp_mst_conflate", 12),
        })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            var ids = rows.Select(row => row.Split('|')[0]).ToHashSet();
            foreach (var token in (JArray)pack["tables"]![name]!)
            {
                string row = token.Value<string>() ?? throw new InvalidDataException("Empty museum table row.");
                if (!ids.Add(row.Split('|')[0]))
                    throw new InvalidDataException($"Museum export collides with {name}/{row.Split('|')[0]}.");
                rows.Add(row);
            }
            if (name == "ywp_mst_version_resource")
            {
                if (!ids.Add(BattleBackgroundResourceId.ToString()) ||
                    rows.Any(row => row.Split('|')[1] == BattleBackgroundName))
                    throw new InvalidDataException($"Museum battle background resource collision: {BattleBackgroundName}.");
                rows.Add($"{BattleBackgroundResourceId}|{BattleBackgroundName}|image/puzzleBG/|{BattleBackgroundResourceVersion}|1|4.0.7");
            }
            root["tableData"] = string.Join('*', rows);
            root["version"] = Math.Max(root.Value<int>("version"), version).ToString();
            cache[name] = root.ToString(Formatting.None);
        }

        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var entry in ((JObject)pack["stageData"]!).Properties())
        {
            if (battles.ContainsKey(entry.Name))
                throw new InvalidDataException($"Museum battle already exists: {entry.Name}.");
            battles.Add(entry.Name, entry.Value.DeepClone());
        }
        cache["stage_data"] = battles.ToString(Formatting.None);
        cache.TryRemove("museum_map_1803", out _);
    }

    public static void AppendPortalResources(ConcurrentDictionary<string, string> cache)
    {
        var root = JObject.Parse(cache["ywp_mst_version_resource"]);
        var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        int routeIndex = rows.FindIndex(row => row.Split('|')[1] == "map_n_006.ez");
        if (routeIndex < 0) throw new InvalidDataException("Breezy Hills route missing.");
        string[] route = rows[routeIndex].Split('|');
        route[3] = PortalResourceVersion.ToString();
        route[5] = "4.0.7";
        rows[routeIndex] = string.Join('|', route);

        var ids = rows.Select(row => row.Split('|')[0]).ToHashSet();
        var names = rows.Select(row => row.Split('|')[1]).ToHashSet();
        string[] art = [
            "e_map_icon_102_door01_1.png", "e_map_icon_102_door01_2.png",
            "e_map_ef_102_door01_next01.dat", "e_map_ef_102_door01_tap01.dat", "e_map_ef_102_door01_tap02.dat"
        ];
        for (int i = 0; i < art.Length; ++i)
        {
            string id = (203001 + i).ToString();
            if (!ids.Add(id) || !names.Add(art[i]))
                throw new InvalidDataException($"Museum portal resource collision: {art[i]}.");
            rows.Add($"{id}|{art[i]}|image/map/|{PortalArtVersion}|1|4.0.7");
        }
        root["tableData"] = string.Join('*', rows);
        cache["ywp_mst_version_resource"] = root.ToString(Formatting.None);
    }

    public static bool IsUnlocked(TableParser<YwpUserStage> stages) =>
        IsEnabled && stages.Items.Any(stage => stage.StageId == UnlockStageId &&
            (stage.StageStatus == 1 || stage.NumClear > 0));

    public static bool CanStartStage(TableParser<YwpUserStage> stages, long stageId) =>
        stageId / 1000 == MapId && IsUnlocked(stages) &&
        MasterStageData.StageItems.Any(stage => stage.StageId == stageId) &&
        stages.Items.Any(stage => stage.StageId == stageId && stage.StageStatus != 2);

    public static bool IsAllowedDeck(long stageId, YwpUserYoukaiDeck? deck, IEnumerable<YwpMstYoukai> master)
    {
        var allowed = StageDataResolver.Resolve(stageId)?.AllowedTribes;
        if (allowed is not { Length: > 0 }) return true;
        if (deck == null) return false;
        long[] ids = [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId,
                      deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
        var tribes = master.Where(youkai => ids.Contains(youkai.YoukaiId))
            .ToDictionary(youkai => (long)youkai.YoukaiId, youkai => youkai.YoukaiKind);
        return ids.Distinct().Count() == 5 &&
            ids.All(id => tribes.TryGetValue(id, out int tribe) && allowed.Contains(tribe));
    }

    // An edited export can remove stages. Keep historical scores, but never
    // resume a player at a node absent from the currently installed map.
    public static bool ReconcileRemovedStage(YwpUserData userData)
    {
        if (userData.CurrentStageID == RemovedDianyanStageId)
        {
            userData.CurrentStageID = (int)UnlockStageId;
            return true;
        }
        if (!IsEnabled || userData.CurrentStageID / 1000 != MapId ||
            MasterStageData.StageItems.Any(stage => stage.StageId == userData.CurrentStageID))
            return false;
        userData.CurrentStageID = (int)FirstStageId;
        return true;
    }

    // Reconcile saves that finished Breezy Hills before the museum was moved.
    // Never reset scores, stars, completed stages, or the player's current map.
    public static void EnsureUnlocked(TableParser<YwpUserMap> maps, TableParser<YwpUserStage> stages)
    {
        if (!IsUnlocked(stages))
        {
            // Older museum saves must still obey the new story prerequisite.
            // Retain every saved stage and score.
            maps.Items.RemoveAll(map => map.MapId == MapId);
            return;
        }
        MapManager.AddMap(maps, MapId);
        MapManager.UpdateMap(maps, MapId, 1);
        StageManager.AddStage(stages, FirstStageId);
        var first = stages.Items.FirstOrDefault(stage => stage.StageId == FirstStageId);
        if (first?.StageStatus == 2)
            first.StageStatus = first.NumClear > 0 ? 1 : 0;
        // Carry qualifying wins and records forward without resetting existing
        // stages, results or Yo-kai when upgrading the museum definition.
        if (stages.Items.Any(stage => stage.StageId == 1803008 && stage.NumClear >= 5))
            StageManager.AddStage(stages, FirstSecretStageId);
        if (stages.Items.Any(stage => stage.StageId == BossStageId && stage.Score >= 500000 &&
            (stage.StageStatus == 1 || stage.NumClear > 0)))
            StageManager.AddStage(stages, SecondSecretStageId);
    }

    public static bool ReturnToStoryIfUnavailable(YwpUserData userData, TableParser<YwpUserStage> stages)
    {
        if (userData.CurrentStageID / 1000 != MapId || IsUnlocked(stages)) return false;
        var lastBreezyStage = stages.Items.Where(stage => stage.StageId / 1000 == PreviousMapId &&
            stage.StageStatus == 1 && stage.StageId <= UnlockStageId).OrderByDescending(stage => stage.StageId).FirstOrDefault();
        var lastStoryStage = stages.Items.Where(stage => stage.StageId / 1000 is >= 1001 and < PreviousMapId &&
            stage.StageStatus == 1).OrderByDescending(stage => stage.StageId).FirstOrDefault();
        userData.CurrentStageID = checked((int)(lastBreezyStage?.StageId ?? lastStoryStage?.StageId ?? 1001001));
        return true;
    }

    // Back from the museum returns to the arrival point at the Breezy boss,
    // rather than the opposite end of that map.
    public static long ArrivalStage(long currentStageId, long destinationMapId, long defaultStageId,
        TableParser<YwpUserStage> stages) =>
        currentStageId / 1000 == MapId && destinationMapId == PreviousMapId && IsUnlocked(stages)
            ? UnlockStageId : defaultStageId;
}
