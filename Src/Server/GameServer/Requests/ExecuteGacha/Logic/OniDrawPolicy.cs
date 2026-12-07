namespace Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.Logic;

// The legacy master and the 32-bit client keep their existing single-price row.
// Only the classic and Oni Y-Money machines accept an explicit batch on WWRB.
public static class OniDrawPolicy
{
    public const int GachaId = 500055;
    public const int ClassicGachaId = 1001;
    public static int GetCount(int gachaId, int requestedCount, bool choice)
    {
        if (gachaId is not (GachaId or ClassicGachaId)) return 1;
        if (choice || requestedCount is not (0 or 1 or 10))
            throw new ArgumentException("Choose one or ten Y-Money draws.");
        return requestedCount == 10 ? 10 : 1;
    }
    public static int GetCost(int unitPrice, int count)
    {
        if (unitPrice < 0) throw new ArgumentException("Invalid draw price.");
        return checked(unitPrice * count);
    }
    public static bool IsFever(int percentage) => percentage >= 100;
    public static int AfterDraw(int percentage) => IsFever(percentage)
        ? 0 : Math.Min(100, Math.Max(0, percentage) + 20);
}
