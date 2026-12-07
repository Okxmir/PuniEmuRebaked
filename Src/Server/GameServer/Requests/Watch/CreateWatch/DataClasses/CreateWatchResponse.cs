using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;

namespace Puniemu.Src.Server.GameServer.Requests.Watch.CreateWatch.DataClasses
{
    public sealed class CreateWatchResponse : CommonResponse
    {
        [JsonProperty("ywp_user_data")]
        public YwpUserData UserData { get; set; } = null!;

        [JsonProperty("ywp_user_watch")]
        public List<YwpUserWatch> UserWatch { get; set; } = [];

        [JsonProperty("ywp_user_item")]
        public string UserItem { get; set; } = string.Empty;
    }
}
