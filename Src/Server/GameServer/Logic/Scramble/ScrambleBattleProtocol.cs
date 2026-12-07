using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Native gameStart/gameEnd field meanings, decoded from the current APK64.</summary>
public static class ScrambleBattleProtocol
{
    public const int EventFlag = 3;
    // PuzzleEventManager::checkTeamEvent @0x3980164 tests the GameStart
    // response's battleType (ProtocolGameStart+0x78), NOT eventFlg. Sending
    // normal/defense as battleType=0/1 selects the generic point event: the
    // client then omits eventTeamPoint/eventSubPoint and shows a zero result.
    public static int BattleType(ScrambleBattle battle) => 3;

    // PuzzleResultSangokuSprite::createSprite @0x3d1c828 reads eventStatus
    // (ProtocolGameStart+0x80): 1 retains the defense contribution material.
    public static int EventStatus(ScrambleBattle battle) => battle.InvaderSummaryId == 0 ? 0 : 1;

    public static string PointMaterial(ScrambleBattle battle) => string.Create(CultureInfo.InvariantCulture,
        $"10|{(battle.InvaderSummaryId == 0 ? 0 : battle.DefenseContribution)}|0");

    public static int ReadCollectedPresents(ScrambleBattle battle, int eventPoint, int eventSubPoint, int eventTeamPoint)
    {
        // PuzzleScene::exeProtocolGameEnd @0x3b36c1c clears eventPoint,
        // sends final contribution as eventSubPoint, and sends presents
        // (including the friend bonus) as eventTeamPoint. Contribution telemetry
        // is deliberately not verified for this event at the operator's request.
        // ApplyFinishAsync recalculates it using the frozen server bonuses;
        // eventPoint/eventSubPoint never become direct wallet or ranking grants.
        // Normalize the present count only to the representable integer range,
        // without rejecting the battle or counting the friend bonus twice.
        return (int)Math.Clamp((long)eventTeamPoint - battle.FriendBonus, 0L, battle.MaximumPresents);
    }
}
