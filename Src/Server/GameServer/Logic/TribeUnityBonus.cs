namespace Puniemu.Src.Server.GameServer.Logic;

public static class TribeUnityBonus
{
    private const int RaiseTribeEffectType = 3;
    private const int AllTribes = 99;
    private static readonly Lazy<Definitions> Master = new(LoadDefinitions);

    public static IReadOnlyDictionary<long, int> GetPercentages(
        IEnumerable<long> team, string? userBonusEffects)
    {
        var definitions = Master.Value;
        var members = team.Distinct()
            .Where(definitions.Tribes.ContainsKey).ToArray();
        var percentages = members.GroupBy(id => definitions.Tribes[id])
            .ToDictionary(group => group.Key, group => group.Count() switch
            {
                2 => 10,
                3 => 20,
                4 => 25,
                5 => 30,
                _ => 0
            });
        var levels = new Dictionary<long, int>();
        foreach (string row in (userBonusEffects ?? string.Empty)
                     .Split('*', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = row.Split('|');
            if (fields.Length >= 2 && long.TryParse(fields[0], out long id)
                && int.TryParse(fields[1], out int level))
                levels.TryAdd(id, level);
        }

        foreach (long id in members)
        {
            if (!levels.TryGetValue(id, out int level)
                || !definitions.Effects.TryGetValue(id, out int effectId)
                || !definitions.Levels.TryGetValue((id, effectId, level), out var effect))
                continue;

            // The native deck menu adds percentage points only to an active
            // tribe combination. A single member never gains a tribe bonus.
            foreach (int tribe in percentages.Keys.ToArray())
                if (percentages[tribe] > 0
                    && (effect.Target == AllTribes || tribe == definitions.Tribes[id]))
                    percentages[tribe] += effect.Percent;
        }

        return members.ToDictionary(id => id, id => percentages[definitions.Tribes[id]]);
    }

    public static int Apply(int value, int percentage) =>
        value + (int)((long)value * percentage / 100);

    private static Definitions LoadDefinitions()
    {
        var gameData = DataManager.Logic.DataManager.GameDataManager;
        string[][] Rows(string name) => gameData.GetTableStringFromJson(name)
            .Split('*', StringSplitOptions.RemoveEmptyEntries).Select(row => row.Split('|')).ToArray();
        var tribes = Rows("ywp_mst_youkai")
            .Where(fields => fields.Length > 4)
            .ToDictionary(fields => long.Parse(fields[0]), fields => int.Parse(fields[4]));
        var effects = Rows("ywp_mst_youkai_bonus_effect")
            .Where(fields => fields.Length > 3 && fields[3] == RaiseTribeEffectType.ToString())
            .GroupBy(fields => long.Parse(fields[0]))
            .ToDictionary(group => group.Key, group => int.Parse(group.First()[1]));
        var levels = Rows("ywp_mst_youkai_bonus_effect_level")
            .Where(fields => fields.Length > 5 && effects.ContainsKey(long.Parse(fields[0])))
            .ToDictionary(fields => (long.Parse(fields[0]), int.Parse(fields[1]), int.Parse(fields[2])),
                fields => (Percent: int.Parse(fields[4]), Target: int.Parse(fields[5])));
        return new Definitions(tribes, effects, levels);
    }

    private sealed record Definitions(
        Dictionary<long, int> Tribes,
        Dictionary<long, int> Effects,
        Dictionary<(long YoukaiId, int EffectId, int Level), (int Percent, int Target)> Levels);
}
