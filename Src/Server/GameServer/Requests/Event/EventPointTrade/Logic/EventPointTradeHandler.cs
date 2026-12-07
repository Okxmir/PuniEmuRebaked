using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Requests.Event.EventPointTrade.Logic;

public static class EventPointTradeHandler
{
    public static async Task HandleAsync(HttpContext ctx)
    {
        ctx.Response.ContentType = "application/json";
        using var reader = new StreamReader(ctx.Request.Body);
        string? decrypted = NHNCrypt.Logic.NHNCrypt.DecryptRequest(await reader.ReadToEndAsync());
        JObject request;
        try { request = JObject.Parse(decrypted ?? ""); }
        catch (JsonException) { await GeneralUtils.SendBadRequest(ctx); return; }

        string? gdkey = request.Value<string>("level5UserId");
        string? deviceId = request.Value<string>("deviceId");
        int code = request.Value<int?>("tradeCode") ?? 0;
        int count = request.Value<int?>("tradeCount")
            ?? request.Value<int?>("tradeCnt")
            ?? request.Value<int?>("count")
            ?? 1;
        int eventId = request.Value<int?>("eventId") ?? 0;
        int eventNo = request.Value<int?>("eventNo") ?? 1;
        int tradeType = request.Value<int?>("tradeType") ?? 1;
        if (string.IsNullOrWhiteSpace(gdkey) || string.IsNullOrWhiteSpace(deviceId) ||
            !TerrorEventData.IsEnabled || !TerrorPointData.EventIds.Contains(eventId) || eventNo != 1 || tradeType != 1 ||
            count < 1 || count > 99)
        {
            await GeneralUtils.SendBadRequest(ctx);
            return;
        }

        // Game requests carry both the account key and the device key. Unlike
        // older shop handlers, verify their persisted relationship before
        // any balance or inventory mutation.
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        if (account == null || !string.Equals(account.Udkey, deviceId,
                StringComparison.Ordinal))
        {
            await GeneralUtils.SendBadRequest(ctx);
            return;
        }

        int index = code - TerrorPointData.TradeCode(0, eventId);
        if (index < 0 || index >= TerrorPointData.Shop.Length)
        {
            await Reject(ctx, "This event reward is unavailable.");
            return;
        }
        var goods = TerrorPointData.Shop[index];

        await using var battleLock = await BattleSessionManager.AcquireAsync(gdkey);
        var progress = await TerrorPointProgress.LoadAsync(gdkey);
        int purchaseKey = TerrorPointData.TradeCode(index);
        int bought = progress.Purchases.GetValueOrDefault(purchaseKey);
        long price = (long)goods.Price * count;
        if (goods.Limit >= 0 && (long)bought + count > goods.Limit)
        {
            await Reject(ctx, "This reward has reached its purchase limit.");
            return;
        }
        if (price > progress.Points)
        {
            await Reject(ctx, "You do not have enough event points.");
            return;
        }

        var userData = await UDM.GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data");
        if (userData == null) { await GeneralUtils.SendBadRequest(ctx); return; }
        var items = new TableParser<YwpUserItem>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_item") ?? "");
        var youkai = new TableParser<YwpUserYoukai>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_youkai") ?? "");
        var skills = new TableParser<YwpUserYoukaiSkill>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_skill") ?? "");
        var dictionary = new TableParser<YwpUserDictionary>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_dictionary") ?? "");
        var bonus = new TableParser<YwpUserYoukaiBonusEffect>(
            await UDM.GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_bonus_effect") ?? "");

        YokaiWonPopup? popup = null;
        int quantity = checked(goods.Count * count);
        if (goods.Type == 1)
        {
            ItemManager.AddItem(items, checked((int)goods.Id), quantity);
        }
        else if (goods.Type == 2)
        {
            for (int i = 0; i < quantity; i++)
            {
                popup = new YokaiWonPopup(goods.Id, youkai, skills);
                if (popup.GetTypes == YokaiGetType.MaxLevel)
                {
                    var master = new TableParser<YwpMstYoukai>(
                        DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson("ywp_mst_youkai"));
                    var rarity = master.Items.First(x => x.YoukaiId == goods.Id).YoukaiRarity;
                    int exchange = YokaiWonPopup.GetMaxSoultimateExchangeYMoney(rarity);
                    userData.YMoney = checked(userData.YMoney + exchange);
                    popup.ExchgYmoney = exchange;
                }
                DictionaryManager.EditDictionary(ref dictionary, goods.Id, true, true);
                await YoukaiManager.AddYoukai(youkai, goods.Id, skills, bonus, gdkey);
            }
        }
        else if (goods.Type == 4)
        {
            userData.Hitodama = checked(userData.Hitodama + quantity);
        }
        else
        {
            await Reject(ctx, "This reward type is unavailable.");
            return;
        }

        progress.Points -= checked((int)price);
        progress.Purchases[purchaseKey] = checked(bought + count);
        string eventTable = await progress.SaveAsync(gdkey);
        var storedHistory = await UDM.GetYwpUserAsync<JArray>(gdkey, "ywp_user_event_point_trade") ?? new JArray();
        var tradeHistory = new JArray(storedHistory.Where(x => !TerrorPointData.EventIds.Contains(x.Value<int>("eventId"))).Select(x=>x.DeepClone()));
        foreach(int scope in TerrorPointData.EventIds) foreach(var x in progress.Purchases.OrderBy(x=>x.Key))
            tradeHistory.Add(
            new JObject
            {
                ["eventId"] = scope,
                ["eventNo"] = 1,
                ["tradeCode"] = TerrorPointData.TradeCode(x.Key - TerrorPointData.TradeCode(0), scope).ToString(),
                ["tradeCnt"] = x.Value
            });
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_event_point_trade", tradeHistory);
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_data", userData);
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_item", items.ToString());
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_youkai", youkai.ToString());
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_youkai_skill", skills.ToString());
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_dictionary", dictionary.ToString());
        await UDM.SetYwpUserAsync(gdkey, "ywp_user_youkai_bonus_effect", bonus.ToString());

        var response = new Dictionary<string, object?>
        {
            ["resultCode"] = 0,
            ["resultType"] = 0,
            ["nextScreenType"] = 0,
            ["eventPoint"] = progress.Points,
            ["point"] = progress.Points,
            ["tradeCode"] = code,
            ["ywp_user_event"] = UserEventWire.FromStored(eventTable),
            ["ywp_user_event_point_trade"] = tradeHistory,
            ["ywp_user_data"] = userData,
            ["ywp_user_item"] = items.ToString(),
            ["ywp_user_youkai"] = youkai.ToString(),
            ["ywp_user_youkai_skill"] = skills.ToString(),
            ["ywp_user_dictionary"] = dictionary.ToString(),
            ["ywp_user_youkai_bonus_effect"] = bonus.ToString(),
            ["youkai"] = popup
        };
        await GeneralUtils.AddTablesToResponse(
            new[]
            {
                "ywp_user_player_icon",
                "ywp_user_player_title",
                "ywp_user_shop_item_unlock",
                "ywp_user_hist_total",
                "ywp_user_icon_budge",
                "ywp_mst_event",
                "ywp_mst_version_master"
            }, response, false, gdkey);
        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
            JsonConvert.SerializeObject(response)));
    }

    private static Task Reject(HttpContext ctx, string message) =>
        ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
            JsonConvert.SerializeObject(new MsgBoxResponse(message, "Oni Orb Exchange"))));
}
