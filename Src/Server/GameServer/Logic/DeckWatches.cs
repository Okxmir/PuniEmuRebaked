using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.TableParser.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class DeckWatches
{
    // Validate before mutation. An omitted/zero deck means the active team.
    public static bool TryEquip(List<YwpUserYoukaiDeck> decks, List<YwpUserWatch> watches,
        YwpUserData user, long deckId, int watchId)
    {
        var target = deckId == 0
            ? decks.FirstOrDefault(d => d.Unk2 != 0) ?? decks.FirstOrDefault()
            : decks.FirstOrDefault(d => d.Unk1 == deckId);
        if (target == null || !watches.Any(w => w.WatchID == watchId && w.WatchStatus == (int)WatchStatus.Unlocked))
            return false;
        target.WatchId = watchId;
        SyncActive(decks, watches, user);
        return true;
    }

    public static void SyncActive(List<YwpUserYoukaiDeck> decks, List<YwpUserWatch> watches, YwpUserData user)
    {
        var active = decks.FirstOrDefault(d => d.Unk2 != 0) ?? decks.FirstOrDefault();
        if (active == null || !watches.Any(w => w.WatchID == active.WatchId && w.WatchStatus == (int)WatchStatus.Unlocked)) return;
        user.EquipWatchID = checked((int)active.WatchId);
        foreach (var watch in watches) watch.EquipFlag = watch.WatchID == active.WatchId ? 1 : 0;
    }
}
