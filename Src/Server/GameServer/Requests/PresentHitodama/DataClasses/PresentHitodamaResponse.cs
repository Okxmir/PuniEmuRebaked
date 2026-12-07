using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.PresentHitodama.DataClasses
{
    public class PresentHitodamaResponse : CommonResponse
    {
        [JsonProperty("responseCode")]
        public int ResponseCode { get; set; }

        [JsonProperty("sentCount")]
        public int SentCount { get; set; }
    }
}
