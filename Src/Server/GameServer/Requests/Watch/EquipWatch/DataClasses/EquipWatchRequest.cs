using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.Watch.EquipWatch.DataClasses
{
    public sealed class EquipWatchRequest : CommonRequest
    {
        [JsonProperty("watchId")]
        public int WatchId { get; set; }

        // Modern preset selector sends the target deck; legacy clients omit it.
        [JsonProperty("deckId")]
        public long DeckId { get; set; }
    }
}
