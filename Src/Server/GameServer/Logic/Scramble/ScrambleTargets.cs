namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Tribes are drawn by the server and stay fixed until a successful expedition returns.</summary>
public static class ScrambleTargets
{
    public static IReadOnlyList<int> UnlockedStageIds(ScrambleSave source)
    {
        var result = new List<int>();
        foreach (var pair in source.Rounds)
        {
            int map = 3901 + (pair.Key - 1) * 3 + pair.Value.Team - 1;
            foreach (int point in source.TargetTribes.Keys.Where(id => id / 1000 == map && id % 1000 is >= 25 and <= 28))
                if (pair.Value.ClearedStages.Contains(map * 1000 + (point % 2 == 1 ? 23 : 24))) result.Add(point);
        }
        return result;
    }

    public static ScrambleSave Ensure(ScrambleSave source, IEnumerable<int> unlockedPoints, Func<int> drawTribe)
    {
        var save = source.Copy();
        foreach (int point in unlockedPoints.Distinct())
        {
            ValidatePoint(point);
            if (!save.TargetTribes.ContainsKey(point)) save.TargetTribes.Add(point, Draw(drawTribe));
        }
        return save;
    }

    public static ScrambleSave AfterClaim(ScrambleMutation<ScrambleExpedition> claim, Func<int> drawTribe)
    {
        var save = claim.Save.Copy();
        // A repeated claim must not reroll the target. The tribe change and the
        // inventory receipt are committed in the same account-row transaction.
        if (!claim.Replay) save.TargetTribes[claim.Value.PointId] = Draw(drawTribe);
        return save;
    }

    public static int Get(ScrambleSave save, int point)
    {
        ValidatePoint(point);
        if (!save.TargetTribes.TryGetValue(point, out int tribe) || tribe is < 1 or > 8)
            throw new ScrambleException("This expedition target has not been unlocked.");
        return tribe;
    }

    private static int Draw(Func<int> draw)
    {
        int tribe = draw();
        // The original eight ordinary tribes, excluding bosses/legendary tags
        // and the later Wicked tribe from randomly generated capture targets.
        if (tribe is < 1 or > 8) throw new ScrambleException("Invalid expedition target tribe.");
        return tribe;
    }

    private static void ValidatePoint(int point)
    {
        if (!ScrambleStageCatalog.IsMap(point / 1000) || point % 1000 is < 25 or > 28)
            throw new ScrambleException("Invalid Christmas expedition target.");
    }
}
