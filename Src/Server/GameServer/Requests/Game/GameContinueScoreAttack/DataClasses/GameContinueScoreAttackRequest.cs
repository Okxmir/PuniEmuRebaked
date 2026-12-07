using Newtonsoft.Json;

namespace Puniemu.Src.Server.GameServer.Requests.GameContinueScoreAttack.DataClasses
{
    public class GameContinueScoreAttackRequest
    {
        [JsonProperty("level5UserId")]
        public string? Level5UserId { get; set; }

        [JsonProperty("requestId")]
        public string? RequestId { get; set; }
    }
}
