using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.MissionRewardAll.DataClasses
{
    /// <summary>
    /// Response shape used specifically by missionRewardAll.nhn.
    /// The client uses RecieveList to build the Claim All receipt dialog.
    /// </summary>
    public class MissionRewardAllResponse
    {
        [JsonProperty("ywp_mst_mission")]
        public string MstMission { get; set; }

        [JsonProperty("ywp_user_data")]
        public YwpUserData UserData { get; set; }

        [JsonProperty("recieveList")]
        public List<MissionRewardAllRecieve> RecieveList { get; set; } = [];

        [JsonProperty("responseRewardStatus")]
        public int ResponseRewardStatus { get; set; } = 1;

        [JsonProperty("ywp_user_mission")]
        public string UserMission { get; set; }

        [JsonProperty("ywp_user_icon_budge")]
        public string UserIconBudge { get; set; }

        [JsonProperty("ywp_user_item")]
        public string UserItem { get; set; }

        [JsonProperty("ywp_user_player_icon")]
        public string UserIcon { get; set; }

        [JsonProperty("ywp_user_player_title")]
        public string UserTitle { get; set; }

        [JsonProperty("ywp_user_youkai")]
        public string UserYoukai { get; set; }

        [JsonProperty("ywp_user_dictionary")]
        public string UserDict { get; set; }

        [JsonProperty("ywp_user_youkai_skill")]
        public string UserSkill { get; set; }

        [JsonProperty("ywp_user_shop_item_unlock")]
        public string UserShop { get; set; }

        [JsonProperty("ywp_user_youkai_bonus_effect")]
        public string UserBonus { get; set; }
    }

    public class MissionRewardAllRecieve
    {
        // These four fields are the exact ResponseMissionRewardAll::Recieve
        // layout decoded by the original APK. If one is missing or has the
        // wrong type, the client rejects the whole list and shows an empty
        // Claim All receipt.
        [JsonProperty("limitOver")]
        public bool LimitOver { get; set; }

        [JsonProperty("itemType")]
        public RewardType ItemType { get; set; }

        [JsonProperty("itemId")]
        public int ItemID { get; set; }

        [JsonProperty("itemCnt")]
        public int ItemCount { get; set; }
    }
}
