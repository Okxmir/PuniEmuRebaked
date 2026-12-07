using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public static class ScrambleChristmasItems
{
    public const int ParadiseExporb = 20507;
    public const int HolySoulSecret = 29004;
    public const int Cigatana = 20972;
    public const int ParadiseExperience = 150_000;
    public const int Version = 2055000672;
    private static readonly (int ResourceId, string Icon, string Item)[] Items =
    [
        (204011, "ywp_itemicon_paradise_exporb.png", $"{ParadiseExporb}|1|Paradise Exporb|{ParadiseExperience}|0|Gives a Yo-kai 150,000 EXP.|ywp_itemicon_paradise_exporb.png||0"),
        (204012, "ywp_itemicon_holy_soul_secret.png", $"{HolySoulSecret}|3|Holy Soul Secret|1000|0|Guaranteed to raise a Yo-kai's Soultimate Move by one level.|ywp_itemicon_holy_soul_secret.png||0"),
        (204013, "ywp_itemicon_cigatana.png", $"{Cigatana}|5|Cigatana|0|0|A collectible from Present Scramble Battle.|ywp_itemicon_cigatana.png||0"),
    ];

    // Install independently of the event switch so items remain visible and
    // usable once the event closes.
    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var updates = new Dictionary<string, int>();
        void Append(string name, IEnumerable<string> additions)
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
            var ids = rows.Select(r => r.Split('|')[0]).ToHashSet(StringComparer.Ordinal);
            foreach (var row in additions)
            {
                string id = row.Split('|')[0];
                if (ids.Add(id)) rows.Add(row);
                else if (!rows.Contains(row, StringComparer.Ordinal)) throw new InvalidDataException($"Scramble item collision: {name}/{id}.");
            }
            root["tableData"] = string.Join('*', rows);
            root["version"] = updates[name] = Math.Max(Version, root.Value<int>("version"));
            cache[name] = root.ToString(Formatting.None);
        }
        Append("ywp_mst_item", Items.Select(x => x.Item));
        Append("ywp_mst_version_resource", Items.Select(x => $"{x.ResourceId}|{x.Icon}|image/item/|{Version}|1|4.0.7"));
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var root = JObject.Parse(cache[name]);
            var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Split('|')).ToDictionary(r => r[0], r => int.Parse(r[1]), StringComparer.Ordinal);
            foreach (var (table, version) in updates) rows[table] = version;
            root["tableData"] = string.Join('*', rows.Select(r => $"{r.Key}|{r.Value}"));
            root["version"] = Math.Max(Version, root.Value<int>("version"));
            cache[name] = root.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(Version, int.Parse(cache["mstVersionMaster"])).ToString();
    }
}
