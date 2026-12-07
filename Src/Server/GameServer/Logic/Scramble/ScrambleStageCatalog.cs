using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScrambleStageDefinition(int StageId, int Round, int Team, int StageType,
    long[] Enemies, long[] InvasionEnemies, int InvaderSummaryId, int DefenseContribution,
    int NextStageId, int HiddenStageId, int BlockType, int BlockLimit, int ConcurrentBlocks, long RareEnemyId = 0);

/// <summary>
/// Christmas stage definitions from the shipped international masters. Enemy-set
/// lottery rows are not complete enemy formations: their first parameter reference
/// must not discard the second/third enemy or the separate invasion formation.
/// </summary>
public sealed class ScrambleStageCatalog
{
    private readonly Dictionary<int, ScrambleStageDefinition> _stages;
    private readonly HashSet<long> _komaSantaEnemies;
    public IReadOnlyCollection<ScrambleStageDefinition> Stages => _stages.Values;

    public ScrambleStageCatalog(string stagesJson, string enemiesJson, string assistsJson, string conditionsJson)
    {
        var stages = Rows(stagesJson).Where(r => IsMap(r.Value<int>("mapId"))).ToArray();
        var assists = Rows(assistsJson).Where(r => r.Value<int>("eventId") == 23)
            .ToDictionary(r => r.Value<int>("stageId"));
        string packed = JObject.Parse(enemiesJson).Value<string>("tableData")
            ?? throw new InvalidDataException("Missing enemy parameters.");
        var enemyRows = packed.Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|')).ToArray();
        _komaSantaEnemies = enemyRows.Where(r => r[1] == "9000085").Select(r => long.Parse(r[0], CultureInfo.InvariantCulture)).ToHashSet();
        var enemies = enemyRows.Select(r => long.Parse(r[0], CultureInfo.InvariantCulture))
            .Where(id => IsMap((int)(id / 100000))).ToLookup(id => (int)(id / 100));
        // Original rare parameters use 9 + four-digit map + two-digit stage +
        // two-digit enemy position. They are not part of the normal 3901... IDs.
        var rares = enemyRows.Where(r => r[1] == "2199010").Select(r => long.Parse(r[0], CultureInfo.InvariantCulture))
            .Where(id => id >= 900000000 && IsMap((int)((id - 900000000) / 10000)))
            .ToDictionary(id => checked((int)((id - 900000000) / 10000 * 1000 + id % 10000 / 100)));
        var conditions = Rows(conditionsJson).ToLookup(c => c.Value<int>("conditionId") / 10);
        _stages = new();
        foreach (var master in stages)
        {
            int id = master.Value<int>("stageId"), map = id / 1000, slot = id % 1000;
            if (slot is >= 25 and <= 28) continue; // Native Capture/Plunder menu, never a battle.
            if (slot is not (>= 1 and <= 24 or 29 or 30) || !assists.TryGetValue(id, out var assist))
                throw new InvalidDataException($"Incomplete Christmas combat {id}.");
            int round = (map - 3901) / 3 + 1, team = (map - 3901) % 3 + 1;
            long[] normal = enemies[id].Where(e => e % 100 is >= 1 and <= 3).Order().ToArray();
            long[] invasion = enemies[id].Where(e => e % 100 is >= 21 and <= 23).Order().ToArray();
            int invadingSummary = assist.Value<int>("generalIntParam2");
            if (normal.Length is < 1 or > 3 ||
                (invasion.Length == 0) != (invadingSummary == 0) || invasion.Length > 3 ||
                (invadingSummary != 0 && (invadingSummary < 94 + (round - 1) * 3 ||
                 invadingSummary > 96 + (round - 1) * 3 || invadingSummary == 94 + (round - 1) * 3 + team - 1)))
                throw new InvalidDataException($"Invalid Christmas enemy formation {id}.");
            int[] hiddenOrigins = stages.Where(s => s.Value<int>("mapId") == map &&
                    !string.IsNullOrEmpty(s.Value<string>("hideStageRelationCode")))
                .Select(s => s.Value<int>("stageId")).Order().ToArray();
            int originIndex = Array.IndexOf(hiddenOrigins, id);
            int hidden = originIndex < 0 ? 0 : map * 1000 + 29 + originIndex;
            if (hiddenOrigins.Length != 2 || (hidden != 0 &&
                !conditions[id].Any(c => c.Value<int>("conditionId") % 10 >= 4)))
                throw new InvalidDataException($"Missing Christmas hidden route {id}.");
            long rare = rares.GetValueOrDefault(id);
            if ((slot <= 24) != (rare != 0) || rare != 0 && rare % 100 is not (2 or 3))
                throw new InvalidDataException($"Missing Christmas rare encounter parameters {id}.");
            _stages.Add(id, new(id, round, team, master.Value<int>("stageType"), normal, invasion,
                invadingSummary, assist.Value<int>("generalIntParam3"),
                slot < 24 ? id + 1 : 0, hidden, assist.Value<int>("spBlockType"),
                assist.Value<int>("spBlockLimit"), assist.Value<int>("normalConcurrentSpBlockCount"), rare));
        }
        if (_stages.Count != 390 || stages.Length != 450 || rares.Count != 360)
            throw new InvalidDataException("The Christmas master must contain 390 combats and 60 expedition stages.");
    }

    public ScrambleStageDefinition Get(int stageId) => _stages.TryGetValue(stageId, out var stage)
        ? stage : throw new ScrambleException("This is not a Christmas combat stage.");

    public ScrambleStageDefinition RequireAccessible(int stageId, ScrambleSave save, ScramblePhase phase, long now)
    {
        var stage = Get(stageId);
        if (!phase.IsOpen || now < phase.StartAt || now >= phase.EndAt || stage.Round != phase.Round ||
            !save.Rounds.TryGetValue(phase.Round, out var round) || round.Team != stage.Team)
            throw new ScrambleException("Choose your team for the current Scramble round first.");
        int slot = stageId % 1000;
        if (slot is 29 or 30 ? !round.HiddenStages.Contains(stageId) :
            slot > 1 && !round.ClearedStages.Contains(stageId - 1))
            throw new ScrambleException("This Christmas stage is locked.");
        return stage;
    }

    public static bool IsMap(int mapId) => mapId is >= 3901 and <= 3915;
    public bool IsChristmasNightMatch(IEnumerable<long> enemies, IReadOnlyList<long> team) =>
        enemies.Any(_komaSantaEnemies.Contains) && team.Contains(ScrambleDecemberMissions.Komasan) &&
        team.Contains(ScrambleDecemberMissions.Komajiro) && team.Contains(ScrambleDecemberMissions.Jibanyan);
    public static bool IsStage(int stageId) => IsMap(stageId / 1000);
    private static IEnumerable<JObject> Rows(string json) => (JObject.Parse(json)["data"] as JArray
        ?? throw new InvalidDataException("Missing international master rows.")).OfType<JObject>();
}
