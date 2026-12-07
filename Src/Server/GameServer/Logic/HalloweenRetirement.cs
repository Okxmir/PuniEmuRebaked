using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Retires Halloween maps/missions while preserving news, Login Stamp and acquired inventory.</summary>
public static class HalloweenRetirement
{
    public static bool IsRetired => true;
    public const string ArchiveTable = "server_retired_halloween_v1";
    public static bool IsMap(long id) => id is >= 3001 and <= 3011;
    public static bool IsStage(long id) => IsMap(id / 1000);
    public static bool IsEvent(long id) => id is 4 or 104 or 105 or 106;

    public static Task RejectAsync(HttpContext context)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
            JsonConvert.SerializeObject(new MsgBoxResponse("The Halloween event has ended.", "Event ended"))));
    }

    public static async Task ApplyAsync(string? gdkey)
    {
        if (string.IsNullOrWhiteSpace(gdkey)) return;
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        if (account?.YwpUserTables != null && CleanTables(account.YwpUserTables)) account.IsDirty = true;
    }

    public static bool CleanTables(IDictionary<string, object?> tables)
    {
        if (!IsRetired) return false;
        tables.TryGetValue(ArchiveTable, out var previousArchive);
        var archive = Read(previousArchive) as JObject ?? new JObject();
        bool changed = false;
        void Save(string name, object? old, object? value)
        {
            if (!archive.ContainsKey(name)) archive[name] = Read(old)?.DeepClone() ?? JValue.CreateNull();
            tables[name] = value;
            changed = true;
        }
        void Filter(string name, string jsonId, int encodedIndex, Func<long, bool> remove)
        {
            if (!tables.TryGetValue(name, out var old) || old == null) return;
            string? text = old is string s ? s : (old as JValue)?.Value as string;
            if (text != null && !text.TrimStart().StartsWith("[", StringComparison.Ordinal))
            {
                var rows = text.Split('*');
                var keep = rows.Where(row => !long.TryParse(row.Split('|').ElementAtOrDefault(encodedIndex), out var id) || !remove(id)).ToArray();
                if (keep.Length != rows.Length) Save(name, old, string.Join('*', keep));
            }
            else if (Read(old) is JArray array)
            {
                var keep = array.Where(row => row is not JObject obj || !remove(obj.Value<long?>(jsonId) ?? -1)).ToArray();
                if (keep.Length != array.Count)
                {
                    var value = new JArray(keep.Select(row => row.DeepClone()));
                    Save(name, old, text != null ? value.ToString(Formatting.None) : value);
                }
            }
        }
        Filter("ywp_user_map", "mapId", 0, IsMap);
        Filter("ywp_user_stage", "stageId", 0, IsStage);
        Filter("ywp_user_mission", "missionId", 1, id => id <= int.MaxValue && TerrorMissionData.IsMission((int)id));
        foreach (string name in new[] { "ywp_user_event", "ywp_user_event_point", "ywp_user_event_point_trade",
                     "ywp_user_event_condition", "ywp_user_event_ranking_reward", "ywp_user_event_tutorial" })
            Filter(name, "eventId", 0, IsEvent);

        if (tables.TryGetValue("ywp_user_data", out var oldUser) && Read(oldUser) is JObject user &&
            IsStage(user.Value<long?>("nowStageId") ?? 0))
        {
            var replacement = (JObject)user.DeepClone();
            replacement["nowStageId"] = 1001001;
            Save("ywp_user_data", oldUser, oldUser is string ? replacement.ToString(Formatting.None) : replacement);
        }
        // Login Stamp remains available independently of the retired maps.
        // Repair only its menu flag if an earlier retirement build hid it.
        tables.TryGetValue("ywp_user_menufunc", out var oldMenu);
        tables.TryGetValue("login_stamp", out var stampProgress);
        tables.TryGetValue("ywp_user_stage", out var storedStages);
        var stageRows = Read(storedStages) is JArray stages
            ? stages.ToObject<List<YwpUserStage>>()!
            : new TableParser<YwpUserStage>((Read(storedStages) as JValue)?.Value<string>()).Items;
        var savedStamp = (Read(stampProgress) as JValue)?.Value<string>()?.Split('|');
        bool stampUnlocked =
            (Read(archive["ywp_user_menufunc"]) as JValue)?.Value<string>()?.Split('*').Contains("2006|1") == true ||
            (savedStamp?.Length >= 3 && int.TryParse(savedStamp[1], out int stampId) && stampId > 0 &&
                int.TryParse(savedStamp[2], out int stampDay) && stampDay > 0) ||
            stageRows.Any(stage => stage.StageId == 1001005 && (stage.StageStatus == 1 || stage.NumClear > 0));
        if (stampUnlocked)
        {
            string menu = (Read(oldMenu) as JValue)?.Value<string>() ?? "";
            var rows = menu.Split('*', StringSplitOptions.RemoveEmptyEntries);
            var keep = rows.Select(row => row.Split('|') is var fields && fields.Length >= 2 && fields[0] == "2006"
                ? "2006|1" : row).ToList();
            if (!keep.Any(row => row.Split('|')[0] == "2006")) keep.Add("2006|1");
            if (!rows.SequenceEqual(keep)) Save("ywp_user_menufunc", oldMenu, string.Join('*', keep));
        }
        if (tables.TryGetValue("server_active_battle_sessions_v2", out var oldSessions) && Read(oldSessions) is JObject sessions &&
            sessions["sessions"] is JArray active)
        {
            var replacement = (JObject)sessions.DeepClone();
            var items = (JArray)replacement["sessions"]!;
            foreach (var row in items.OfType<JObject>().Where(row => IsStage(row.Value<long?>("stageId") ?? 0)).ToList()) row.Remove();
            if (items.Count != active.Count)
                Save("server_active_battle_sessions_v2", oldSessions, oldSessions is string ? replacement.ToString(Formatting.None) : replacement);
        }
        if (tables.TryGetValue(GroundItemDropBattle.TableName, out var oldDrops) && Read(oldDrops) is JObject drops &&
            IsStage(drops.Value<long?>("StageId") ?? drops.Value<long?>("stageId") ?? 0))
        {
            Save(GroundItemDropBattle.TableName, oldDrops, null);
        }
        // Points, claimed history, items, characters, profile plates and login-stamp progress stay intact.
        if (changed) tables[ArchiveTable] = archive;
        return changed;
    }

    private static JToken? Read(object? value)
    {
        if (value == null) return null;
        try
        {
            if (value is JValue { Type: JTokenType.String } scalar) value = scalar.Value<string>();
            return value is string text ? (text.TrimStart().StartsWith('[') || text.TrimStart().StartsWith('{')
                ? JToken.Parse(text) : new JValue(text)) : JToken.FromObject(value!);
        }
        catch (JsonException) { return null; }
    }

    public static void ApplyToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        if (!IsRetired) return;
        var revisions = new Dictionary<string, int>();
        var published = JObject.Parse(cache["ywp_mst_version_master"]).Value<string>("tableData")!
            .Split('*').Select(row => row.Split('|')).Where(row => row.Length == 2)
            .ToDictionary(row => row[0], row => int.TryParse(row[1], out var version) ? version : 0);
        void Array(string name, Func<JObject, bool> remove)
        {
            if (!cache.TryGetValue(name, out var raw)) return;
            var token = JToken.Parse(raw);
            var rows = token is JArray direct ? direct : (token as JObject)?["data"] as JArray;
            if (rows == null) return;
            var removed = rows.OfType<JObject>().Where(remove).ToList();
            if (removed.Count == 0) return;
            foreach (var row in removed) row.Remove();
            if (token is JObject obj)
            {
                int version = Math.Max(obj.Value<int?>("version") ?? 0, published.GetValueOrDefault(name));
                obj["version"] = (version + 1).ToString();
                revisions[name] = version + 1;
            }
            else revisions[name] = Math.Max(published.GetValueOrDefault(name), name == "ywp_mst_event" ? 61 : 0) + 1;
            cache[name] = token.ToString(Formatting.None);
        }
        void Packed(string name, Func<string[], bool> remove)
        {
            if (!cache.TryGetValue(name, out var raw)) return;
            var obj = JObject.Parse(raw);
            var old = (obj.Value<string>("tableData") ?? "").Split('*', StringSplitOptions.RemoveEmptyEntries);
            var keep = old.Where(row => !remove(row.Split('|'))).ToArray();
            if (keep.Length == old.Length) return;
            obj["tableData"] = string.Join('*', keep);
            int version = Math.Max(obj.Value<int?>("version") ?? 0, published.GetValueOrDefault(name)) + 1;
            obj["version"] = version.ToString(); revisions[name] = version;
            cache[name] = obj.ToString(Formatting.None);
        }
        static long First(string[] fields) => long.TryParse(fields.FirstOrDefault(), out long id) ? id : -1;
        Array("ywp_mst_map", row => IsMap(row.Value<long>("mapId")));
        Array("ywp_mst_stage", row => IsStage(row.Value<long>("stageId")));
        Array("ywp_mst_stage_condition", row => IsMap(row.Value<long>("conditionId") / 10000));
        Array("ywp_mst_event", row => IsEvent(row.Value<long>("eventId")));
        foreach (string name in new[] { "ywp_mst_event_stage_assist", "ywp_mst_event_youkai_assist", "ywp_mst_event_block",
                     "ywp_mst_event_point_trade" })
            Array(name, row => IsEvent(row.Value<long?>("eventId") ?? -1) || IsStage(row.Value<long?>("stageId") ?? 0));
        Packed("ywp_mst_youkai_enemy_set", fields => IsMap(First(fields) / 10000));
        Packed("ywp_mst_youkai_enemy_param", fields => IsMap(First(fields) / 100000));
        Packed("ywp_mst_daily_event_mission", fields => First(fields) <= int.MaxValue && TerrorMissionData.IsMission((int)First(fields)));
        // Restore the original calendar and rewards, superseding the empty
        // masters published by the first retirement build (base version + 1).
        foreach (string name in new[] { "ywp_mst_login_stamp", "ywp_mst_login_stamp_reward" })
        {
            var obj = JObject.Parse(cache[name]);
            int version = Math.Max(obj.Value<int?>("version") ?? 0, published.GetValueOrDefault(name)) + 2;
            obj["version"] = version.ToString(); revisions[name] = version;
            cache[name] = obj.ToString(Formatting.None);
        }
        // Coins remain usable after the event and are awarded by later content.
        // Retain their native Use destinations, pools and drawing rules.
        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var property in battles.Properties().ToList())
        {
            if (long.TryParse(property.Name, out long id) && IsStage(id)) property.Remove();
        }
        cache["stage_data"] = battles.ToString(Formatting.None);
        var rare = JArray.Parse(cache["rare_enemy"]);
        foreach (var row in rare.OfType<JObject>().ToList())
        {
            if (row["Params"] is not JArray parameters) continue;
            var removed = parameters.Where(p => long.TryParse(p.ToString(), out var id) && (IsMap(id) || IsStage(id))).ToList();
            foreach (var value in removed) value.Remove();
            if (removed.Count > 0 && parameters.Count == 0) row.Remove();
        }
        cache["rare_enemy"] = rare.ToString(Formatting.None);
        // The disabled points overlay no longer appends boosts/shops to these masters.
        // Invalidate old clients even when the base rows contained nothing to filter here.
        foreach (string name in new[] { "ywp_mst_event_stage_assist", "ywp_mst_event_youkai_assist", "ywp_mst_event_block", "ywp_mst_event_point_trade" })
        {
            if (revisions.ContainsKey(name)) continue;
            var obj = JObject.Parse(cache[name]);
            int version = Math.Max(obj.Value<int?>("version") ?? 0, published.GetValueOrDefault(name)) + 1;
            obj["version"] = version.ToString(); revisions[name] = version;
            cache[name] = obj.ToString(Formatting.None);
        }
        foreach (string name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = JObject.Parse(cache[name]);
            var rows = index.Value<string>("tableData")!.Split('*').Select(row => row.Split('|')).ToList();
            foreach (var pair in revisions)
            {
                var row = rows.SingleOrDefault(row => row[0] == pair.Key);
                if (row == null) rows.Add([pair.Key, pair.Value.ToString()]);
                else row[1] = pair.Value.ToString();
            }
            index["tableData"] = string.Join('*', rows.Select(row => string.Join('|', row)));
            index["version"] = Math.Max(index.Value<int>("version") + 1, 2055000003).ToString();
            cache[name] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(int.Parse(cache["mstVersionMaster"]) + 1, 2055000004).ToString();
    }
}
