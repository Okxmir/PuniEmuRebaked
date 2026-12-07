using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Utils.GeneralUtils;
using Puniemu.Src.Server.GameServer.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.UserStageRanking.DataClasses
{
    public class UserStageRankingResponse: CommonResponse
    {

        [JsonProperty("ywp_user_stage_rank")]
        public List<StageRankGroup> StageRankData { get; set; }

        public UserStageRankingResponse(List<StageRankGroup> newListData)
        {
            this.ResultCode = 0;
            this.NextScreenType = 0;
            this.StageRankData = newListData;
            this.ResultType = 0;
        }
    }
}
