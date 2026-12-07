using Newtonsoft.Json.Linq;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// UserEvent is a JSON-array protocol in the native client, even though this
/// server stores its rows in the legacy pipe-separated format. Never send the
/// storage string to ResponseUserEvent: it rejects non-array JSON values.
/// </summary>
public static class UserEventWire
{
    public static JArray FromStored(object? stored)
    {
        if (stored is JArray array) return FilterPaused((JArray)array.DeepClone());
        if (stored is null) return new JArray();
        string encoded = stored is JValue value ? value.Value<string>() ?? "" : stored.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(encoded)) return new JArray();
        if (encoded.TrimStart().StartsWith("[", StringComparison.Ordinal)) return FilterPaused(JArray.Parse(encoded));
        return FromRows(new TableParser<YwpUserEvent>(encoded).Items);
    }

    public static JArray FromRows(IEnumerable<YwpUserEvent> rows)
    {
        var cache = DataManager.Logic.DataManager.GameDataManager?.GamedataCache;
        JToken? masterRoot = cache != null && cache.TryGetValue("ywp_mst_event", out var raw) ? JToken.Parse(raw) : null;
        var masters = masterRoot as JArray ?? masterRoot?["data"] as JArray ?? new JArray();
        return FilterPaused(new JArray(rows.Select(row => new JObject
        {
            ["eventId"] = row.EventId,
            ["eventNo"] = row.EventNo,
            ["eventType"] = masters.FirstOrDefault(m => m.Value<long>("eventId") == row.EventId &&
                m.Value<int>("eventNo") == row.EventNo)?.Value<int>("eventType") ?? 0,
            ["generalIntValue1"] = row.GeneralIntValue1,
            ["generalIntValue2"] = row.GeneralIntValue2,
            ["generalIntValue3"] = row.GeneralIntValue3,
            ["generalIntValue4"] = row.GeneralIntValue4,
            ["generalIntValue5"] = row.GeneralIntValue5,
            ["chanceTimeSec"] = int.TryParse(row.ChanceTimeSec, out int seconds) ? seconds : 0,
            ["chanceTimeOpenFlg"] = int.TryParse(row.ChanceTimeOpenFlg, out int flag) ? flag : 0,
            ["generalStringValue1"] = row.GeneralStringValue1 ?? "",
            ["generalStringValue2"] = row.GeneralStringValue2 ?? "",
            ["generalStringValue3"] = row.GeneralStringValue3 ?? "",
            ["generalStringValue4"] = row.GeneralStringValue4 ?? "",
            ["generalStringValue5"] = row.GeneralStringValue5 ?? "",
            ["freeBattleCount"] = row.FreeBattleCount
        })));
    }

    private static JArray FilterPaused(JArray rows)
    {
        if (GlobalGlobuleEvent.IsPaused)
            foreach (var row in rows.Where(row => row.Value<long?>("eventId") == GlobalGlobuleCatalog.MapId).ToArray()) row.Remove();
        if (Scramble.ScrambleRuntimeFeature.IsPausedMap(3901))
            foreach (var row in rows.Where(row => row.Value<int?>("eventId") == 23).ToArray()) row.Remove();
        return rows;
    }
}
