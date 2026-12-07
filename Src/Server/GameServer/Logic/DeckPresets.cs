using Puniemu.Src.TableParser.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

// IDs match ywp_mst_deck. Keep the active team first for legacy battle handlers.
public static class DeckPresets
{
    public static readonly long[] SlotIds = [1,10001,10002,10003,10004,10005,10006,10007,10008,10009];
    public static bool EnsureSlots(List<YwpUserYoukaiDeck> decks)
    {
        if (decks.Count == 0) return false;
        bool changed = false;
        var active = decks.FirstOrDefault(d => d.Unk2 != 0) ?? decks[0];
        foreach (long id in SlotIds)
        {
            if (decks.Any(d => d.Unk1 == id)) continue;
            decks.Add(new YwpUserYoukaiDeck {
                Unk1 = id, MiddleYoukaiId = active.MiddleYoukaiId,
                MiddleLeftYoukaiId = active.MiddleLeftYoukaiId,
                MiddleRightYoukaiId = active.MiddleRightYoukaiId,
                FarLeftYoukaiId = active.FarLeftYoukaiId,
                FarRightYoukaiId = active.FarRightYoukaiId,
                Unk2 = 0, WatchId = active.WatchId
            });
            changed = true;
        }
        foreach (var deck in decks)
        {
            int flag = ReferenceEquals(deck, active) ? 1 : 0;
            if (deck.Unk2 != flag) { deck.Unk2 = flag; changed = true; }
        }
        if (!ReferenceEquals(decks[0], active))
        { decks.Remove(active); decks.Insert(0, active); changed = true; }
        return changed;
    }

    // Activate a saved team without rewriting any of its members or its watch.
    public static bool TryActivate(List<YwpUserYoukaiDeck> decks, long activeId, ISet<long> owned)
    {
        if (!SlotIds.Contains(activeId) || decks.Select(d => d.Unk1).Distinct().Count() != decks.Count)
            return false;
        var selected = decks.SingleOrDefault(d => d.Unk1 == activeId);
        if (selected == null || selected.MiddleYoukaiId == 0) return false;
        long[] members = [selected.MiddleYoukaiId, selected.MiddleLeftYoukaiId,
            selected.MiddleRightYoukaiId, selected.FarLeftYoukaiId, selected.FarRightYoukaiId];
        var present = members.Where(y => y != 0).ToArray();
        if (present.Any(y => !owned.Contains(y)) || present.Distinct().Count() != present.Length)
            return false;
        foreach (var deck in decks) deck.Unk2 = ReferenceEquals(deck, selected) ? 1 : 0;
        decks.Remove(selected); decks.Insert(0, selected);
        return true;
    }

    // Validate everything before mutating. Zero is an empty position.
    public static bool TryApply(List<YwpUserYoukaiDeck> decks, long activeId,
        IReadOnlyList<(long DeckId, long YoukaiId)> entries, ISet<long> owned) =>
        TryApply(decks, activeId, entries, owned, out _);

    public static bool TryApply(List<YwpUserYoukaiDeck> decks, long activeId,
        IReadOnlyList<(long DeckId, long YoukaiId)> entries, ISet<long> owned,
        out string error)
    {
        error = "";
        if (entries.Count == 0 || entries.Count > SlotIds.Length * 5)
        { error = "Invalid preset list size. Close and reopen the team screen."; return false; }
        if (decks.Select(d => d.Unk1).Distinct().Count() != decks.Count)
        { error = "Saved presets contain duplicate team IDs. Please contact the server administrator."; return false; }
        var groups = entries.GroupBy(e => e.DeckId).ToDictionary(g => g.Key, g => g.Select(e => e.YoukaiId).ToArray());
        if (!groups.TryGetValue(activeId, out var selected))
        { error = $"Selected team ({activeId}) is missing from the preset request. Close and reopen the team screen."; return false; }
        foreach (var (id, members) in groups)
        {
            string team = $"Team {Array.IndexOf(SlotIds, id) + 1}";
            if (!SlotIds.Contains(id) || !decks.Any(d => d.Unk1 == id))
            { error = $"Unknown preset ID: {id}. Close and reopen the team screen."; return false; }
            if (members.Length != 5)
            { error = $"{team}: expected 5 positions, received {members.Length}."; return false; }
            foreach (long youkai in members)
                if (youkai != 0 && !owned.Contains(youkai))
                { error = $"{team}: Yo-kai {youkai} is not in your inventory. Replace it in this preset."; return false; }
            if (members.Where(y => y != 0).Distinct().Count() != members.Count(y => y != 0))
            { error = $"{team}: the same Yo-kai appears more than once."; return false; }
        }
        if (selected[0] == 0)
        { error = $"Team {Array.IndexOf(SlotIds, activeId) + 1}: select a Yo-kai for the centre position."; return false; }
        foreach (var (id, members) in groups)
        {
            var deck = decks.Single(d => d.Unk1 == id);
            deck.MiddleYoukaiId = members[0]; deck.MiddleLeftYoukaiId = members[1];
            deck.MiddleRightYoukaiId = members[2]; deck.FarLeftYoukaiId = members[3];
            deck.FarRightYoukaiId = members[4];
        }
        foreach (var deck in decks) deck.Unk2 = deck.Unk1 == activeId ? 1 : 0;
        var active = decks.Single(d => d.Unk1 == activeId);
        decks.Remove(active); decks.Insert(0, active);
        return true;
    }
}
