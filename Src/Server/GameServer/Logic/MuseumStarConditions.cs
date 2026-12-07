using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Use the native combat counters that correspond to the museum's star objectives.</summary>
internal static class MuseumStarConditions
{
    internal static bool AppliesTo(long stageId) =>
        stageId is >= MuseumMapData.FirstStageId and <= MuseumMapData.SecondSecretStageId;

    internal static bool IsMet(StageConditionItem condition, GameEndRequest battle, YwpUserStage stage,
        int continueCount, IReadOnlyCollection<long>? teamAtStart)
    {
        long goal = condition.ConditionVal1;
        var results = battle.UserYoukaiResultList ?? [];
        // Normal battles record the selected deck at GameStart. Older sessions can
        // lack this snapshot, in which case the game-end list is the only source.
        bool hasDeck = teamAtStart is { Count: > 0 };
        var team = hasDeck ? teamAtStart! : results.Select(x => x.YoukaiId).ToArray();
        switch (condition.ConditionType)
        {
            case ConditionType.UsedYoukai:
                return team.Contains(goal);
            case ConditionType.MinLinkSize:
                return battle.LinkSizeMax >= goal ||
                    results.Any(x => team.Contains(x.YoukaiId) && x.LinkSizeMax >= goal);
            case ConditionType.MinSize:
                return battle.EraseSizeMax >= goal ||
                    results.Any(x => team.Contains(x.YoukaiId) && x.EraseSizeMax >= goal);
            case ConditionType.MinCombo:
                return battle.ComboMax >= goal || RecordedMissingCombo(battle, team, goal);
            case ConditionType.FinishWithSoult:
                return FinishWithSoultimate(battle.EnemyYoukaiResultList);
            default:
                return ConditionManager.ComputeStageCondition(condition.ConditionType, battle, stage,
                    goal, condition.ConditionVal2, condition.ConditionVal3, continueCount);
        }
    }

    private static bool RecordedMissingCombo(GameEndRequest battle, IReadOnlyCollection<long> team, long goal)
    {
        // libSGF saves comboMax before incrementing the running counter. Only
        // recover the missing count when the attack log actually recorded it.
        if (battle.ComboMax < 0 || (long)battle.ComboMax + 1 != goal ||
            !ScoreAttackAntiCheat.TryDecodeScoreLog(battle.ScoreLog, out var entries, out _))
            return false;
        return entries.All(entry => entry.Combo <= goal &&
                   (entry.YoukaiId == 0 || team.Contains(entry.YoukaiId))) &&
               entries.Any(entry => entry.Combo == goal);
    }

    private static bool FinishWithSoultimate(List<EnemyYoukaiResultList>? enemies)
    {
        if (enemies is not { Count: > 0 })
            return false;

        int finalOrder = enemies.Max(x => x.DeadEndOrder);
        // The last knockout, not the last element in the list, decides the
        // star. The native game uses 0 for an ordinary hit and -1 for an
        // unattributed hit. A positive type is the attacking Yo-kai's ID.
        return finalOrder > 0 && enemies.Where(x => x.DeadEndOrder == finalOrder)
            .All(x => x.DeadEndType > 0);
    }
}
