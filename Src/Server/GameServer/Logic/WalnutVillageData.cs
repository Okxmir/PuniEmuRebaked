using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class WalnutVillageData
{
    public const long Failian = 2247000;
    public const long FailianEnemy = 901600103;
    public const long FailianFinishStage = 1016017;
    public const long FirstBossRouteStage = 1016024;
    public const long BossStageId = 1016028;
    public const long Hidden35 = 1016029;
    public const long Hidden36 = 1016030;
    public const string ProgressTable = "server_walnut_village_failian_finish";

    private const int MasterVersion = 2055000618;
    private const int TitleVersion = 2055000620;
    private const int MedalliumVersion = 2055000622;

    public static bool IsStage(long stageId) => stageId is >= 1016001 and <= 1016030;

    public static bool CanStartStage(TableParser<YwpUserStage> stages, long stageId) =>
        WalnerVillageAccess.IsEnabled &&
        stages.Items.Any(stage => stage.StageId == stageId && stage.StageStatus is 0 or 1);

    public static bool HasTribeRestriction(long stageId) => stageId is Hidden35 or Hidden36;

    public static bool IsAllowedDeck(long stageId, YwpUserYoukaiDeck? deck, IReadOnlyList<YwpMstYoukai> master)
    {
        if (deck == null) return false;
        long[] members = [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId,
            deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
        var activeMembers = members.Where(id => id > 0).ToArray();
        return activeMembers.Length > 0 && activeMembers.All(id =>
        {
            var tribe = master.FirstOrDefault(yokai => yokai.YoukaiId == id)?.YoukaiKind;
            return stageId == Hidden35 ? tribe is 1 or 3 or 6 or 7 : tribe is 4 or 5;
        });
    }

    public static bool UnlockBossRoute(TableParser<YwpUserStage> stages, bool finishedWithFailian)
    {
        bool Cleared(long stageId) => stages.Items.Any(stage => stage.StageId == stageId && stage.StageStatus == 1);
        if (!finishedWithFailian || !Cleared(1016012) || !Cleared(Hidden35) || !Cleared(Hidden36) ||
            StageManager.GetStageIndex(stages, FirstBossRouteStage) >= 0)
            return false;

        StageManager.AddStage(stages, FirstBossRouteStage);
        return true;
    }

    public static void AppendToMasterCache(IDictionary<string, string> cache)
    {
        var village = JObject.Parse(cache["walnut_village"]);
        var revisions = new Dictionary<string, int>();
        foreach (var section in village.Properties().Where(p => p.Name.StartsWith("ywp_mst_", StringComparison.Ordinal)))
        {
            var master = JObject.Parse(cache[section.Name]);
            var additions = (JArray)section.Value["rows"]!;
            if (section.Value.Value<string>("key") is { } key)
            {
                var rows = (JArray)master["data"]!;
                var keys = additions.Select(row => row.Value<long>(key)).ToHashSet();
                foreach (var row in rows.Where(row => keys.Contains(row.Value<long>(key))).ToArray())
                    row.Remove();
                rows.Merge(additions);
                if (section.Name == "ywp_mst_map")
                {
                    rows.Single(row => row.Value<long>("mapId") == 1015)["nextMapId"] =
                        WalnerVillageAccess.IsEnabled ? WalnerVillageAccess.MapId : 0;
                }
            }
            else
            {
                var rows = additions.Values<string>().Select(row => row!).ToArray();
                int keyFields = section.Value.Value<int?>("keyFields") ?? 1;
                string Key(string row) => string.Join('|', row.Split('|').Take(keyFields));
                var keys = rows.Select(Key).ToHashSet();
                var masterRows = master.Value<string>("tableData")!
                    .Split('*', StringSplitOptions.RemoveEmptyEntries)
                    .Where(row => !keys.Contains(Key(row))).Concat(rows).ToList();
                if (section.Name == "ywp_mst_youkai")
                {
                    // The Medallium uses the order of the roster within each tribe.
                    var failian = rows.Single(row => Key(row) == Failian.ToString());
                    masterRows.Remove(failian);
                    int verygoodsir = masterRows.FindIndex(row => row.StartsWith("2344000|", StringComparison.Ordinal));
                    masterRows.Insert(verygoodsir, failian);
                }
                master["tableData"] = string.Join('*', masterRows);
            }

            int revision = section.Name switch
            {
                "ywp_mst_youkai" => MedalliumVersion,
                "ywp_mst_map" or "ywp_mst_youkai_boss" or "ywp_mst_version_resource" => TitleVersion,
                _ => MasterVersion,
            };
            int version = Math.Max(master.Value<int>("version"), revision);
            master["version"] = version;
            revisions.Add(section.Name, version);
            cache[section.Name] = master.ToString(Formatting.None);
        }

        var battles = JObject.Parse(cache["stage_data"]);
        battles.Merge(village["stage_data"], new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
        cache["stage_data"] = battles.ToString(Formatting.None);

        foreach (string name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = JObject.Parse(cache[name]);
            var rows = index.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries);
            index["tableData"] = string.Join('*', rows.Where(row => !revisions.ContainsKey(row.Split('|')[0]))
                .Concat(revisions.Select(entry => $"{entry.Key}|{entry.Value}")));
            index["version"] = Math.Max(index.Value<int>("version"), MedalliumVersion);
            cache[name] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(int.Parse(cache["mstVersionMaster"]), MedalliumVersion).ToString();
    }
}
