using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.Map.MapUnLock.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.OpenPresentBox.Logic
{
    public class OpenPresentBoxRequest
    {
        [JsonProperty("appVer")]
        public string? AppVer { get; set; }
        [JsonProperty("deviceId")]
        public string? DeviceID { get; set; }
        [JsonProperty("level5UserId")]
        public string? Level5UserID { get; set; }
        [JsonProperty("mstVersionVer")]
        public int MstVersionVer { get; set; }
        [JsonProperty("osType")]
        public int OsType { get; set; }
        [JsonProperty("userId")]
        public string? UserID { get; set; }
        [JsonProperty("seq")]
        public long Seq { get; set; }
        [JsonProperty("seqList")]
        public List<long>? SeqList { get; set; }
        [JsonProperty("seqs")]
        public string? Seqs { get; set; }
    }

    public class OpenPresentBoxResponse : CommonResponse
    {
        [JsonProperty("userData")]
        public YwpUserData? UserData { get; set; }
    }

    public class OpenPresentBoxHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<OpenPresentBoxRequest>(requestJsonString!);
            ctx.Response.ContentType = "application/json";

            var level5UserId = deserialized?.Level5UserID ?? deserialized?.UserID;
            if (string.IsNullOrEmpty(level5UserId))
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            var gate = MapFriendHelp.InboxGate(level5UserId);
            await gate.WaitAsync(ctx.RequestAborted);
            try
            {
                await ClaimAsync(ctx, level5UserId, deserialized!);
            }
            finally
            {
                gate.Release();
            }
        }

        private static async Task ClaimAsync(HttpContext ctx, string level5UserId, OpenPresentBoxRequest deserialized)
        {
            var inbox = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<PresentBoxList>>(level5UserId, "ywp_user_present_box_list") ?? new List<PresentBoxList>();

            var sequences = new HashSet<long>(deserialized.SeqList ?? []);
            if (deserialized.Seq != 0 && sequences.Count == 0)
                sequences.Add(deserialized.Seq);
            if (!string.IsNullOrWhiteSpace(deserialized.Seqs))
            {
                foreach (string value in deserialized.Seqs.Split([',', '|', '*'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!long.TryParse(value, out long sequence) || sequence <= 0)
                    {
                        await GeneralUtils.SendBadRequest(ctx);
                        return;
                    }
                    sequences.Add(sequence);
                }
                if (sequences.Count == 0)
                {
                    await GeneralUtils.SendBadRequest(ctx);
                    return;
                }
            }

            if (sequences.Count == 1 && inbox.FirstOrDefault(p => sequences.Contains(p.Seq)) is { } selected &&
                MapFriendHelp.IsHelpRequest(selected))
            {
                await MapFriendHelp.AnswerAsync(level5UserId, inbox, selected);
                var response = JObject.FromObject(new OpenPresentBoxResponse());
                response["responseCode"] = 0;
                response["receiveSeqs"] = selected.Seq.ToString(System.Globalization.CultureInfo.InvariantCulture);
                response["ywp_user_present_box_list"] = JArray.FromObject(inbox);
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(response.ToString(Formatting.None)));
                return;
            }

            // Help is sent only by selecting that message and confirming in the Inbox.
            var presentsToClaim = inbox.Where(p => !MapFriendHelp.IsHelpRequest(p) &&
                (sequences.Count == 0 || sequences.Contains(p.Seq))).ToList();
            if (presentsToClaim.Count == 0)
            {
                var emptyRes = new OpenPresentBoxResponse();
                var marshalled = JsonConvert.SerializeObject(emptyRes);
                var encrypted = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalled);
                await ctx.Response.WriteAsync(encrypted);
                return;
            }

            // Load tables
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(level5UserId, "ywp_user_data");
            var itemsList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_item");
            var userItemTable = new TableParser<YwpUserItem>(itemsList!);
            var userYoukai = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_youkai");
            var userYoukaiTable = new TableParser<YwpUserYoukai>(userYoukai!);
            var userYoukaiSkill = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_youkai_skill");
            var userYoukaiSkillTable = new TableParser<YwpUserYoukaiSkill>(userYoukaiSkill!);
            var dictionaryYoukai = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_dictionary");
            var dictionaryYoukaiTable = new TableParser.Logic.TableParser(dictionaryYoukai!);
            var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_youkai_bonus_effect"));
            var playerIcon = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(level5UserId, "ywp_user_player_icon");
            var playerIconTable = new TableParser.Logic.TableParser(playerIcon!);

            List<string> modifiedTables = new();

            foreach (var present in presentsToClaim)
            {
                var itemType = (RewardType)present.DistItemType;
                var itemId = present.DistItemId;
                var itemCnt = present.DistItemCnt;

                if (itemType == RewardType.Item)
                {
                    userItemTable = ItemManager.AddItem(userItemTable, itemId, itemCnt);
                    if (!modifiedTables.Contains("ywp_user_item")) modifiedTables.Add("ywp_user_item");
                }
                else if (itemType == RewardType.Yokai)
                {
                    dictionaryYoukaiTable = DictionaryManager.EditDictionary(dictionaryYoukaiTable, itemId, false, true);
                    int yokaiCopyCount = Math.Max(1, itemCnt);
                    for (int copy = 0; copy < yokaiCopyCount; copy++)
                    {
                        await YoukaiManager.AddYoukai(
                            userYoukaiTable,
                            itemId,
                            userYoukaiSkillTable,
                            userBonus,
                            level5UserId);
                    }
                    
                    if (!modifiedTables.Contains("ywp_user_youkai")) modifiedTables.Add("ywp_user_youkai");
                    if (!modifiedTables.Contains("ywp_user_dictionary")) modifiedTables.Add("ywp_user_dictionary");
                    if (!modifiedTables.Contains("ywp_user_youkai_skill")) modifiedTables.Add("ywp_user_youkai_skill");
                    if (!modifiedTables.Contains("ywp_user_youkai_bonus_effect")) modifiedTables.Add("ywp_user_youkai_bonus_effect");
                }
                else if (itemType == RewardType.YMoney)
                {
                    userData!.YMoney += itemCnt;
                    if (!modifiedTables.Contains("ywp_user_data")) modifiedTables.Add("ywp_user_data");
                }
                else if (itemType == RewardType.Hitodama)
                {
                    userData!.Hitodama += itemCnt;
                    if (!modifiedTables.Contains("ywp_user_data")) modifiedTables.Add("ywp_user_data");
                }
                else if (itemType == RewardType.Icon)
                {
                    playerIconTable = PlayerIconManager.AddIcon(playerIconTable, (int)itemId);
                    if (!modifiedTables.Contains("ywp_user_player_icon")) modifiedTables.Add("ywp_user_player_icon");
                }
                inbox.Remove(present);
            }

            // Save modified data
            if (modifiedTables.Contains("ywp_user_item"))
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_item", userItemTable.ToString());
            }
            if (modifiedTables.Contains("ywp_user_youkai"))
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_dictionary", dictionaryYoukaiTable.ToString());
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_youkai", userYoukaiTable.ToString());
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_youkai_skill", userYoukaiSkillTable.ToString());
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_youkai_bonus_effect", userBonus.ToString());
            }
            if (modifiedTables.Contains("ywp_user_data"))
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_data", userData!);
            }
            if (modifiedTables.Contains("ywp_user_player_icon"))
            {
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_player_icon", playerIconTable.ToString());
            }
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(level5UserId, "ywp_user_present_box_list", inbox);
            if (!modifiedTables.Contains("ywp_user_present_box_list")) modifiedTables.Add("ywp_user_present_box_list");
            await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(level5UserId);

            var res = new OpenPresentBoxResponse();
            res.UserData = userData!;
            
            var resdict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res));
            await GeneralUtils.AddTablesToResponse(modifiedTables, resdict!, true, level5UserId);

            var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(resdict));
            await ctx.Response.WriteAsync(encryptedRes);
        }
    }
}
