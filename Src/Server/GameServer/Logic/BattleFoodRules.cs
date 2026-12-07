namespace Puniemu.Src.Server.GameServer.Logic;

public static class BattleFoodRules
{
    public static bool UsesServerRefusal(long stageId) =>
        stageId == TerrorEventData.ZombieNightSecretStageId ||
        (OrcanosMLairData.IsLairStage(stageId) && stageId != OrcanosMLairData.LastStageId);

    public static bool RefusesFood(long enemyId)
    {
        // These custom enemy IDs contain the stage ID followed by a two-digit slot.
        long stageId = enemyId / 100;
        return UsesServerRefusal(stageId) &&
            StageDataResolver.Resolve(stageId)?.Enemy?.Any(enemy =>
                enemy.EnemyId == enemyId && enemy.BefriendDisabled) == true;
    }
}
