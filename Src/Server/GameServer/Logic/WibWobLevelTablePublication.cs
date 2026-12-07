using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class WibWobLevelTablePublication
{
    private const string LevelOpenTable = "ywp_mst_youkai_level_open";
    private const string LevelTable = "ywp_mst_youkai_level";
    internal const int MaxLevel = 50;
    private const int LevelOpenVersion = 10;
    private const int MasterVersion = 2055000627;

    public static void Apply(IDictionary<string, string> cache)
    {
        // The client shows the next lock for this rarity, falling back to the
        // Yo-kai's own maximum if no lock applies.
        var levelOpen = JObject.Parse(cache[LevelOpenTable]);
        levelOpen["tableData"] = string.Join('*', Rows(levelOpen).Where(row =>
            int.Parse(row.AsSpan(0, row.IndexOf('|')), CultureInfo.InvariantCulture) <= MaxLevel));
        int levelOpenVersion = Math.Max(levelOpen.Value<int>("version"), LevelOpenVersion);
        levelOpen["version"] = levelOpenVersion.ToString(CultureInfo.InvariantCulture);
        cache[LevelOpenTable] = levelOpen.ToString(Formatting.None);

        int levelVersion = JObject.Parse(cache[LevelTable]).Value<int>("version");
        foreach (string name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = JObject.Parse(cache[name]);
            var rows = Rows(index).Where(row =>
                !row.StartsWith(LevelOpenTable + "|", StringComparison.Ordinal) &&
                !row.StartsWith(LevelTable + "|", StringComparison.Ordinal));
            index["tableData"] = string.Join('*', rows.Concat(
                [$"{LevelOpenTable}|{levelOpenVersion}", $"{LevelTable}|{levelVersion}"]));
            index["version"] = Math.Max(index.Value<int>("version"), MasterVersion).ToString(CultureInfo.InvariantCulture);
            cache[name] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(int.Parse(cache["mstVersionMaster"], CultureInfo.InvariantCulture), MasterVersion)
            .ToString(CultureInfo.InvariantCulture);
    }

    private static string[] Rows(JObject table) => table.Value<string>("tableData")!
        .Split('*', StringSplitOptions.RemoveEmptyEntries);
}
