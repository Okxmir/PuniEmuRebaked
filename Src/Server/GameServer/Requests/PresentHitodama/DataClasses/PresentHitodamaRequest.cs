using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.PresentHitodama.DataClasses
{
    public class PresentHitodamaRequest : CommonRequest
    {
        [JsonProperty("targetUserId")]
        public string? TargetUserId { get; set; }

        [JsonProperty("eventId")]
        public int? EventId { get; set; }

        [JsonProperty("eventNo")]
        public int? EventNo { get; set; }

        [JsonProperty("rankTarget")]
        public string? RankTarget { get; set; }
    }
}
