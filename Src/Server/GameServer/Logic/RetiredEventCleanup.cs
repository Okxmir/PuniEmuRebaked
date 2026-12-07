using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class RetiredEventCleanup
{
    public static async Task ApplyAsync(string gdkey, TableParser<YwpUserEvent> events)
    {
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        if (account?.YwpUserTables != null && CleanTables(account.YwpUserTables))
            account.IsDirty = true;
        events.Items.RemoveAll(row => row.EventId == 3 || HalloweenRetirement.IsEvent(row.EventId));
    }

    public static bool CleanTables(IDictionary<string, object?> tables)
    {
        bool changed = HalloweenRetirement.CleanTables(tables);
        changed |= tables.Remove("server_befriend_boss_progress_v1");
        foreach (var name in new[] { "ywp_user_event", "ywp_user_event_point", "ywp_user_event_point_trade",
                     "ywp_user_event_condition", "ywp_user_event_ranking_reward", "ywp_user_event_tutorial" })
            changed |= FilterRows(tables, name, row => row.Value<long?>("eventId") == 3,
                row => row.Split('|')[0] == "3");
        changed |= FilterRows(tables, "ywp_user_mission",
            row => row.Value<int?>("missionId") is >= 975001 and <= 975026,
            row => row.Split('|') is var fields && fields.Length > 1 &&
                int.TryParse(fields[1], out int id) && id is >= 975001 and <= 975026);
        changed |= FilterRows(tables, "ywp_user_present_box_list",
            row => row.Value<int?>("distItemCnt") == 0 && row.Value<string>("distItemName") == "Boss Rush link code" &&
                row.Value<string>("bodyText")?.StartsWith("Boss Rush Discord link\n", StringComparison.Ordinal) == true);
        if (tables.TryGetValue("server_active_battle_sessions_v2", out var stored) && AsJson(stored) is JObject sessions &&
            sessions["sessions"] is JArray active)
        {
            bool removed = false;
            foreach (var session in active.OfType<JObject>()) removed |= session.Remove("bossRushStamp");
            if (removed)
            {
                tables["server_active_battle_sessions_v2"] = stored is string ? sessions.ToString(Formatting.None) : sessions;
                changed = true;
            }
        }
        return changed;
    }

    private static bool FilterRows(IDictionary<string, object?> tables, string name,
        Func<JObject, bool> remove, Func<string, bool>? removeEncoded = null)
    {
        if (!tables.TryGetValue(name, out var stored) || stored == null) return false;
        string? encoded = stored is string text ? text : (stored as JValue)?.Value as string;
        if (encoded != null && !encoded.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            if (removeEncoded == null) return false;
            var rows = encoded.Split('*');
            var kept = rows.Where(row => !removeEncoded(row)).ToArray();
            if (kept.Length == rows.Length) return false;
            tables[name] = string.Join('*', kept);
            return true;
        }
        if (AsJson(stored) is not JArray array) return false;
        var filtered = array.Where(row => row is not JObject obj || !remove(obj)).ToArray();
        if (filtered.Length == array.Count) return false;
        var result = new JArray(filtered);
        tables[name] = encoded != null ? result.ToString(Formatting.None) : result;
        return true;
    }

    private static JToken? AsJson(object? stored)
    {
        try
        {
            if (stored is JValue { Type: JTokenType.String } value) return JToken.Parse(value.Value<string>()!);
            return stored is string text ? JToken.Parse(text) : stored == null ? null : JToken.FromObject(stored);
        }
        catch (JsonException) { return null; }
    }
}
