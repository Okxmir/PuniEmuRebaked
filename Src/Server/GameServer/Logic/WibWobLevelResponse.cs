using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Data = Puniemu.Src.DataManager.Logic.DataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

internal static class WibWobLevelResponse
{
    private const string YoukaiTable = "ywp_user_youkai";
    private const int LevelColumn = 1;
    private const int LockColumn = 8;

    public static string Apply(string json)
    {
        if (!Data.IsWibWob || !json.Contains("\"" + YoukaiTable + "\"", StringComparison.Ordinal))
            return json;

        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
        var response = JObject.Load(reader);
        if (response[YoukaiTable] is not JValue { Type: JTokenType.String, Value: string table } || table.Length == 0)
            return json;

        bool changed = false;
        var rows = table.Split('*');
        string maxLevel = WibWobLevelTablePublication.MaxLevel.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < rows.Length; i++)
        {
            var columns = rows[i].Split('|', LockColumn + 2);
            if (columns.Length <= LockColumn || columns[LevelColumn] != maxLevel || columns[LockColumn] != "0")
                continue;

            // The Exporb menu assumes a lock exists and reads it before checking
            // the cap. The flag makes it use the current (terminal) lock at 50.
            // The status screen checks the real maximum first and still shows MAX.
            columns[LockColumn] = "1";
            rows[i] = string.Join('|', columns);
            changed = true;
        }

        if (!changed)
            return json;

        response[YoukaiTable] = string.Join('*', rows);
        return response.ToString(Formatting.None);
    }
}
