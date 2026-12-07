using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>
/// Reads the actual compatibility and Soultimate bonus tables used by APK64.
/// No named event Yo-kai bonuses are added here. Base stats include ordinary
/// tribe unity and the selected owned watch, calculated by the host.
/// </summary>
public sealed class ScrambleExpeditionCalculator
{
    private readonly Dictionary<(int Tribe, int Target), int> _compatibility;
    private readonly Dictionary<(int Type, int Rank), (int Hp, int Attack)> _affinity;
    private readonly Dictionary<(int Group, int Rank, int Level), (int Hp, int Attack)> _skill;

    public ScrambleExpeditionCalculator(string compatibility, string affinity, string skill)
    {
        _compatibility = Rows(compatibility, 3).ToDictionary(r => (r[0], r[1]), r => r[2]);
        _affinity = Rows(affinity, 5).Where(r => r[0] == 1)
            .ToDictionary(r => (r[1], r[2]), r => (r[3], r[4]));
        _skill = Rows(skill, 5).ToDictionary(r => (r[0], r[1], r[2]), r => (r[3], r[4]));
    }

    public ScrambleExpeditionParameters Calculate(IReadOnlyList<ScrambleRosterMember> members,
        int targetTribe, int skillGroup, int baseHp, int baseAttack)
    {
        if (members.Count is < 1 or > 5 || members.Select(m => m.Id).Distinct().Count() != members.Count ||
            targetTribe is < 1 or > 11 || baseHp < 0 || baseAttack < 0)
            throw new ScrambleException("Invalid expedition roster.");
        long hp = baseHp, attack = baseAttack;
        foreach (var member in members)
        {
            if (member.Rank is < 1 or > 7 || member.SkillLevel is < 1 or > 7 || member.Tribe is < 1 or > 11)
                throw new ScrambleException("No expedition bonus definition exists for this Yo-kai.");
            if (!_skill.TryGetValue((skillGroup, member.Rank, member.SkillLevel), out var soul))
                throw new ScrambleException("Missing Soultimate bonus definition.");
            hp += soul.Hp;
            attack += soul.Attack;
            if (_compatibility.TryGetValue((member.Tribe, targetTribe), out int compatibilityType))
            {
                if (!_affinity.TryGetValue((compatibilityType, member.Rank), out var affinityBonus))
                    throw new ScrambleException("Missing expedition affinity definition.");
                hp += affinityBonus.Hp;
                attack += affinityBonus.Attack;
            }
        }
        return new(checked((int)Math.Max(0, hp)), checked((int)Math.Max(0, attack)));
    }

    public static ScramblePoint ReadChristmasPoint(string packedRow, int targetTribe)
    {
        string[] fields = packedRow.Split('|');
        if (fields.Length < 17) throw new ScrambleException("Incomplete capture stage definition.");
        int Number(int column) => int.Parse(fields[column], CultureInfo.InvariantCulture);
        int id = Number(0), stageId = Number(1), eventId = Number(2), round = Number(3);
        int map = id / 1000, slot = id % 1000;
        if (eventId != 23 || round is < 1 or > 5 || id != stageId || slot is < 25 or > 28 ||
            map < 3901 + (round - 1) * 3 || map > 3903 + (round - 1) * 3)
            throw new ScrambleException("This is not a Christmas expedition stage.");
        int team = map - 3901 - (round - 1) * 3 + 1;
        int targetTeam = Number(12) - 94 - (round - 1) * 3 + 1;
        if (targetTeam is < 1 or > 3 || targetTeam == team)
            throw new ScrambleException("Invalid opposing Christmas team.");
        return new(id, round, team, targetTeam, map * 1000 + (slot % 2 == 1 ? 23 : 24),
            slot >= 27, targetTribe, Number(14), Number(15), Number(13));
    }

    private static IEnumerable<int[]> Rows(string table, int columns)
    {
        foreach (string line in table.Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split('|');
            if (fields.Length != columns) throw new InvalidDataException("Invalid expedition master row.");
            yield return fields.Select(f => int.Parse(f, CultureInfo.InvariantCulture)).ToArray();
        }
    }
}
