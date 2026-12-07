using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.UseItem.DataClasses
{
    public class UseItemRequest : CommonRequest
    {
        //Item to use
        [JsonProperty("itemId")]
        public int ItemID;


        //Yokai to use item on
        [JsonProperty("youkaiId")]
        public long YoukaiID;

        // Older clients omit this field. Puni's native quantity menu sends itemCnt.
        [JsonProperty("itemCnt")]
        public int ItemCount = 1;
    }
}
