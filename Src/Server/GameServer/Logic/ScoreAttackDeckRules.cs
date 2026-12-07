using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>Apply the same native tribe flags to the team snapshot used by the server.</summary>
public static class ScoreAttackDeckRules
{
    public static bool IsAllowed(int scoreAttackId, string? deckData, string? ownedData)
    {
        var gm = DataManager.Logic.DataManager.GameDataManager;
        var rotation = JArray.Parse(gm.GamedataCache["ywp_mst_score_attack"])
            .Single(r => r.Value<int>("scoreAttackId") == scoreAttackId);
        string flags = rotation.Value<string>("deckForbidFlags") ?? "";
        if (flags.Length == 0) return true;
        var deck = new TableParser<YwpUserYoukaiDeck>(deckData ?? "").Items.FirstOrDefault();
        if (deck == null) return false;
        long[] team = [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId,
            deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
        var owned = new TableParser<YwpUserYoukai>(ownedData ?? "").Items
            .Select(y => (long)y.YoukaiId).ToHashSet();
        var master = gm.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai").Items
            .ToDictionary(y => (long)y.YoukaiId);
        return team.Distinct().Count() == 5 && team.All(id =>
            owned.Contains(id) && master.TryGetValue(id, out var youkai) &&
            youkai.YoukaiKind >= 1 && youkai.YoukaiKind <= flags.Length &&
            flags[youkai.YoukaiKind - 1] == '0');
    }
}
