using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.Watch.CreateWatch.DataClasses
{
    public sealed class CreateWatchRequest : CommonRequest
    {
        [JsonProperty("watchId")]
        public int WatchId { get; set; }
    }
}
