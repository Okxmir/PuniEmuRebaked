using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;

// ONI FEVER : DEVELOPED BY WIBWOB_YT

namespace Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.Logic
{
    public class ExecuteGachaHandler
    {
        // Bounded account stripes serialize purchases without retaining account IDs.
        private static readonly SemaphoreSlim[] DrawLocks = Enumerable.Range(0, 256)
            .Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        private const int ONI_BINGO_GACHA_ID = 500055;

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<ExecuteGachaRequest>(requestJsonString!);

            if (deserialized == null)
            {
                var errSession = new MsgBoxResponse("Invalid gacha request", "Error");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }

            if (string.IsNullOrWhiteSpace(deserialized.Level5UserId))
            {
                await WriteError(ctx, "Invalid account.");
                return;
            }
            var drawLock = DrawLocks[(uint)StringComparer.Ordinal.GetHashCode(deserialized.Level5UserId) % 256];
            await drawLock.WaitAsync(ctx.RequestAborted);
            try { await ExecuteLocked(ctx, deserialized); }
            catch (Exception e) when (e is not OperationCanceledException && !ctx.Response.HasStarted)
            {
                Console.Error.WriteLine("Gacha batch failed before delivery: " + e.GetType().Name);
                await WriteError(ctx, "The draw could not be completed. Please try again.");
            }
            finally { drawLock.Release(); }
        }

        private static Task WriteError(HttpContext ctx, string message) => ctx.Response.WriteAsync(
            NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(new MsgBoxResponse(message, "Error"))));

        private static async Task ExecuteLocked(HttpContext ctx, ExecuteGachaRequest deserialized)
        {
            await using var globuleLease = GlobalGlobuleEvent.Enabled && deserialized.GachaId == ONI_BINGO_GACHA_ID
                ? await BattleSessionManager.AcquireAsync(deserialized.Level5UserId!) : null;
            GachaPoolManager.EnsureLoaded();
            // Choice gachas do not need a random reward pool: the client sends the
            // selected Yo-kai and ywp_mst_gacha_youkai_choice validates it. The
            // S Select-A-Coin gacha (9999) intentionally has no gacha_pool entry,
            // so rejecting it here made the iOS client fail before the choice
            // could be awarded.
            bool isValidChoiceRequest = deserialized.RequestYoukaiId != 0 &&
                                        GachaYoukaiChoiceManager.IsChoiceOk(
                                            deserialized.GachaId,
                                            deserialized.RequestYoukaiId);

            if (!GachaPoolManager.Gachas.ContainsKey(deserialized.GachaId) && !isValidChoiceRequest)
            {
                var errSession = new MsgBoxResponse($"No pool data exists for:\ngachaId:{deserialized.GachaId}", "Error");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }
            var userData = (await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<GameServer.DataClasses.YwpUserData>(deserialized!.Level5UserId!, "ywp_user_data"))!;
            // HitodamaRecover publishes its object to the cache. Stage spending
            // on an independent copy until the complete reward batch is ready.
            userData = JToken.FromObject(userData).ToObject<YwpUserData>()!;
            //gacha info
            var GachaMstTable = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_gacha"]!)!["tableData"]);
            var userItemtable = new TableParser.Logic.TableParser<YwpUserItem>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_item")!);
            var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserId, "ywp_user_youkai_bonus_effect"));
            var dictionaryListTable = new TableParser<YwpUserDictionary>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_dictionary")!);
            var userYokaiTable = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_youkai")!);
            var userSkillTable = new TableParser<YwpUserYoukaiSkill>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_youkai_skill")!);
            //var bonusMap = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_youkai_bonus_effect")!);
            //var strongMap = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserId!, "ywp_user_youkai_strong_skill")!);

            var mstYokai = new TableParser<YwpMstYoukai>(
                JsonConvert.DeserializeObject<Dictionary<string, string>>(
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"]!
                    )!["tableData"]
            );
            var tutorialList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<TutorialList>(deserialized.Level5UserId, "ywp_user_tutorial_list");
            bool tutorial_changed = false;
            if (tutorialList.GetStatus(2, 2) == 0)
            {
                tutorialList.EditTutorialFlg(2, 2, 1);
                tutorial_changed = true;
            }
            var itemsListMstTable = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_item"]!)!["tableData"]);

            //101668

            int pullCount = deserialized.GachaCnt;
            int gachaId = deserialized.GachaId;
            var userId = deserialized.UserId;

            int gachaIndex = GetTableIndex.GetIndex(GachaMstTable, new List<Tuple<int, string>> { Tuple.Create(0, deserialized.GachaId.ToString()) });

            if (gachaIndex < 0)
            {
                await WriteError(ctx, "This machine is unavailable.");
                return;
            }
            int priceType = int.Parse(GachaMstTable.Table[gachaIndex][3]);
            long priceId = long.Parse(GachaMstTable.Table[gachaIndex][4]);
            int priceNum = int.Parse(GachaMstTable.Table[gachaIndex][5]);
            int gachaType = int.Parse(GachaMstTable.Table[gachaIndex][6]);
            try
            {
                pullCount = DataManager.Logic.DataManager.IsWibWob
                    ? OniDrawPolicy.GetCount(gachaId, deserialized.GachaCnt, deserialized.RequestYoukaiId != 0)
                    : int.Parse(GachaMstTable.Table[gachaIndex][11]);
                if (DataManager.Logic.DataManager.IsWibWob && pullCount == 10 && priceType != 1)
                    throw new ArgumentException("Ten draws require a Y-Money machine.");
                // Puni's modern rows already contain their complete batch price.
                if (DataManager.Logic.DataManager.IsWibWob) priceNum = OniDrawPolicy.GetCost(priceNum, pullCount);
            }
            catch (Exception e) when (e is ArgumentException or OverflowException)
            {
                await WriteError(ctx, "Invalid draw count or price.");
                return;
            }
            var userGachaList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<YwpUserGachaEntry>>(
                deserialized.Level5UserId, "ywp_user_gacha");
            var feverEntry = userGachaList?.FirstOrDefault(g => g.GachaType == gachaType);
            if (gachaId == ONI_BINGO_GACHA_ID && feverEntry == null)
            {
                await WriteError(ctx, "Please reopen the Bingo-kai Oni.");
                return;
            }

            if (priceType == 1) // YMONEY
            {
                if ((userData.YMoney - priceNum) < 0)
                {
                    var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                    return;
                }
                userData.YMoney -= priceNum;
            }
            else if (priceType == 2) // ITEMS
            {
                int itemIdx = GetTableIndex.GetIndex(itemsListMstTable, new List<Tuple<int, string>> { Tuple.Create(0, priceId.ToString()) });
                if (itemIdx < 0)
                {
                    var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                    return;
                }
                int itemIdAction = int.Parse(itemsListMstTable.Table[itemIdx][1]);
                int number = 0;
                if (itemIdAction == 81) // Ypoint
                {
                    int price = priceNum;
                    foreach (string[] item in itemsListMstTable.Table)
                    {
                        if (int.Parse(item[1]) == itemIdAction)
                        {
                            int userItemCount = userItemtable.Items.FirstOrDefault(x => x.ItemId == int.Parse(item[0]))?.Count ?? 0;
                            number += userItemCount;
                            if (price - userItemCount <= 0)
                            {
                                userItemtable = ItemManager.RemoveItem(userItemtable, int.Parse(item[0]), price);
                                break;
                            }
                            else if (userItemCount > 0)
                            {
                                price -= userItemCount;
                                userItemtable = ItemManager.RemoveItem(userItemtable, int.Parse(item[0]), userItemCount);
                            }
                        }
                    }
                    if ((number - priceNum) < 0)
                    {
                        var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                        return;
                    }
                }
                else
                {
                    number = userItemtable.Items.FirstOrDefault(x => x.ItemId == priceId)?.Count ?? 0;
                    if ((number - priceNum) < 0)
                    {
                        var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                        return;
                    }
                    userItemtable = ItemManager.RemoveItem(userItemtable, priceId, priceNum);
                }

                //res = await ExecuteGachaResponse.BuildAsync(priceNum, pullCount, userId, userData.YMoney - priceNum, true);
            }
            var resp = new ExecuteGachaResponse();


            // MAIN HANDLER

            var prizes = new List<GachaPrize>();
            var batchMissions = new TableParser<YwpUserMission>(await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<string>(deserialized.Level5UserId!, "ywp_user_mission"));
            await MissionManager.EnsureDailyMissionsAsync(deserialized.Level5UserId!, batchMissions);
            //const int DUPLICATE_REWARD_ITEM_ID = 20506; 

            if (deserialized.RequestYoukaiId == 0)
            {
                var mode = GachaMaxedYokaiMode.ConvertToYMoney;
                if (DataManager.Logic.DataManager.IsWibWob) mode = GachaMaxedYokaiMode.RerollUntilValid;
                var (pool, feverWeights) = GachaPoolManager.ResolvePool(GachaPoolManager.Gachas[gachaId]);
                for (int i = 0; i < pullCount; i++)
                {
                    bool isFever = gachaId == ONI_BINGO_GACHA_ID && OniDrawPolicy.IsFever(feverEntry!.FeverPctg);
                    var prize = await GachaPoolManager.CrankReward(gachaId, userYokaiTable, userSkillTable,
                        dictionaryListTable, userItemtable, userBonus, deserialized.Level5UserId, mode,
                        isFever ? feverWeights : null, batchMissions, pool);
                    if (prize == null) throw new InvalidDataException("Empty gacha reward.");
                    prizes.Add(prize);
                    if (gachaId == ONI_BINGO_GACHA_ID)
                        feverEntry!.FeverPctg = OniDrawPolicy.AfterDraw(feverEntry.FeverPctg);
                }
            }

            else if (isValidChoiceRequest)
            {
                //Check yokai rarity type
                var ykIdx = mstYokai.Items.FindIndex(x => x.YoukaiId == deserialized.RequestYoukaiId);
                if (ykIdx == -1)
                {
                    var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                    return;
                }
                var rarity = mstYokai.Items[ykIdx].YoukaiRarity;
                prizes.Add(await GachaPoolManager.RegisterYokaiAndGetPrize(deserialized.RequestYoukaiId, CapsuleColor.Red, rarity,
                    userYokaiTable, userSkillTable, dictionaryListTable, userItemtable, gachaId, userBonus, deserialized.Level5UserId, batchMissions));
                pullCount = 1;
            }
            else
            {
                var errSession = new MsgBoxResponse("Not enough currency for this draw.", "Error");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }

            // The client displays the converted amount from the prize, while the
            // persistent balance must be updated explicitly on the server.
            foreach (var prize in prizes)
            {
                if (prize.YMoney is int convertedYMoney && convertedYMoney > 0)
                    userData.YMoney += convertedYMoney;
            }

            
            int feverChargeType = 0;
            object? gachaListForResponse = null;
            if (gachaId == ONI_BINGO_GACHA_ID)
            {
                feverChargeType = feverEntry!.FeverPctg == 100 ? 2 : feverEntry.FeverPctg > 0 ? 1 : 0;
                gachaListForResponse = userGachaList;
            }

            int color1Cnt = prizes.Count(p => p.CapsuleColor == CapsuleColor.Gray);
            int color2Cnt = prizes.Count(p => p.CapsuleColor == CapsuleColor.Blue);
            int color3Cnt = prizes.Count(p => p.CapsuleColor == CapsuleColor.Red);
            int color4Cnt = prizes.Count(p => p.CapsuleColor == CapsuleColor.Gold || p.CapsuleColor == CapsuleColor.Rainbow);

            resp.EffectType = 1;
            resp.ResultCode = 0;
            resp.ResultType = 0;
            resp.NextScreenType = 0;
            resp.GachaPrizeList = prizes;
            await MissionManager.UpdateProgress(deserialized.Level5UserId!,
                GameServer.DataClasses.Mission.MissionType.TotalCrank, pullCount, batchMissions, manualSave: true);
            MissionManager.RemoveRetiredEventMissions(batchMissions);
            var updated = new Dictionary<string, object?>
            {
                ["ywp_user_dictionary"] = dictionaryListTable.ToString(),
                ["ywp_user_youkai_skill"] = userSkillTable.ToString(),
                ["ywp_user_youkai"] = userYokaiTable.ToString(),
                ["ywp_user_data"] = userData,
                ["ywp_user_item"] = userItemtable.ToString(),
                ["ywp_user_tutorial_list"] = tutorialList,
                ["ywp_user_youkai_bonus_effect"] = userBonus.ToString(),
                ["ywp_user_mission"] = batchMissions.ToString()
            };
            if (gachaListForResponse != null) updated["ywp_user_gacha"] = gachaListForResponse;
            if (globuleLease != null)
            {
                var progress = await GlobalGlobuleProgress.ReadAsync(deserialized.Level5UserId!);
                progress.Add("oniDraws", pullCount);
                updated[GlobalGlobuleProgress.Table] = progress;
            }
            var settings = new JsonSerializerSettings();
            var converter = new ExecuteGachaResponseConverter();
            settings.Converters.Add(converter);
            var serialized = JsonConvert.SerializeObject(resp, settings);
            var resdict = JsonConvert.DeserializeObject<Dictionary<string, object>>(serialized)!;
            resdict["ywp_user_youkai"] = userYokaiTable.ToString();
            resdict["ywp_user_data"] = userData;
            resdict["ywp_user_youkai_bonus_effect"] = userBonus.ToString();
            resdict["ywp_user_dictionary"] = dictionaryListTable.ToString();
            resdict["ywp_user_youkai_skill"] = userSkillTable.ToString();
            List<string> list = new List<string>();
            list.Add("gachaLotRule");
            //add to response
            if (tutorial_changed)
            {
                resdict["ywp_user_tutorial_list"] = tutorialList;
            }
            if (feverChargeType > 0)
            {
                resdict["rouletteEffect"] = new
                {
                    rouletteEffectType = 0,
                    feverChargeType = feverChargeType,
                    color1Cnt = color1Cnt,
                    color2Cnt = color2Cnt,
                    color3Cnt = color3Cnt,
                    color4Cnt = color4Cnt,
                    color4NormalCnt = 0
                };
            }
            await GeneralUtils.AddTablesToResponse(Consts.EXECUTE_GACHA_TABLES, resdict!, true, deserialized!.Level5UserId!);
            foreach (var table in updated)
                if (table.Key != GlobalGlobuleProgress.Table) resdict[table.Key] = table.Value!;
            if (gachaListForResponse != null)
                resdict["ywp_user_gacha"] = gachaListForResponse;
            var outResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(resdict));
            if (globuleLease != null)
                await UserDataManager.Logic.UserDataManager.SetYwpUserDictDurableAsync(deserialized.Level5UserId!, updated);
            else
                await UserDataManager.Logic.UserDataManager.SetYwpUserDictAsync(deserialized.Level5UserId!, updated);
            await ctx.Response.WriteAsync(outResponse);
            return;
        }
    }
}
