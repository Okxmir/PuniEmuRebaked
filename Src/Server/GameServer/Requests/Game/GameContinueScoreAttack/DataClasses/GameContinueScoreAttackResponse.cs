using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.GameContinueScoreAttack.DataClasses
{
    public class GameContinueScoreAttackResponse : CommonResponse
    {
        [JsonProperty("ywp_user_data")]
        public YwpUserData UserData { get; set; }

        [JsonProperty("ywp_user_icon_budge")]
        public string UserIconBudge { get; set; }

        public GameContinueScoreAttackResponse(
            YwpUserData userData,
            string userIconBudge)
        {
            ResultCode = 0;
            NextScreenType = 0;
            ResultType = 0;
            UserData = userData;
            UserIconBudge = userIconBudge;
        }
    }
}
