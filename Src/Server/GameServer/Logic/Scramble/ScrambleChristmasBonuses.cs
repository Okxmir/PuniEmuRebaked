using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScrambleAssistDefinition(long YoukaiId, int EventId, int EventNo,
    int EffectType, int EffectParam1, long GeneralParam1);

/// <summary>Christmas-only assists. The Yo-Cake character list is never imported.</summary>
public sealed class ScrambleChristmasBonuses
{
    private readonly ScrambleAssistDefinition[] _rows;

    public ScrambleChristmasBonuses(IEnumerable<ScrambleAssistDefinition> rows)
    {
        _rows = rows.Where(r => r.EventId == 23).ToArray();
        if (_rows.Any(r => r.YoukaiId <= 0 || r.EffectParam1 < 0 || r.EffectParam1 > 10000000 || r.EventNo is < 0 or > 5))
            throw new InvalidDataException("Invalid Christmas assist definition.");
    }

    public static ScrambleChristmasBonuses FromMaster(string json)
    {
        JToken token = JToken.Parse(json);
        return new((token is JArray ? token : token["data"])?.ToObject<ScrambleAssistDefinition[]>()
            ?? throw new InvalidDataException("Missing Christmas assist rows."));
    }

    private static List<(long Id, int Type, int Units)> DecemberDefinitions()
    {
        var next = new List<(long Id, int Type, int Units)> { (2531000, 2, 300000) };
        foreach (var (id, percent) in new[] { (9000086, 50), (2166010, 50), (9000085, 100) })
        {
            next.Add((id, 5, percent * 1000)); // battle contribution
            next.Add((id, 10, percent * 1000)); // contribution on capture
        }
        foreach (var (id, percent) in new[] { (9000084, 25), (2134020, 25), (2222000, 10), (2223000, 10), (2226000, 10), (2330000, 10),
                     (1431000, 20), (1501000, 20), (2935000, 10) })
            next.Add((id, 8, percent * 1000));
        foreach (var (id, percent) in new[] { (9000085, 25), (2221020, 25), (2225000, 10), (2329000, 10), (2224000, 10), (2331000, 10),
                     (1431000, 20), (1501000, 20), (2935000, 10) })
            next.Add((id, 9, percent * 1000));
        return next;
    }

    public static string DecemberMaster(string json)
    {
        var master = JObject.Parse(json);
        var rows = (JArray)master["data"]!;
        var templates = rows.OfType<JObject>().Where(r => r.Value<int>("eventId") == 23).ToArray();
        foreach (var old in templates) old.Remove();
        foreach (var entry in DecemberDefinitions().GroupBy(n => n.Id))
        foreach (var (effect, i) in entry.Select((row, i) => (row, i)))
        {
            var row = (JObject)templates.First(r => r.Value<int>("effectType") == effect.Type).DeepClone();
            row["youkaiId"] = effect.Id; row["idx"] = 700 + i; row["effectParam1"] = effect.Units;
            rows.Add(row);
        }
        master["version"] = ScrambleRuntimeMasters.Version;
        return master.ToString(Formatting.None);
    }

    public static string DecemberDisplayMaster(string json, ScrambleCalendar calendar)
    {
        string Stamp(long timestamp) => DateTimeOffset.FromUnixTimeSeconds(timestamp).ToOffset(TimeSpan.FromHours(9))
            .ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var master = JObject.Parse(json);
        var otherEvents = master.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries)
            .Where(r => r.Split('|').ElementAtOrDefault(1) != "23");
        var english = DecemberDefinitions().Where(e => e.Type != 10).GroupBy(e => e.Id).Select(entries =>
        {
            string description = string.Join('\n', entries.Select(e => e.Type switch
            {
                2 => "Breaks Present boxes more easily.",
                5 => $"+{e.Units / 1000}% Contribution in battles and captures.",
                8 => $"+{e.Units / 1000}% ATK when capturing.",
                9 => $"+{e.Units / 1000}% HP when capturing.",
                _ => throw new InvalidDataException("Invalid Scramble assist text.")
            }));
            return $"{entries.Key}|23|0|{Stamp(calendar.StartedAt)}|{Stamp(calendar.EndedAt - 1)}|{description}";
        });
        master["tableData"] = string.Join('*', otherEvents.Concat(english));
        master["version"] = ScrambleRuntimeMasters.Version;
        return master.ToString(Formatting.None);
    }

    public int BattleContributionUnits(IEnumerable<long> team, int round) =>
        checked(Members(team).Sum(id => Units(id, 5, round)));

    public int DamageUnits(long attacker, long enemy, int round) => Units(attacker, 1, round, enemy);
    public int PresentBoxDamageUnits(long attacker, int round) => Units(attacker, 2, round);

    public int ReducedEnemyAttack(int attack, long enemy, IEnumerable<long> team, int round)
    {
        int reduction = Math.Clamp(Members(team).Sum(id => Units(id, 25, round, enemy)), 0, 100000);
        return checked((int)((long)Math.Max(0, attack) * (100000 - reduction) / 100000));
    }

    public ScrambleExpeditionParameters ApplyExpeditionBonuses(ScrambleExpeditionParameters normal,
        IReadOnlyList<ScrambleRosterMember> members, int round)
    {
        Members(members.Select(m => m.Id));
        long hp = normal.Hp, attack = normal.Attack;
        foreach (var member in members)
        {
            // Native DeckScene adds the assist on THIS member's saved HP/ATK,
            // after ordinary deck/affinity/skill stats have been calculated.
            hp = checked(hp + (long)member.Hp * Units(member.Id, 9, round) / 100000);
            attack = checked(attack + (long)member.Attack * Units(member.Id, 8, round) / 100000);
        }
        return normal with { Hp = checked((int)hp), Attack = checked((int)attack),
            ContributionBonusUnits = checked(normal.ContributionBonusUnits + ExpeditionContributionUnits(members.Select(m => m.Id), round)) };
    }

    // US announcement in mHcINjrLTyA at 2:34 explicitly labels Koma Santa
    // "Contribution Bonus When Capturing". Type 10 is not an EXP bonus.
    public int ExpeditionContributionUnits(IEnumerable<long> team, int round) =>
        checked(Members(team).Sum(id => Units(id, 10, round)));

    private int Units(long id, int type, int round, long enemy = 0)
    {
        if (round is < 1 or > 5) throw new ScrambleException("Invalid bonus round.");
        return checked(_rows.Where(r => r.YoukaiId == id && r.EffectType == type &&
                    (r.EventNo == 0 || r.EventNo == round) && (r.GeneralParam1 == 0 || r.GeneralParam1 == enemy))
            .GroupBy(r => r.GeneralParam1)
            .Sum(group => group.OrderByDescending(r => r.EventNo).First().EffectParam1));
    }

    private static long[] Members(IEnumerable<long> team)
    {
        long[] ids = team.Distinct().ToArray();
        if (ids.Length > 5 || ids.Any(id => id <= 0)) throw new ScrambleException("Invalid bonus team.");
        return ids;
    }
}
