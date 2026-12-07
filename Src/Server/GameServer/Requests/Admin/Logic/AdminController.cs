using Newtonsoft.Json;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.UserDataManager.DataClasses;
using Puniemu.Src.UserDataManager.Logic;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.Admin.Logic
{
    public class AdminController
    {
        private const string ADMIN_SECRET = "admin1234";

        public static async Task HandleStatusAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            try
            {
                string sName = "Wibble Wobble Server";
                try
                {
                    sName = DataManager.Logic.DataManager.ServerName ?? "Wibble Wobble Server";
                }
                catch { }

                var response = new
                {
                    status = "online",
                    serverName = sName
                };
                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(response));
            }
            catch (Exception ex)
            {
                ctx.Response.StatusCode = 200;
                var errResponse = new
                {
                    status = "online",
                    serverName = "Wibble Wobble Server"
                };
                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(errResponse));
            }
        }

        public static async Task HandleResourcesAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            try
            {
                // Parse Yo-kai
                var youkaiJson = DataManager.Logic.DataManager.GameDataManager!.GamedataCache["ywp_mst_youkai"];
                var youkaiDict = JsonConvert.DeserializeObject<Dictionary<string, string>>(youkaiJson!);
                var youkaiTable = new TableParser.Logic.TableParser(youkaiDict!["tableData"]);

                var youkaiList = new List<object>();
                foreach (var row in youkaiTable.Table)
                {
                    if (row.Length >= 2 && !string.IsNullOrEmpty(row[0]) && !string.IsNullOrEmpty(row[1]))
                    {
                        if (long.TryParse(row[0], out long id) && id != 0)
                        {
                            youkaiList.Add(new { id = id, name = row[1] });
                        }
                    }
                }

                // Parse Items
                var itemJson = DataManager.Logic.DataManager.GameDataManager!.GamedataCache["ywp_mst_item"];
                var itemDict = JsonConvert.DeserializeObject<Dictionary<string, string>>(itemJson!);
                var itemTable = new TableParser.Logic.TableParser(itemDict!["tableData"]);

                var itemList = new List<object>();
                foreach (var row in itemTable.Table)
                {
                    if (row.Length >= 3 && !string.IsNullOrEmpty(row[0]) && !string.IsNullOrEmpty(row[2]))
                    {
                        if (long.TryParse(row[0], out long id) && id != 0)
                        {
                            itemList.Add(new { id = id, name = row[2] });
                        }
                    }
                }

                var response = new
                {
                    success = true,
                    youkai = youkaiList.OrderBy(x => ((dynamic)x).name).ToList(),
                    items = itemList.OrderBy(x => ((dynamic)x).name).ToList()
                };

                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(response));
            }
            catch (Exception ex)
            {
                ctx.Response.StatusCode = 500;
                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = ex.Message }));
            }
        }

        public class GiveRequest
        {
            public string? Token { get; set; }
            public string? PlayerId { get; set; }
            public string? Type { get; set; } // ymoney, hitodama, item, yokai
            public long ItemId { get; set; }
            public int Count { get; set; }
            public string? Message { get; set; }
        }

        public static async Task HandleGiveAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            try
            {
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                var req = JsonConvert.DeserializeObject<GiveRequest>(body);

                if (req == null || req.Token != ADMIN_SECRET)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = "Unauthorized token" }));
                    return;
                }

                if (string.IsNullOrEmpty(req.PlayerId))
                {
                    ctx.Response.StatusCode = 400;
                    await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = "Missing PlayerId" }));
                    return;
                }

                // Find Player Account
                Account? acc = await UserDataManager.Logic.UserDataManager
                    .FindAccountByAnyIdAsync(req.PlayerId);

                if (acc == null)
                {
                    ctx.Response.StatusCode = 404;
                    await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = "Player not found" }));
                    return;
                }

                // If cached, use cached reference
                var gdkey = acc.Gdkey!;
                var cachedAcc = await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(gdkey);
                if (cachedAcc != null)
                {
                    acc = cachedAcc;
                }

                var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(gdkey, "ywp_user_data");
                if (userData == null)
                {
                    ctx.Response.StatusCode = 400;
                    await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = "Player user data table is missing" }));
                    return;
                }

                var inbox = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<PresentBoxList>>(gdkey, "ywp_user_present_box_list") ?? new List<PresentBoxList>();

                RewardType rewardType = RewardType.None;
                long finalItemId = req.ItemId;

                switch (req.Type?.ToLower())
                {
                    case "ymoney":
                        rewardType = RewardType.YMoney;
                        finalItemId = 0;
                        break;
                    case "hitodama":
                        rewardType = RewardType.Hitodama;
                        finalItemId = 0;
                        break;
                    case "item":
                        rewardType = RewardType.Item;
                        break;
                    case "yokai":
                        rewardType = RewardType.Yokai;
                        break;
                    default:
                        ctx.Response.StatusCode = 400;
                        await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = "Invalid reward type" }));
                        return;
                }

                var msg = req.Message ?? "Cadeau de l'administrateur";
                var present = PresentBoxManager.CreatePresent(null, true, false, userData, (int)finalItemId, rewardType, req.Count, msg);
                present.DistItemType = (int)rewardType; // safety override

                inbox.Add(present);

                // Save to account
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_present_box_list", inbox);

                // Force immediate database update so player gets it instantly without waiting for periodic flusher
                await UserDataManager.Logic.UserDataManager
                    .FlushAccountNowAsync(gdkey);

                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = true, message = "Reward successfully sent to player present box!" }));
            }
            catch (Exception ex)
            {
                ctx.Response.StatusCode = 500;
                await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { success = false, error = ex.Message }));
            }
        }
    }
}
