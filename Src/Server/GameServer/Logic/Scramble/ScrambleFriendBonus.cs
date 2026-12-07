using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed class ScrambleFriendBonus
{
    private readonly SortedDictionary<int, int> _values;
    public ScrambleFriendBonus(string json)
    {
        var rows = JObject.Parse(json)["data"] as JArray ?? throw new InvalidDataException("Missing friend bonus master.");
        _values = new(rows.OfType<JObject>().Where(r => r.Value<int>("friendBonusId") == 1)
            .ToDictionary(r => r.Value<int>("friendCnt"), r => r.Value<int>("bonusValue")));
        if (_values.Count != 30 || _values.Keys.Any(k => k is < 1 or > 30) || _values.Values.Any(v => v is < 0 or > 15))
            throw new InvalidDataException("Invalid Christmas friend bonuses.");
    }

    // Count only distinct actual friends returned for THIS stage by the server,
    // not a client-supplied count and not friends on other maps/stages.
    public int Presents(IEnumerable<string> visibleFriendUserIds)
    {
        int count = visibleFriendUserIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Take(30).Count();
        return count == 0 ? 0 : _values[count];
    }
}
