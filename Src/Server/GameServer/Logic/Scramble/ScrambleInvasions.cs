namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>One chance to announce a new defense after a completed eligible battle.</summary>
public static class ScrambleInvasions
{
    private static bool CanInvade(ScrambleStageDefinition stage) =>
        stage.StageId % 1000 is >= 7 and <= 22 && stage.InvasionEnemies.Length > 0;

    /// <summary>Updates the detached result and returns the stage to announce on the map.</summary>
    public static int? AfterBattle(ScrambleSave before, ScrambleMutation<ScrambleBattleResult> result,
        ScrambleBattle battle, long now, bool won, ScrambleStageCatalog stages, Func<bool> roll, Func<int, int> choose)
    {
        if (!won || result.Replay || now >= battle.RoundEndAt || !CanInvade(stages.Get(battle.StageId))) return null;

        var old = before.Rounds[battle.Round];
        var current = result.Save.Rounds[battle.Round];
        // A defeated invasion must clear its wire marker even when the new
        // roll fails or selects a different stage. Other defenses remain up.
        if (result.Value.Defense) current.StageInvasions[battle.StageId] = false;

        // Use the pre-clear unlocks: beating stage 15 for the first time
        // cannot pick stage 16 until the next fight. Existing active defenses
        // are not candidates for a new one.
        int[] candidates = stages.Stages.Where(s => s.Round == battle.Round && s.Team == battle.Team &&
                CanInvade(s) && old.ClearedStages.Contains(s.StageId - 1) &&
                // A successful defense must visibly end, even if this fight
                // also triggers a fresh invasion on another open stage.
                (!result.Value.Defense || s.StageId != battle.StageId) &&
                !current.StageInvasions.GetValueOrDefault(s.StageId))
            .Select(s => s.StageId).Order().ToArray();
        if (candidates.Length == 0 || !roll()) return null;
        int index = choose(candidates.Length);
        if ((uint)index >= (uint)candidates.Length) throw new InvalidDataException("Invalid Christmas defense draw.");
        int target = candidates[index];
        current.StageInvasions[target] = true;
        return target;
    }
}
