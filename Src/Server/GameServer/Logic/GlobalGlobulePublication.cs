using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Data = Puniemu.Src.DataManager.Logic.DataManager;
using Catalog = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleCatalog;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Publishes a new client revision for each transition without changing player state.</summary>
public static class GlobalGlobulePublication
{
    public const int RevisionFloor = 2055000688;
    private static readonly string[] Masters = ["ywp_mst_event", "ywp_mst_map", "ywp_mst_stage",
        "ywp_mst_stage_condition", "ywp_mst_daily_event_mission", "ywp_mst_youkai_enemy_set", "ywp_mst_youkai_enemy_param",
        "ywp_mst_youkai", "ywp_mst_youkai_bonus_effect", "ywp_mst_youkai_bonus_effect_level", "ywp_mst_version_resource"];
    private static readonly string[] Indexes = ["ywp_mst_version_master", "ywp_mst_version_master_unchecked"];
    private sealed record RevisionState(bool Enabled, int Revision);

    public static void CloseMasters(ConcurrentDictionary<string, string> cache)
    {
        var events = JArray.Parse(cache["ywp_mst_event"]);
        var globule = events.OfType<JObject>().Where(e => e.Value<long>("eventId") == Catalog.MapId).ToArray();
        var hidden = (JObject)(globule.FirstOrDefault(e => e.Value<int>("eventNo") == 1) ?? events.OfType<JObject>()
            .First(e => e.Value<long>("eventId") == 1 && e.Value<int>("eventNo") == 1)).DeepClone();
        foreach (var old in globule) old.Remove();
        foreach (var prop in hidden.Properties())
        {
            if (prop.Name.StartsWith("generalIntParam", StringComparison.Ordinal)) prop.Value = 0;
            if (prop.Name.StartsWith("generalStringParam", StringComparison.Ordinal)) prop.Value = "";
        }
        hidden["eventId"] = Catalog.MapId;
        hidden["eventNo"] = 1;
        hidden["description"] = "";
        foreach (var field in new[] { "eventStatus", "teamEventStatus", "eventEndSec", "phaseEndSec" }) hidden[field] = 0;
        hidden["eventButtonHiddenFlg"] = 1;
        hidden["mapIconName"] = "";
        events.Add(hidden); // Override the previously cached shortcut for this exact event ID.
        cache["ywp_mst_event"] = events.ToString(Formatting.None);

        void Filter(string key, Func<JObject, bool> remove, Action<JObject>? remaining = null)
        {
            var root = JObject.Parse(cache[key]);
            var rows = (JArray)root["data"]!;
            foreach (var row in rows.OfType<JObject>().Where(remove).ToArray()) row.Remove();
            if (remaining != null) foreach (var row in rows.OfType<JObject>()) remaining(row);
            cache[key] = root.ToString(Formatting.None);
        }
        Filter("ywp_mst_map", r => r.Value<int>("mapId") == Catalog.MapId, r =>
        {
            foreach (string link in new[] { "nextMapId", "reverseMapId", "extraMapId" })
                if (r.Value<int?>(link) == Catalog.MapId) r[link] = 0;
        });
        Filter("ywp_mst_stage", r => r.Value<long>("stageId") / 1000 == Catalog.MapId);
        Filter("ywp_mst_stage_condition", r => r.Value<long>("conditionId") / 10000 == Catalog.MapId);
        FilterPacked("ywp_mst_daily_event_mission", id => id <= int.MaxValue && Catalog.IsMission((int)id));
        FilterPacked("ywp_mst_youkai_enemy_param", id => id / 100000 == Catalog.MapId);
        FilterPacked("ywp_mst_youkai_enemy_set", id => id / 10000 == Catalog.MapId);
        var resources = JObject.Parse(cache["ywp_mst_version_resource"]);
        resources["tableData"] = string.Join('*', resources.Value<string>("tableData")!.Split('*').Where(r =>
            r.Split('|').ElementAtOrDefault(1) is not (GlobalGlobuleEvent.TitleAsset or GlobalGlobuleEvent.MapButtonAsset)));
        cache["ywp_mst_version_resource"] = resources.ToString(Formatting.None);
        var battles = JObject.Parse(cache["stage_data"]);
        foreach (var row in battles.Properties().Where(p => long.TryParse(p.Name, out long stage) && stage / 1000 == Catalog.MapId).ToArray())
            row.Remove();
        cache["stage_data"] = battles.ToString(Formatting.None);

        void FilterPacked(string key, Func<long, bool> remove)
        {
            var root = JObject.Parse(cache[key]);
            string packed = root.Value<string>("tableData")!;
            root["tableData"] = string.Join('*', packed.Split('*').Where(r =>
                !long.TryParse(r.Split('|', 2)[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) || !remove(id)));
            cache[key] = root.ToString(Formatting.None);
        }
    }

    public static void Publish(WebApplication app)
    {
        if (!Data.IsWibWob) return;
        var cache = Data.GameDataManager.GamedataCache;
        int floor = Math.Max(RevisionFloor, checked(int.Parse(cache["mstVersionMaster"], CultureInfo.InvariantCulture) + 1));
        int revision = floor;
        try { revision = ResolveRevision(Path.Combine(app.Environment.ContentRootPath, "config"), GlobalGlobuleEvent.Enabled, floor); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            app.Logger.LogWarning("Global Globule version state unavailable ({Type}); publishing baseline revision {Revision}.", ex.GetType().Name, revision);
        }
        ApplyRevisions(cache, revision);
    }

    public static int ResolveRevision(string directory, bool enabled, int floor)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "global-globule-publication.json");
        var previous = File.Exists(path) ? JsonConvert.DeserializeObject<RevisionState>(File.ReadAllText(path)) : null;
        int old = previous is { Revision: >= RevisionFloor and < int.MaxValue - 3 } ? previous.Revision : 0;
        int revision = Math.Max(floor, old + (previous?.Enabled == enabled ? 0 : 1));
        if (previous?.Enabled == enabled && revision == old) return revision;
        string temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonConvert.SerializeObject(new RevisionState(enabled, revision)));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return revision;
    }

    public static void ApplyRevisions(ConcurrentDictionary<string, string> cache, int revision)
    {
        var actual = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string key in Masters)
        {
            if (!cache.TryGetValue(key, out string? raw)) continue;
            if (JToken.Parse(raw) is JObject table)
            {
                table["version"] = actual[key] = Math.Max(revision, table.Value<int?>("version") ?? 0);
                cache[key] = table.ToString(Formatting.None);
            }
            else actual[key] = revision;
        }
        int indexRevision = checked(Math.Max(revision, actual.Values.DefaultIfEmpty(0).Max()) + 1);
        foreach (string key in Indexes)
        {
            var index = JObject.Parse(cache[key]);
            var rows = index.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            rows.RemoveAll(r => actual.ContainsKey(r.Split('|', 2)[0]));
            rows.AddRange(actual.Select(p => $"{p.Key}|{p.Value}"));
            for (int i = 0; i < rows.Count; i++)
                if (Indexes.Contains(rows[i].Split('|', 2)[0], StringComparer.Ordinal))
                    rows[i] = $"{rows[i].Split('|', 2)[0]}|{indexRevision}";
            index["tableData"] = string.Join('*', rows);
            index["version"] = Math.Max(indexRevision, index.Value<int>("version"));
            cache[key] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(indexRevision + 1, int.Parse(cache["mstVersionMaster"], CultureInfo.InvariantCulture))
            .ToString(CultureInfo.InvariantCulture);
    }
}
