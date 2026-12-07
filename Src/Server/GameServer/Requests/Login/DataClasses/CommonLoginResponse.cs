using Newtonsoft.Json;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Utils.GeneralUtils;

public class CommonLoginResponse : CommonResponse
{
    // Optional APK64 cosmetic state. Older clients ignore this field.
    [JsonProperty("wwrbSkinVisuals")]
    public string SkinVisuals { get; set; } = "";
    [JsonProperty("noticePageListFlg")]
    public int NoticePageListFlag { get; set; }

    [JsonProperty("monthlyPurchasableLeft")]
    public long MonthlyPurchasableLeft { get; set; }

    [JsonProperty("teamEventButtonHiddenFlg")]
    public int TeamEventButtonHiddenFlag { get; set; }

    [JsonProperty("ywp_user_shop_item_remain_cnt")]
    public string YwpUserShopItemRemainCnt { get; set;
   }
    [JsonProperty("noticePageList")]
    public List<object> NoticePageList { get; set; }

    [JsonProperty("mstMapMobPeriodNoList")]
    public List<object> MstMapMobPeriodNoList { get; set; }

    [JsonProperty("responseCodeTeamEvent")]
    public int ResponseCodeTeamEvent { get; set; }

    [JsonProperty("requireAgeConfirm")]
    public int RequireAgeConfirm { get; set; } = 2;

    [JsonProperty("openingTutorialFlg")]
    public int OpeningTutorialFlag { get; set; }

    public CommonLoginResponse()
    {
        ResultCode = 0;
        ResultType = 0;
        NextScreenType = 0;
    }

    public override async Task<Dictionary<string, object>> ToDictionary()
    {
        // The legacy dictionary builder copies fields, not properties.
        // Explicitly include equipped appearances when restoring a session.
        var response = await base.ToDictionary();
        response["wwrbSkinVisuals"] = SkinVisuals;
        response["teamEventButtonHiddenFlg"] = TeamEventButtonHiddenFlag;
        response["responseCodeTeamEvent"] = ResponseCodeTeamEvent;
        // Summary rows are loaded by ResponseSummaryMaster as a session-only
        // array. A master-version download does not restore them after restart.
        // Send the canonical event rows before the client builds the map.
        if (Puniemu.Src.Server.GameServer.Logic.Scramble.ScrambleRuntimeBattles.Current?.Masters is { } christmas)
            response["ywp_mst_summary"] = christmas.Tables(DateTimeOffset.UtcNow.ToUnixTimeSeconds())["ywp_mst_summary"]!;
        return response;
    }

    public virtual async Task ConstructAsync(string gdkey)
    {
        SkinVisuals = await Puniemu.Src.Server.SkinShop.SkinShopFeature.NativeVisualsAsync(gdkey);
        var gm = DataManager.GameDataManager!;

        NoticePageListFlag =
            int.Parse(gm.GamedataCache["noticePageListFlg"]);

        TeamEventButtonHiddenFlag = MysteryWayAccess.EventButtonHiddenFlag;

        NoticePageList =
            GeneralUtils.DeserializeGameDataToTypeAndCheckValidity<List<object>>("noticePageList");

        MstMapMobPeriodNoList =
            GeneralUtils.DeserializeGameDataToTypeAndCheckValidity<List<object>>("mstMapMobPeriodNoList");

        ResponseCodeTeamEvent =
            int.Parse(gm.GamedataCache["responseCodeTeamEvent"]);
        if (Puniemu.Src.Server.GameServer.Logic.Scramble.ScrambleRuntimeBattles.Current is { } christmas)
            ResponseCodeTeamEvent = Puniemu.Src.Server.GameServer.Logic.Scramble.ScrambleRoundTransition.Notification(
                christmas.Workflow.Calendar, await christmas.ReadSaveAsync(gdkey), DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        MonthlyPurchasableLeft = 0;

        OpeningTutorialFlag =
            await UserDataManager
                .GetYwpUserAsync<int>(gdkey, "opening_tutorial_flg");
    }
}
