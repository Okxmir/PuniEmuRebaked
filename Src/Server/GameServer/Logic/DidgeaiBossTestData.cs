using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Retains Didgeai's resources and combat definition without assigning a stage.
/// The interactive chest mechanic is not implemented by this server overlay.
/// </summary>
public static class DidgeaiBossTestData
{
    // 1487000 forces BossNurarihyonOriginal in the stock client. That manager
    // suppresses configurable enemy gimmicks, including Ombraptor's attack.
    // An unused identity reaches the stock generic-gimmick path instead.
    public const int YoukaiId = 1497000;
    public const int WindGimmickId = 14970001;
    public const int StageId = 1017008;
    public const int EnemyParamId = 101700899;
    public const string SwitchName = "PUNI_DIDGEAI_PRIVATE_TEST";
    // Keep an explicit rollback override for the retained character definition.
    public static bool IsEnabled => Environment.GetEnvironmentVariable(SwitchName) != "disabled";

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        if (!cache.TryRemove("didgeai_boss_test", out var rawPack))
        {
            if (IsEnabled) throw new InvalidDataException("Missing Didgeai test asset definition.");
            return;
        }
        if (!IsEnabled) return;
        var pack = JObject.Parse(rawPack);
        var changed = new HashSet<string>();
        List<string[]> Rows(string name) => JObject.Parse(cache[name]).Value<string>("tableData")!
            .Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|')).ToList();
        void Save(string name, JObject root)
        {
            root["version"] = (int.Parse(root["version"]!.ToString()) + 1010).ToString();
            cache[name] = root.ToString(Formatting.None); changed.Add(name);
        }
        void SaveRows(string name, List<string[]> rows)
        {
            var root = JObject.Parse(cache[name]);
            root["tableData"] = string.Join('*', rows.Select(r => string.Join('|', r))); Save(name, root);
        }

        var youkai = Rows("ywp_mst_youkai");
        if (youkai.Any(r => r[0] == YoukaiId.ToString())) throw new InvalidDataException("Didgeai ID collision.");
        var character = (string[])youkai.Single(r => r[0] == "1101000").Clone();
        character[0] = YoukaiId.ToString(); character[1] = "Chirpster";
        character[2] = "3"; character[4] = "0"; character[6] = "0"; character[14] = "0";
        character[15] = "The mysterious host of the Old Mansion.\\nHis fan carries a troublesome wind.";
        // Combat reads field 25 (native 0x229bd3a); the validated stage preview
        // reads getScaleBattleFriend / field 24 (0x1c006f1, 0x1ee3f0b).
        // Reduce combat only to 60%; keep the model and preview scale intact.
        character[25] = "132"; character[26] = "34"; character[27] = "900"; character[28] = "700";
        character[31] = "chirpster";
        youkai.Add(character); SaveRows("ywp_mst_youkai", youkai);

        var stages = JObject.Parse(cache["ywp_mst_stage"]);
        var stage = ((JArray)stages["data"]!).Single(s => s.Value<int>("stageId") == StageId);
        // Publish the original stage again with a newer version so clients
        // discard the previous Didgeai assignment, including name and boss flag.
        Save("ywp_mst_stage", stages);
        var battles = JObject.Parse(cache["stage_data"]);
        var battle = battles[StageId.ToString()]!;
        var enemy = ((JArray)battle["enemy"]!).Single();
        int previousParam = enemy.Value<int>("id");
        // Leave the complete battle (including befriending rates) unchanged.
        var parameters = Rows("ywp_mst_youkai_enemy_param");
        if (parameters.Any(r => r[0] == EnemyParamId.ToString())) throw new InvalidDataException("Didgeai parameter collision.");
        var param = (string[])parameters.Single(r => r[0] == previousParam.ToString()).Clone();
        param[0] = EnemyParamId.ToString(); param[1] = YoukaiId.ToString();
        param[2] = "9000"; param[3] = "240"; param[4] = "7";
        param[9] = WindGimmickId.ToString();
        parameters.Add(param); SaveRows("ywp_mst_youkai_enemy_param", parameters);
        var sets = Rows("ywp_mst_youkai_enemy_set");
        // Refresh the original sets as well; the custom parameter remains
        // available for a future stage but no set currently references it.
        SaveRows("ywp_mst_youkai_enemy_set", sets);

        var bosses = Rows("ywp_mst_youkai_boss");
        bosses.Add(new[] { YoukaiId.ToString(), "Chirpster awaits!\\nWatch his fan: his whirlwind stirs up your Wib Wob!", "1", "0", "0", "0", "0", "BOSS_11", "The banquet is over!", EnemyParamId.ToString(), "0" });
        SaveRows("ywp_mst_youkai_boss", bosses);
        var gimmicks = JObject.Parse(cache["ywp_mst_youkai_enemy_gimmick"]);
        var gimmickRows = (JArray)gimmicks["data"]!;
        if (gimmickRows.Any(r => r.Value<int>("gimmickId") == WindGimmickId || r.Value<int>("youkaiId") == YoukaiId))
            throw new InvalidDataException("Didgeai wind gimmick collision.");
        // Type 1 executes Ombraptor's attack (accepted by the user), not just a model
        // animation. Keep the normal 240-damage attack and 7-second countdown.
        // Explicit full motion name prevents the generic fallback punch.
        var wind = (JObject)gimmickRows.Single(r => r.Value<int>("gimmickId") == 23330001).DeepClone();
        wind["gimmickId"] = WindGimmickId; wind["youkaiId"] = YoukaiId;
        wind["gimmickType"] = 1; wind["spActionRate"] = 30;
        wind["motionName"] = "x497000_p20_25100_ati";
        gimmickRows.Add(wind); Save("ywp_mst_youkai_enemy_gimmick", gimmicks);
        var resources = Rows("ywp_mst_version_resource");
        foreach (var token in (JArray)pack["resources"]!)
        {
            var row = token.Value<string>()!.Split('|');
            if (resources.Any(r => r[0] == row[0] || (r[1] == row[1] && r[2] == row[2])))
                throw new InvalidDataException("Didgeai resource collision: " + row[1]);
            resources.Add(row);
        }
        SaveRows("ywp_mst_version_resource", resources);
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var root = JObject.Parse(cache[name]); var rows = Rows(name);
            foreach (var table in changed)
            {
                string version = JObject.Parse(cache[table])["version"]!.ToString();
                var row = rows.SingleOrDefault(r => r[0] == table);
                if (row == null) rows.Add(new[] { table, version }); else row[1] = version;
            }
            root["tableData"] = string.Join('*', rows.Select(r => string.Join('|', r)));
            root["version"] = (int.Parse(root["version"]!.ToString()) + 1010).ToString();
            cache[name] = root.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = (int.Parse(cache["mstVersionMaster"]) + 1010).ToString();
    }
}
