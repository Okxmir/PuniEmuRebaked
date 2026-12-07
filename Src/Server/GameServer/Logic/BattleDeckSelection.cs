using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class BattleDeckSelection
{
    // The native pre-battle selector sends activeDeckId with the next start
    // request. Select the saved preset before legacy handlers read Items[0].
    // An omitted/zero ID retains the existing team for older clients.
    public static async Task<bool> ApplyAsync(HttpContext ctx, string? gdkey, long? activeId)
    {
        if (activeId is null or 0) return true;
        if (string.IsNullOrEmpty(gdkey)) return false;
        var decks = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_deck"));
        var owned = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager
            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai"));
        if (!DeckPresets.TryActivate(decks.Items, activeId.Value,
                owned.Items.Select(y => (long)y.YoukaiId).ToHashSet()))
        {
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                JsonConvert.SerializeObject(new MsgBoxResponse(
                    "This team is unavailable. Please check its Yo-kai in the team app.", "Team Error"))));
            return false;
        }
        var user = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data");
        if (user == null) return false;
        var watches = await UserDataManager.Logic.UserDataManager
            .GetYwpUserAsync<List<YwpUserWatch>>(gdkey, "ywp_user_watch") ?? [];
        user.YoukaiId = decks.Items[0].MiddleYoukaiId;
        DeckWatches.SyncActive(decks.Items, watches, user);
        await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_youkai_deck", decks.ToString());
        await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_watch", watches);
        await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_data", user);
        return true;
    }
}
