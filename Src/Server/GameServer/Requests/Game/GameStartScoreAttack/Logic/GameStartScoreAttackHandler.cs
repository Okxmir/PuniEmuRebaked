using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.StartScoreAttack.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Text;
using Puniemu.Src.Server.GameServer.Logic.Scramble;

namespace Puniemu.Src.Server.GameServer.Requests.StartScoreAttack.Logic
{
    public static class StartScoreAttackHandler
    {
        private const int ProbabilityScale = 100000;
        private const int ScoreAttackTimeBallChance = 10000;

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var req = JsonConvert.DeserializeObject<StartScoreAttackRequest>(requestJsonString!);

            if (req == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            var christmas = ScrambleRuntimeBattles.Current;
            await using var startLease = christmas != null && !string.IsNullOrWhiteSpace(req.Level5UserId)
                ? await BattleSessionManager.AcquireAsync(req.Level5UserId) : null;
            if (!await BattleDeckSelection.ApplyAsync(ctx, req.Level5UserId, req.ActiveDeckId))
                return;

            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(req.Level5UserId!, "ywp_user_data");
            if (userData == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            if (userData.Hitodama > 0 || userData.FreeHitodama > 0)
            {
                var scoreAttackId = GetActiveScoreAttackId();
                // Validate and later build from the same saved team snapshot,
                // before charging any spirit, Y-Money or boost inventory.
                var deckData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(req.Level5UserId!, "ywp_user_youkai_deck");
                var youkaiData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(req.Level5UserId!, "ywp_user_youkai");
                if (christmas != null)
                {
                    var deck = new TableParser<YwpUserYoukaiDeck>(deckData).Items.First();
                    try
                    {
                        await christmas.RequireAvailableMembersAsync(req.Level5UserId!,
                            [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId, deck.MiddleRightYoukaiId, deck.FarLeftYoukaiId, deck.FarRightYoukaiId]);
                    }
                    catch (ScrambleException error)
                    {
                        await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                            new MsgBoxResponse(error.Message, "Christmas Scramble Battle"))));
                        return;
                    }
                }
                if (!ScoreAttackDeckRules.IsAllowed(scoreAttackId, deckData, youkaiData))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Your team does not meet this Score Attack's tribe restrictions.",
                            "Tribe Restriction"))));
                    return;
                }
                var itemSelection = await PrepareItemSelectionAsync(
                    req.Level5UserId!,
                    scoreAttackId,
                    req.UseItemList);

                if (itemSelection.ErrorMessage != null)
                {
                    var itemError = new MsgBoxResponse(
                        itemSelection.ErrorMessage, "Score Attack Item");
                    await ctx.Response.WriteAsync(
                        NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                            JsonConvert.SerializeObject(itemError)));
                    return;
                }

                if (userData.YMoney < itemSelection.PurchaseCost)
                {
                    var moneyError = new MsgBoxResponse(
                        $"You need {itemSelection.PurchaseCost} Y-Money " +
                        "for the selected boosts.",
                        "Not Enough Y-Money");
                    await ctx.Response.WriteAsync(
                        NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                            JsonConvert.SerializeObject(moneyError)));
                    return;
                }

                foreach (var itemId in itemSelection.InventoryItems)
                {
                    var userItem = itemSelection.UserItems.Items.First(
                        item => item.ItemId == itemId);
                    userItem.Count--;
                }
                userData.YMoney -= itemSelection.PurchaseCost;

                if (userData.Hitodama > 0)
                {
                    userData.Hitodama -= 1;
                }
                else
                {
                    if (userData.FreeHitodama == 5)
                    {
                        userData.HitodamaRecoverSec = 900;
                    }
                    userData.FreeHitodama -= 1;
                }

                var res = new StartScoreAttackResponse(userData);
                
                var requestId = BattleSessionManager.CreateRequestId();
                res.RequestId = requestId;

                // Always use the rotation advertised by initScoreAttack. Old clients can
                // keep the previous ID in memory, so trusting the request here can make
                // them load an enemy group that is not present in their master data.
                res.ScoreAttackId = scoreAttackId;
                res.FreePlayFlg = req.FreePlayFlg ?? 0;
                res.ItemValue = itemSelection.ItemValue;

                try
                {
                    var youkaiSkillData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(req.Level5UserId!, "ywp_user_youkai_skill");
                    var youkaiStrongSkillData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(req.Level5UserId!, "ywp_user_youkai_strong_skill");
                    var bonusEffectData = (await GlobalGlobuleCombat.ReconcileAsync(req.Level5UserId!)).ToString();

                    if (deckData != null && youkaiData != null)
                    {
                        BuildUserYoukaiList(
                            res,
                            deckData,
                            youkaiData,
                            youkaiSkillData ?? string.Empty,
                            youkaiStrongSkillData ?? string.Empty,
                            bonusEffectData ?? string.Empty,
                            userData.EquipWatchID);
                    }

                    if (startLease != null)
                        await startLease.RegisterAsync(requestId, scoreAttackId, BattleSessionManager.ScoreAttackBattle,
                            res.UserYoukaiList.Select(y => Convert.ToInt64(y["youkaiId"])));
                    else await BattleSessionManager.RegisterAsync(
                        req.Level5UserId!,
                        requestId,
                        scoreAttackId,
                        BattleSessionManager.ScoreAttackBattle,
                        res.UserYoukaiList.Select(y => Convert.ToInt64(y["youkaiId"])));
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        req.Level5UserId!, $"sa_continues_{requestId}", 0);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        req.Level5UserId!, $"sa_items_{requestId}",
                        itemSelection.SelectedItemIds);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        req.Level5UserId!, "ywp_user_item",
                        itemSelection.UserItems.ToString());
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(req.Level5UserId!, "ywp_user_data", userData);

                    try
                    {
                        foreach (var itemId in itemSelection.SelectedItemIds)
                        {
                            await MissionManager.UpdateProgress(
                                req.Level5UserId!,
                                Puniemu.Src.Server.GameServer.DataClasses
                                    .Mission.MissionType
                                    .UseSpecificItemInBattle,
                                itemId);
                        }
                        if (itemSelection.SelectedItemIds.Count > 0)
                        {
                            await MissionManager.UpdateProgress(
                                req.Level5UserId!,
                                Puniemu.Src.Server.GameServer.DataClasses
                                    .Mission.MissionType.UseTotalItems,
                                itemSelection.SelectedItemIds.Count);
                        }
                    }
                    catch (Exception missionException)
                    {
                        Console.WriteLine(
                            "[StartScoreAttack] Item mission update skipped: " +
                            missionException.Message);
                    }

                    var resDict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res))!;

                    List<string> tables = new()
                    {
                        "ywp_mst_bonus_block_lot",
                        "ywp_user_event",
                        "ywp_user_item", 
                        "ywp_user_youkai_bonus_effect",
                        "ywp_mst_youkai_bonus_effect_exclude",
                        "ywp_user_dictionary",
                        "ywp_mst_score_attack_breed",
                        "ywp_mst_big_boss",
                        "ywp_mst_score_attack_youkai_assist",
                        "ywp_mst_event",
                        "ywp_mst_youkai_pos_effect_exclude",
                        "ywp_mst_big_boss_effect",
                        "ywp_mst_score_attack",
                        "ywp_mst_game_const"
                    };

                    resDict["enemyYoukaiOrderList"] = BuildEnemyYoukaiOrderList(res.ScoreAttackId);
                    resDict["continueInfoList"] = BuildContinueInfoList();

                    await GeneralUtils.AddTablesToResponse(tables, resDict!, true, req.Level5UserId!);

                    // The weekly protocol stores this response under its dedicated
                    // Score Attack lottery. Keep the normal Bonus Ball odds, but
                    // replace 10% of each successful roll with the matching Time Ball
                    // (1 -> 11, 2 -> 12, 3 -> 13). The global lottery remains intact
                    // for every other battle mode.
                    resDict["ywp_mst_bonus_block_lot"] =
                        BuildScoreAttackBonusBlockLot();

                    var marshalledResponse = JsonConvert.SerializeObject(resDict);
                    var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
                    ctx.Response.Headers.ContentType = "application/json";
                    await ctx.Response.WriteAsync(encryptedResponse);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[StartScoreAttack] Error for {req.Level5UserId}: {ex}");
                    await GeneralUtils.SendBadRequest(ctx);
                    return;
                }
            }
            else
            {
                var errorResponse = new MsgBoxResponse("You don't have enough spirit.", "Not Enough Spirit");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errorResponse)));
            }
        }

        private static JArray BuildScoreAttackBonusBlockLot()
        {
            var root = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_bonus_block_lot"]);
            var sourceRows = root["data"] as JArray
                ?? throw new FormatException(
                    "ywp_mst_bonus_block_lot is missing its data array.");
            var scoreAttackRows = new JArray();

            foreach (var token in sourceRows)
            {
                if (token is not JObject sourceRow)
                {
                    continue;
                }

                int bonusBlockId = sourceRow.Value<int>("bonusBlockId");
                int probability = sourceRow.Value<int>("prob");

                // Only the three natural Bonus Ball sizes have matching Time Balls.
                if (bonusBlockId is < 1 or > 3)
                {
                    scoreAttackRows.Add(sourceRow.DeepClone());
                    continue;
                }

                int timeBallProbability = (int)Math.Round(
                    probability *
                    (ScoreAttackTimeBallChance / (double)ProbabilityScale),
                    MidpointRounding.AwayFromZero);
                int normalBallProbability = probability - timeBallProbability;

                var normalBallRow = (JObject)sourceRow.DeepClone();
                normalBallRow["prob"] = normalBallProbability;
                scoreAttackRows.Add(normalBallRow);

                var timeBallRow = (JObject)sourceRow.DeepClone();
                timeBallRow["bonusBlockId"] = bonusBlockId + 10;
                timeBallRow["prob"] = timeBallProbability;
                scoreAttackRows.Add(timeBallRow);
            }

            return scoreAttackRows;
        }

        private static async Task<ScoreAttackItemSelection>
            PrepareItemSelectionAsync(
                string gdkey,
                int scoreAttackId,
                IReadOnlyList<JToken> rawItems)
        {
            var selectedItemIds = ExtractSelectedItemIds(rawItems)
                .Distinct()
                .ToList();
            int[] itemOrder = [40001, 40002, 40003, 40004];

            if (selectedItemIds.Any(itemId => !itemOrder.Contains(itemId)))
            {
                return ScoreAttackItemSelection.Error(
                    "An invalid Score Attack boost was selected.");
            }

            var scoreAttackItemRoot = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_score_attack_item"]);
            var itemDefinitions =
                scoreAttackItemRoot["data"]?
                    .ToObject<List<ScoreAttackItemDefinition>>() ?? [];
            var activeDefinitions = itemDefinitions
                .Where(item => item.ScoreAttackId == scoreAttackId)
                .ToDictionary(item => item.ItemId);

            if (selectedItemIds.Any(itemId =>
                    !activeDefinitions.ContainsKey(itemId)))
            {
                return ScoreAttackItemSelection.Error(
                    "This boost is not available for the current Score Attack.");
            }

            var userItemRaw =
                await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(gdkey, "ywp_user_item");
            var userItems = new TableParser<YwpUserItem>(userItemRaw);
            var inventoryItems = new List<int>();
            var purchaseCost = 0;

            foreach (var itemId in selectedItemIds)
            {
                var inventoryItem = userItems.Items.FirstOrDefault(
                    item => item.ItemId == itemId);
                if (inventoryItem?.Count > 0)
                {
                    inventoryItems.Add(itemId);
                }
                else
                {
                    purchaseCost += activeDefinitions[itemId].Price;
                }
            }

            var masterItems = new TableParser<YwpMstItem>(
                DataManager.Logic.DataManager.GameDataManager
                    .GetTableStringFromJson("ywp_mst_item"));
            var itemValues = itemOrder.Select(itemId =>
            {
                if (!selectedItemIds.Contains(itemId))
                {
                    return 0;
                }

                return masterItems.Items.FirstOrDefault(
                    item => item.ItemID == itemId)?.ItemParam ?? 0;
            });

            return new ScoreAttackItemSelection
            {
                SelectedItemIds = selectedItemIds,
                InventoryItems = inventoryItems,
                PurchaseCost = purchaseCost,
                ItemValue = string.Join("|", itemValues),
                UserItems = userItems
            };
        }

        private static List<int> ExtractSelectedItemIds(
            IReadOnlyList<JToken> rawItems)
        {
            var result = new List<int>();

            foreach (var token in rawItems)
            {
                if (token.Type == JTokenType.Integer)
                {
                    result.Add(token.Value<int>());
                    continue;
                }

                if (token.Type == JTokenType.Object)
                {
                    var itemId = token["itemId"] ?? token["id"];
                    if (itemId?.Type == JTokenType.Integer)
                    {
                        result.Add(itemId.Value<int>());
                    }
                    continue;
                }

                if (token.Type != JTokenType.String)
                {
                    continue;
                }

                foreach (var value in token.Value<string>()!
                    .Split(['|', ','], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(value, out var itemId))
                    {
                        result.Add(itemId);
                    }
                }
            }

            return result;
        }

        private sealed class ScoreAttackItemDefinition
        {
            [JsonProperty("itemId")]
            public int ItemId { get; set; }

            [JsonProperty("price")]
            public int Price { get; set; }

            [JsonProperty("scoreAttackId")]
            public int ScoreAttackId { get; set; }
        }

        private sealed class ScoreAttackItemSelection
        {
            public List<int> SelectedItemIds { get; set; } = [];
            public List<int> InventoryItems { get; set; } = [];
            public int PurchaseCost { get; set; }
            public string ItemValue { get; set; } = "0|0|0|0";
            public TableParser<YwpUserItem> UserItems { get; set; } =
                new("");
            public string? ErrorMessage { get; set; }

            public static ScoreAttackItemSelection Error(string message)
            {
                return new ScoreAttackItemSelection
                {
                    ErrorMessage = message
                };
            }
        }

        private static void BuildUserYoukaiList(
            StartScoreAttackResponse response,
            string deckData,
            string youkaiData,
            string youkaiSkillData,
            string youkaiStrongSkillData,
            string bonusEffectData,
            int equippedWatchId)
        {
            try
            {
                var youkaiParser = new TableParser.Logic.TableParser(youkaiData);
                var youkaiSkillParser =
                    new TableParser.Logic.TableParser<YwpUserYoukaiSkill>(
                        youkaiSkillData);
                var youkaiStrongSkillParser =
                    new TableParser.Logic.TableParser(youkaiStrongSkillData);
                string[] userDeck = deckData.Split('|');
                var team = new List<UserYoukaiItem>();
                var tribePercentages = TribeUnityBonus.GetPercentages(
                    userDeck.Skip(1).Take(5).Select(long.Parse), bonusEffectData);

                for (int i = 1; i <= 5 && i < userDeck.Length; i++)
                {
                    var youkaiId = userDeck[i];
                    var yokaiInfoIndex = youkaiParser.FindIndex(new[] { youkaiId });
                    
                    if (yokaiInfoIndex != -1)
                    {
                        var skillIndex = youkaiSkillParser.FindIndex(
                            new[] { youkaiId });
                        var strongSkillIndex =
                            youkaiStrongSkillParser.FindIndex(
                                new[] { youkaiId });
                        var skillLevel = skillIndex == -1
                            ? 1
                            : youkaiSkillParser.Items[skillIndex].Level;
                        var strongSkillLevel = strongSkillIndex == -1
                            ? 1
                            : int.Parse(
                                youkaiStrongSkillParser.Table[
                                    strongSkillIndex][1]);

                        team.Add(new UserYoukaiItem
                        {
                            YoukaiId = int.Parse(youkaiId), SkillLevel = skillLevel,
                            SSkillLevel = strongSkillLevel,
                            Hp = int.Parse(youkaiParser.Table[yokaiInfoIndex][3]),
                            AttackPower = int.Parse(youkaiParser.Table[yokaiInfoIndex][4])
                        });
                    }
                }

                if (GlobalGlobuleEvent.Enabled)
                    GlobalGlobuleCombat.ApplyStats(team, new TableParser<YwpUserYoukaiBonusEffect>(bonusEffectData));
                response.UserYoukaiList = new List<Dictionary<string, object>>();
                foreach (var member in team)
                {
                    int tribePercentage = tribePercentages.GetValueOrDefault(member.YoukaiId);
                    member.Hp = TribeUnityBonus.Apply(member.Hp, tribePercentage);
                    member.AttackPower = TribeUnityBonus.Apply(member.AttackPower, tribePercentage);
                    WatchStatBonus watchBonus = WatchEffectManager.GetBonus(
                        equippedWatchId, member.YoukaiId, member.Hp, member.AttackPower);
                    response.AddHpByWatchEffect += watchBonus.Hp;
                    response.UserYoukaiList.Add(new Dictionary<string, object>
                    {
                        ["youkaiId"] = member.YoukaiId, ["skillLv"] = member.SkillLevel,
                        ["sSkillLv"] = member.SSkillLevel, ["hp"] = member.Hp,
                        ["atkPower"] = member.AttackPower + watchBonus.Attack
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BuildUserYoukaiList] Error: {ex}");
                response.UserYoukaiList = new List<Dictionary<string, object>>();
            }
        }

        private static int GetActiveScoreAttackId()
        {
            var raw = DataManager.Logic.DataManager.GameDataManager!
                .GamedataCache["ywp_mst_score_attack"];
            var rows = JsonConvert.DeserializeObject<List<Dictionary<string, object>>>(raw);
            if (rows == null || rows.Count == 0 ||
                !rows[0].TryGetValue("scoreAttackId", out var value))
            {
                throw new FormatException("ywp_mst_score_attack has no active rotation.");
            }

            return Convert.ToInt32(value);
        }

        private static List<Dictionary<string, object>> BuildEnemyYoukaiOrderList(
            int scoreAttackId)
        {
            var enemyRoot = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_youkai_enemy_param"]);
            if (enemyRoot == null ||
                !enemyRoot.TryGetValue("tableData", out var enemyTableData))
            {
                throw new FormatException(
                    "ywp_mst_youkai_enemy_param has no tableData.");
            }

            // Score Attack 1001 uses enemy group 5301, 1002 uses 5302, etc.
            // The last two digits hold the slot, preceded by the wave number.
            long groupBase = ((long)scoreAttackId + 4300L) * 100000L;
            var waves = new SortedDictionary<int, List<Dictionary<string, object>>>();
            var enemyParser = new TableParser.Logic.TableParser(enemyTableData);

            foreach (var row in enemyParser.Table)
            {
                if (row.Length < 5 ||
                    !long.TryParse(row[0], out var enemyId) ||
                    enemyId <= groupBase ||
                    enemyId >= groupBase + 100000)
                {
                    continue;
                }

                int waveNumber = (int)((enemyId - groupBase) / 100);
                if (waveNumber < 1 ||
                    !int.TryParse(row[2], out var hp) ||
                    !int.TryParse(row[3], out var attackPower) ||
                    !int.TryParse(row[4], out var actionTurn))
                {
                    continue;
                }

                if (!waves.TryGetValue(waveNumber, out var enemyList))
                {
                    enemyList = new List<Dictionary<string, object>>();
                    waves[waveNumber] = enemyList;
                }

                enemyList.Add(new Dictionary<string, object>
                {
                    ["actionTurn"] = actionTurn,
                    ["hp"] = hp,
                    ["atkPower"] = attackPower,
                    ["enemyId"] = enemyId
                });
            }

            // All configured waves must be contiguous and contain 1 to 3 enemies.
            if (waves.Count < 3 ||
                Enumerable.Range(1, waves.Count).Any(number =>
                    waves.GetValueOrDefault(number)?.Count is not (>= 1 and <= 3)))
            {
                throw new FormatException(
                    $"Score Attack {scoreAttackId} must have at least three complete waves with 1 to 3 enemies each.");
            }

            return waves.Select(wave => new Dictionary<string, object>
            {
                ["addTime"] = 0,
                ["addScore"] = 0,
                ["enemyYoukaiList"] = wave.Value.OrderBy(enemy =>
                    Convert.ToInt64(enemy["enemyId"])).ToList()
            }).ToList();
        }

        private static List<Dictionary<string, object>> BuildContinueInfoList()
        {
            return new List<Dictionary<string, object>>
            {
                new Dictionary<string, object>
                {
                    ["continueNum"] = 1,
                    ["needMoney"] = 300,
                    ["addTime"] = 5,
                    ["recoveryValue"] = 100000
                },
                new Dictionary<string, object>
                {
                    ["continueNum"] = 2,
                    ["needMoney"] = 500,
                    ["addTime"] = 5,
                    ["recoveryValue"] = 100000
                }
            };
        }
    }
}
