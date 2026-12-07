using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.StartScoreAttack.DataClasses
{
    public class StartScoreAttackResponse : CommonResponse
    {
        [JsonProperty("serverDt")]
        public long ServerDt { get; set; }

        [JsonProperty("itemValue")]
        public string ItemValue { get; set; } = "0|0|0|0";

        [JsonProperty("userYoukaiList")]
        public List<Dictionary<string, object>> UserYoukaiList { get; set; } = new();

        [JsonProperty("responseCodeTeamEvent")]
        public int ResponseCodeTeamEvent { get; set; } = 0;

        [JsonProperty("ywp_user_data")]
        public YwpUserData UserData;

        [JsonProperty("scoreLogSendFlg")]
        public int ScoreLogSendFlg { get; set; } = 1;

        [JsonProperty("responseCode")]
        public int ResponseCode { get; set; } = 0;

        [JsonProperty("comboEnableSize")]
        public int ComboEnableSize { get; set; } = 5;

        [JsonProperty("comboEnableSec")]
        public int ComboEnableSec { get; set; } = 5;

        [JsonProperty("sizeCorrectKeyA")]
        public string SizeCorrectKeyA { get; set; } = "0.0029|0.075|-0.1667";

        [JsonProperty("sizeCorrectSubKeyA")]
        public string SizeCorrectSubKeyA { get; set; } = "0.0062|-0.0245|0.4169";

        [JsonProperty("comboCorrectKey")]
        public string ComboCorrectKey { get; set; } = "0.016|0.9973";

        [JsonProperty("sizeCorrectKeyB")]
        public string SizeCorrectKeyB { get; set; } = "7.1764|-1.502|0.3";

        [JsonProperty("addScoreCorrectKey")]
        public string AddScoreCorrectKey { get; set; } = "18.406|0.0741";

        [JsonProperty("feverCorrectKey")]
        public string FeverCorrectKey { get; set; } = "0.1|0.1";

        [JsonProperty("damageSwitchSize")]
        public int DamageSwitchSize { get; set; } = 8;

        [JsonProperty("requestId")]
        public string RequestId { get; set; } = "0";

        [JsonProperty("addHPByWatchEffect")]
        public int AddHpByWatchEffect { get; set; } = 0;

        [JsonProperty("addHPByGokuEffect")]
        public int AddHPByGokuEffect { get; set; } = 0;

        [JsonProperty("freePlayFlg")]
        public int FreePlayFlg { get; set; } = 0;

        [JsonProperty("ymoneyShopSaleList")]
        public List<int> YmoneyShopSaleList { get; set; } = new() { 5 };

        [JsonProperty("enemyYoukaiOrderList")]
        public List<Dictionary<string, object>> EnemyYoukaiOrderList { get; set; } = new();

        [JsonProperty("continueInfoList")]
        public List<Dictionary<string, object>> ContinueInfoList { get; set; } = new();

        [JsonProperty("targetIdList")]
        public List<Dictionary<string, object>> TargetIdList { get; set; } = new();

        [JsonProperty("addAtkByGokuEffect")]
        public int AddAtkByGokuEffect { get; set; } = 0;

        [JsonProperty("scoreAttackId")]
        public int ScoreAttackId { get; set; } = 1001;

        public StartScoreAttackResponse(YwpUserData userData)
        {
            UserData = userData;
            ServerDt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }
}
