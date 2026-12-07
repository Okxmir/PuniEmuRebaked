using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.Map.Map.DataClasses
{
    public class MapResponse : CommonResponse
    {
        [JsonProperty("ywp_mst_map")]
        public List<object> YwpMstMap { get; set; }

        [JsonProperty("ywp_mst_event")]
        public List<object> YwpMstEvent { get; set;  }

        [JsonProperty("ywp_user_data")]
        public YwpUserData UserData { get; set; }

        [JsonProperty("ywp_user_map")]
        public string YwpUserMap { get; set; }

        [JsonProperty("ywp_user_stage")]
        public string YwpUserStage { get; set; }

        [JsonProperty("ywp_user_friend_stage")]
        public List<FriendStageGroup> FriendStages { get; set; } = [];

        [JsonProperty("ywp_user_stage_rank")]
        public List<StageRankGroup> StageRanks { get; set; } = [];
    }
}
