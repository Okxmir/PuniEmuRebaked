namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Christmas prize uplift, applied once to the final Y-Money amount.</summary>
internal static class ScrambleYMoney
{
    // The game stores only whole yen. Use integer arithmetic and round down
    // when an earned amount (e.g. a short capture) cannot be divided by four.
    public static int Boost(int amount) => checked((int)((long)amount * 5 / 4));

    public static ScrambleGrant Boost(ScrambleGrant grant) =>
        grant.Type == 3 ? grant with { Count = Boost(grant.Count) } : grant;

    public static ScrambleGrant Reward(int original) => Boost(new ScrambleGrant(3, 0, original));
}
