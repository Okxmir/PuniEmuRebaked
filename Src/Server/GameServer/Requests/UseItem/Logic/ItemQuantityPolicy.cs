namespace Puniemu.Src.Server.GameServer.Requests.UseItem.Logic;

public static class ItemQuantityPolicy
{
    public static int ExperienceGain(int count, int owned, int perItem, long remaining)
    {
        if (count < 1 || count > owned)
            throw new InvalidOperationException("Not enough items or invalid quantity.");
        if (perItem <= 0)
            throw new InvalidOperationException("Invalid item experience.");
        if (remaining <= 0)
            throw new InvalidOperationException("This Yo-kai has reached its level limit.");
        long usefulCount = 1 + (remaining - 1) / perItem;
        if (count > usefulCount)
            throw new InvalidOperationException("Fewer items are needed to reach the level limit.");
        long gain = (long)count * perItem;
        if (gain > int.MaxValue)
            throw new InvalidOperationException("Invalid quantity.");
        return (int)gain;
    }
}
