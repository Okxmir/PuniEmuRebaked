using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameStart.DataClasses;
using Puniemu.Src.Utils.GeneralUtils;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.TableParser.DataClasses;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Microsoft.AspNetCore.Mvc.Formatters;
namespace Puniemu.Src.Server.GameServer.Requests.Game.GameStart.Logic
{
    public static class GameStartHandler
    {
        private static void RemoveOpponentsForRareEncounter(
            int stageId, IReadOnlyList<long> rareEnemyIds, List<EnemyYoukai> opponents)
        {
            // Base-game Wicked rare encounters replace the whole regular team.
            // Boss summons and event encounters keep their existing behavior.
            int mapId = stageId / 1000;
            if (WalnutVillageData.IsStage(stageId) && rareEnemyIds.Contains(WalnutVillageData.FailianEnemy))
            {
                if (opponents.Count == 3)
                    opponents.RemoveAt(2);
                return;
            }
            bool isBaseWickedMap = mapId is 1009 or 1010 or 1011 or 1012 or >= 2017 and <= 2023;
            if (rareEnemyIds.Count == 1 &&
                ((isBaseWickedMap && rareEnemyIds[0] is 101203203 or 101203204 or 101203205) ||
                 (stageId == 1012019 && rareEnemyIds[0] == 901201903)))
            {
                opponents.Clear();
                return;
            }

            int rareCount = Math.Min(rareEnemyIds.Count, 3);
            while (opponents.Count + rareCount > 3)
            {
                var weakestEnemy = opponents
                    .OrderBy(x => (x.AttackPower + x.Hp) / 2f)
                    .First();
                opponents.Remove(weakestEnemy);
            }
        }

        static bool haveEnoughHitodama(ref YwpUserData userData)
        {
            bool moreOrEqualThan5 = ((userData.Hitodama + userData.FreeHitodama) >= 5);
            if (userData.Hitodama <= 0 && userData.FreeHitodama <= 0)
            {
                return false;
            }
            if (userData.Hitodama > 0)
            {
                userData.Hitodama -= 1;
            }
            else
            {
                userData.FreeHitodama -= 1;
            }
            bool lessThan5 = ((userData.Hitodama + userData.FreeHitodama) < 5);
            if (moreOrEqualThan5 && lessThan5)
            {
                userData.HitodamaRecoverSec = 900;
            }
            return true;
        }



        static async Task<bool> isFirstClear(long stageId, string gdkey)
        {
            var UserStage = new TableParser<YwpUserStage>((await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_stage"))!);
            var stageIdx = UserStage.FindIndex([stageId.ToString()]);
            if (stageIdx == -1)
            {
                
                UserStage.AddItem(new YwpUserStage { StageId = stageId, StageStatus = 0, Star1 = 0, Star2 = 0, Star3 = 0, Score = 0, NumClear = 0, Unk2 = 0 });
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey, "ywp_user_stage", UserStage.ToString());
                return true;
            }
            else
            {
                if (UserStage.Items[stageIdx].StageStatus == 0)
                {
                    return true;
                }
            }
            return false;
        }

        public static async Task HandleAsync(HttpContext ctx)
        {
            // WIP : the code is rather messy because this .nhn is incomplete and still under development

            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<GameStartRequest>(requestJsonString!);
            if (deserialized == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            if (HalloweenRetirement.IsStage(deserialized.StageId))
            {
                await HalloweenRetirement.RejectAsync(ctx);
                return;
            }
            if (GlobalGlobuleCatalog.IsStage(deserialized.StageId) && !GlobalGlobuleEvent.Enabled)
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                    new MsgBoxResponse("Global Globule is closed.", "Event unavailable"))));
                return;
            }
            var christmas = ScrambleRuntimeBattles.Current;
            if (ScrambleStageCatalog.IsStage(deserialized.StageId) && christmas == null)
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                    new MsgBoxResponse("Christmas Scramble Battle is not open.", "Event unavailable"))));
                return;
            }
            // Capture departure and battle registration share this lease so a
            // reserved member cannot enter a battle between check and start.
            await using var startLease = christmas != null && !string.IsNullOrWhiteSpace(deserialized.Gdkey)
                ? await BattleSessionManager.AcquireAsync(deserialized.Gdkey) : null;
            if (!await BattleDeckSelection.ApplyAsync(ctx, deserialized.Gdkey, deserialized.ActiveDeckId))
                return;
            if (deserialized != null && HospitalMapData.IsUnavailableMap(deserialized.StageId / 1000))
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(new MsgBoxResponse(
                        "The hospital is currently unavailable.", "Map unavailable"))));
                return;
            }
            Console.WriteLine(deserialized.StageId);
            // send bad requests if bad requests send
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized!.Gdkey!, "ywp_user_data");
            var UserStage = new TableParser.Logic.TableParser<YwpUserStage>((await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_stage"))!);
            
            if (deserialized == null || userData == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            if (GlobalGlobuleCatalog.IsStage(deserialized.StageId))
            {
                var deck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(deserialized.Gdkey!, "ywp_user_youkai_deck")).Items.FirstOrDefault();
                long[] members = deck == null ? [] : [deck.MiddleYoukaiId, deck.MiddleLeftYoukaiId,
                    deck.MiddleRightYoukaiId, deck.FarLeftYoukaiId, deck.FarRightYoukaiId];
                if (!GlobalGlobuleEvent.CanStart(deserialized.StageId, UserStage, members))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                        new MsgBoxResponse(
                            GlobalGlobuleEvent.StageLockedMessage(deserialized.StageId),
                            "Stage is locked"))));
                    return;
                }
            }

            var stageInfoIdx = MasterStageData.StageItems.FindIndex(x => x.StageId == deserialized.StageId);
            // Throw error if stage is not in master data before we try to access it
            if (stageInfoIdx == -1)
            {
                var err = new MsgBoxResponse("Puniemu dosent have\nconfig data for this stageId : " + deserialized.StageId.ToString(), "Missing stageId");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }
            if (deserialized.StageId / 1000 == HospitalMapData.MapId &&
                (!HospitalMapData.IsUnlocked(UserStage) ||
                 !UserStage.Items.Any(stage => stage.StageId == deserialized.StageId && stage.StageStatus != 2)))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(new MsgBoxResponse(
                        "Unlock this hospital stage first.", "Stage is locked"))));
                return;
            }

            if (WalnutVillageData.IsStage(deserialized.StageId))
            {
                string? reason = null;
                if (!WalnutVillageData.CanStartStage(UserStage, deserialized.StageId))
                    reason = "Unlock this Walnur Village stage first.";
                else if (WalnutVillageData.HasTribeRestriction(deserialized.StageId))
                {
                    var deck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_deck"));
                    var master = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai");
                    if (!WalnutVillageData.IsAllowedDeck(deserialized.StageId, deck.Items.FirstOrDefault(), master.Items))
                        reason = deserialized.StageId == WalnutVillageData.Hidden35
                            ? "Use only Brave, Tough, Shady or Eerie Yo-kai."
                            : "Use only Charming or Heartful Yo-kai.";
                }
                if (reason != null)
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                        new MsgBoxResponse(reason, "Stage unavailable"))));
                    return;
                }
            }

            if (TerrorEventData.IsEventMap(deserialized.StageId / 1000) &&
                !TerrorEventData.CanStartStage(UserStage, deserialized.StageId))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(new MsgBoxResponse(
                        "Unlock this Terror Time stage first.", "Stage is locked"))));
                return;
            }

            if (deserialized.StageId / 1000 == OrcanosMLairData.MapId)
            {
                var lairDeck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(deserialized.Gdkey!, "ywp_user_youkai_deck"));
                var lairMaster = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai", extractTableData: false);
                if (!OrcanosMLairData.CanStartStage(UserStage, deserialized.StageId) ||
                    !OrcanosMLairData.IsAllowedDeck(deserialized.StageId, lairDeck.Items.FirstOrDefault(), lairMaster.Items))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Use the allowed tribes. To face Orcanos M, clear all five other challenges first.", "Stage unavailable"))));
                    return;
                }
            }

            if (deserialized.StageId / 1000 == MuseumMapData.MapId &&
                !MuseumMapData.CanStartStage(UserStage, deserialized.StageId))
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                    JsonConvert.SerializeObject(new MsgBoxResponse(
                        "Unlock this museum stage first.", "Stage is locked"))));
                return;
            }

            if (deserialized.StageId == MuseumMapData.SecondSecretStageId)
            {
                var museumDeck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<string>(deserialized.Gdkey!, "ywp_user_youkai_deck"));
                var museumMaster = DataManager.Logic.DataManager.GameDataManager
                    .GetMasterTable<YwpMstYoukai>("ywp_mst_youkai", extractTableData: false);
                if (!MuseumMapData.IsAllowedDeck(deserialized.StageId, museumDeck.Items.FirstOrDefault(), museumMaster.Items))
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                        new MsgBoxResponse("Use only Tough, Heartful, Eerie or Slippery Yo-kai.", "Team restriction"))));
                    return;
                }
            }

            if (deserialized.StageId / 1000 == ManorInteriorMapData.MapId)
            {
                bool allowed = ManorInteriorMapData.CanStartStage(UserStage, deserialized.StageId);
                if (allowed && deserialized.StageId == ManorInteriorMapData.RestrictedStageId)
                {
                    var manorDeck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_youkai_deck"));
                    var manorMaster = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai", extractTableData: false);
                    allowed = ManorInteriorMapData.IsAllowedDeck(manorDeck.Items.FirstOrDefault(), manorMaster.Items);
                }
                if (!allowed)
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                        JsonConvert.SerializeObject(new MsgBoxResponse(
                            "Unlock this stage first. Hidden Stage 2 allows only Brave, Mysterious, Charming and Wicked Yo-kai.",
                            "Stage unavailable"))));
                    return;
                }
            }

            ScrambleBattle? christmasBattle = null;
            StageFriendView? christmasFriends = null;
            if (christmas != null)
            {
                try
                {
                    var chosenDeck = new TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<string>(deserialized.Gdkey!, "ywp_user_youkai_deck")).Items.First();
                    long[] members = [chosenDeck.MiddleYoukaiId, chosenDeck.MiddleLeftYoukaiId,
                        chosenDeck.MiddleRightYoukaiId, chosenDeck.FarLeftYoukaiId, chosenDeck.FarRightYoukaiId];
                    await christmas.RequireAvailableMembersAsync(deserialized.Gdkey!, members);
                    if (ScrambleStageCatalog.IsStage(deserialized.StageId))
                    {
                        christmasFriends = await StageFriendData.BuildAsync(deserialized.Gdkey!, deserialized.StageId);
                        var friends = christmasFriends.FriendStages.SingleOrDefault(s => s.StageId == deserialized.StageId)?.List
                            .Select(f => f.UserId) ?? [];
                        christmasBattle = await christmas.PrepareAsync(deserialized.Gdkey!, deserialized.StageId,
                            members.Where(id => id > 0).ToArray(), friends, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    }
                }
                catch (ScrambleException error)
                {
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                        new MsgBoxResponse(error.Message, "Christmas Scramble Battle"))));
                    return;
                }
            }
            // All Christmas access/roster checks run BEFORE consuming a pass or spirit.
            //Use pass
            if (MasterStageData.StageItems[stageInfoIdx].UseActionType == 1)
            {
                var userItemRaw = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Gdkey, "ywp_user_item");
                var userItem = new TableParser<YwpUserItem>(userItemRaw);
                var passItemId = MasterStageData.StageItems[stageInfoIdx].UseActionID;
                var itemIdx = userItem.Items.FindIndex(x => x.ItemId == passItemId);
                //Check if have item
                if (itemIdx != -1 && userItem.Items[itemIdx].Count > 0)
                {
                    userItem.Items[itemIdx].Count--;
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "ywp_user_item", userItem.ToString());
                }
                else
                {
                    var errRes = new MsgBoxResponse("You don't have the pass.", "Error");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errRes)));
                    return;
                }
            }
            else
            {
                if (!haveEnoughHitodama(ref userData))
                {
                    var errRes = new MsgBoxResponse("You don't have enough spirit.", "Not Enough spirit");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errRes)));
                    return;
                }
            }
            
            
            //Construct response
            var res = new GameStartResponse(userData);

            // Get mst and user table
            
            var enemyParams = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_enemy_param"]!)!["tableData"]);
            
                
            var YwpUserYoukaiSkillTab = new TableParser.Logic.TableParser<YwpUserYoukaiSkill>((await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai_skill"))!);
            var YwpUserYoukaiSSkillTab = new TableParser.Logic.TableParser((await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai_strong_skill"))!);

            var mstYokai = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai", extractTableData: false);
            var mstItems = new TableParser<YwpMstItem>(
                DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson(
                    "ywp_mst_item"));
            var UserDeck = new TableParser.Logic.TableParser<YwpUserYoukaiDeck>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai_deck"));
            var tutorialList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<TutorialList>(deserialized!.Gdkey!, "ywp_user_tutorial_list");

            //get current stage info
            var levelData = christmasBattle != null ? christmas!.StageData(deserialized.StageId, christmasBattle) :
                StageDataResolver.Resolve(deserialized.StageId);

            // Throw error if stage doesn't have config info
            if (stageInfoIdx == -1 || levelData == null)
            {
                var err = new MsgBoxResponse("Puniemu dosent have\nconfig data for this stageId : " + deserialized.StageId.ToString(), "Missing stageId");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }
            StageData LevelData = levelData;
                
            // Throw error if enemy list is empty
            if (LevelData.Enemy == null || LevelData.Enemy.Count == 0)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            // Determine if it's was first clear 
            var stageIdx = UserStage.FindIndex([deserialized.StageId.ToString()]);
            if (stageIdx == -1)
            {
                StageManager.AddStage(UserStage, deserialized.StageId);
                stageIdx = StageManager.GetStageIndex(UserStage, deserialized.StageId);
                if (stageIdx == -1)
                {
                    var err = new MsgBoxResponse(
                        "Unable to create the user stage entry for stage " + deserialized.StageId,
                        "Invalid stage data");
                    await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                    return;
                }
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_stage", UserStage.ToString());
                res.IsFirstClear = 1;

            }
            else
            {
                //user_stage status is true if completed, firstClear is the other way around
                if (UserStage.Items[stageIdx].StageStatus == 0)
                {
                    res.IsFirstClear = 1;
                }
                else
                {
                    res.IsFirstClear = 0;
                }
            }


            res.IsFirstClear = (await isFirstClear(deserialized.StageId, deserialized.Gdkey!)) ? 1 : 0;

            // Get deck and user_youkai to get : userYoukaiList info
            var YwpUserYoukaiTab = new TableParser<YwpUserYoukai>((await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_youkai"))!);
            var isSuperShrine = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<bool>(deserialized.Gdkey, "ywp_user_addition");
            // Create EnemyInfoList (Use an new (but imcomplete right now) format)

            var pointDeck = UserDeck.Items[0];
            long[] pointTeam = [pointDeck.MiddleYoukaiId,pointDeck.MiddleLeftYoukaiId,
                pointDeck.MiddleRightYoukaiId,pointDeck.FarLeftYoukaiId,pointDeck.FarRightYoukaiId];
            if (TerrorPointData.IsPointStage(deserialized.StageId))
            {
                await using var terrorLease = startLease == null
                    ? await BattleSessionManager.AcquireAsync(deserialized.Gdkey!) : null;
                await (await TerrorPointProgress.LoadAsync(deserialized.Gdkey!)).SaveAsync(deserialized.Gdkey!);
                res.EventFlag = 1;
                res.EventStatus = 1;
            }
            bool isAfterJibanyan = tutorialList.GetStatus(1, 2) == 1;
            void AddEnemy(long enemyId, int isDefBefriend, double repeatBefriendRatePercent = 0, double baseBefriendRatePercent = 0, int hp = -1, int atk = -1, bool befriendDisabled = false)
            {

                var enemyParamsIdx = enemyParams.FindIndex([enemyId.ToString()]);
                if (hp == -1) hp = int.Parse(enemyParams.Table[enemyParamsIdx][2]);
                if (atk == -1) atk = int.Parse(enemyParams.Table[enemyParamsIdx][3]);
                if (enemyParamsIdx != -1)
                {
                    var item = new EnemyYoukai()
                    {
                        Hp = hp,
                        AttackPower = atk,
                        ActionTurn = int.Parse(enemyParams.Table[enemyParamsIdx][4]),
                        DropItemCount = 0, //todo
                        DropItemID = 0, //todo
                        DropItemType = 0, //todo
                        EnemyID = enemyId,
                        // Flag 1 displays the client's S-Move-max dialog. On stages
                        // with a custom refusal, GameUseItem supplies the message instead.
                        InvalidFoodFlg = befriendDisabled &&
                            !BattleFoodRules.UsesServerRefusal(deserialized.StageId) ? 1 : 0,
                        ReplaceYokaiID = 0, //todo
                        LotTreasureInfoList = new(), //todo
                        LotTreasureFlag = 0, //todo
                        LotItemInfoList = new JValue(string.Empty),
                        EnableFoodInfoList = new(), //todo
                    };

                    var enemyMstYokai = mstYokai.Items.FirstOrDefault(x => x.YoukaiId == long.Parse(enemyParams.Table[enemyParamsIdx][1]));

                    bool befriendable = !befriendDisabled && enemyMstYokai != null && enemyMstYokai.FoodType != 0;
                    
                    var yokaiId = int.Parse(enemyParams.Table[enemyParamsIdx][1]);
                    var skillIdx = YoukaiManager.GetYoukaiSkillIndex(YwpUserYoukaiSkillTab, enemyId);

                    //LB not implemented yet

                    bool isMaxSkill = false;
                    if (skillIdx != -1)
                    {
                        isMaxSkill = YwpUserYoukaiSkillTab.Items[skillIdx].Level >= 7;
                    }
                    var mstYokaiItem = mstYokai.Items.Where(x => x.YoukaiId == yokaiId).FirstOrDefault();
                    var t = YwpUserYoukaiTab.Items.FindIndex(x => x.YoukaiId == yokaiId);
                    var notHaveYokai = t == -1;

                    var autobefriend = !befriendDisabled && isDefBefriend == 1 && notHaveYokai;
                    if (autobefriend)
                    {
                        var yokaiRank = mstYokaiItem.YoukaiRarity;
                        var befrienders = DeckManager.GetBefrienderSpots(UserDeck, mstYokaiItem, YwpUserYoukaiSkillTab);
                        item.LotYoukaiInfoList = LotYoukaiManager.GenerateLotYoukai(befrienders, yokaiRank, isSuperShrine, true);

                    }
                    else if (!(mstYokaiItem == null) && mstYokaiItem.YoukaiRarity != RarityType.RarityNone && befriendable && isAfterJibanyan && !isMaxSkill)
                    {
                        var yokaiRank = mstYokaiItem.YoukaiRarity;
                        var befrienders = DeckManager.GetBefrienderSpots(UserDeck, mstYokaiItem, YwpUserYoukaiSkillTab);
                        float? fixedRepeatRate = repeatBefriendRatePercent > 0
                            ? (float)(repeatBefriendRatePercent / 100d)
                            : null;
                        float? baseRateOverride = baseBefriendRatePercent > 0
                            ? (float)(baseBefriendRatePercent / 100d)
                            : null;
                        if (deserialized.StageId == GlobalGlobuleCatalog.BossStage)
                            baseRateOverride = GlobalGlobuleEvent.BefriendRate(pointTeam);
                        item.LotYoukaiInfoList = LotYoukaiManager.GenerateLotYoukai(befrienders, yokaiRank, isSuperShrine, false, fixedRepeatRate, baseRateOverride,
                            TerrorPointData.CaptureBonus(deserialized.StageId, yokaiId, pointTeam));
                        //Console.WriteLine(JsonConvert.SerializeObject(item.LotYoukaiInfoList));
                    }

                    int reduction = TerrorPointData.ReductionPercent(deserialized.StageId, yokaiId, pointTeam);
                    item.AttackPower = (int)Math.Ceiling(item.AttackPower * (100 - reduction) / 100d);
                    if (christmasBattle != null)
                        item.AttackPower = christmas!.ReducedAttack(item.AttackPower, yokaiId, pointTeam, christmasBattle.Round);
                    res.EnemyYoukaiList.Add(item);
                }
            }
            foreach (EnemyStageEntry i in (LevelData.Enemy))
            {
                AddEnemy(i.EnemyId, i.DefaultBefriends, i.RepeatBefriendRatePercent, i.BaseBefriendRatePercent,
                    befriendDisabled: i.BefriendDisabled);
            }

            // Base-game Wicked rare encounters are solo battles;
            // other encounters retain the three-enemy limit.
            var museumRare = deserialized.StageId / 1000 == MuseumMapData.MapId ? LevelData.RareEncounter : null;
            var museumEnemies = museumRare?.Roll(Random.Shared.NextDouble());
            var rareEnemyIds = museumEnemies?.Select(enemy => enemy.EnemyId).ToArray()
                ?? RareEnemyManager.GetEncounter(deserialized.StageId);
            if (rareEnemyIds.Count > 0 && isAfterJibanyan)
            {
                // Rare encounter HP and attack are the average of the regular
                // opponents so that generic rare enemy parameter rows scale to
                // the stage in which they appear.
                int generalAttackAverage = (int)res.EnemyYoukaiList.Average(x => x.AttackPower);
                int generalHpAverage = (int)res.EnemyYoukaiList.Average(x => x.Hp);

                int rareCount = Math.Min(rareEnemyIds.Count, 3);
                if (museumRare?.ReplaceAll == true)
                    res.EnemyYoukaiList.Clear();
                else
                    RemoveOpponentsForRareEncounter(deserialized.StageId, rareEnemyIds, res.EnemyYoukaiList);

                foreach (var rareEnemyId in rareEnemyIds.Take(rareCount))
                {
                    if (museumRare?.UseOwnStats == true ||
                        rareEnemyId == WalnutVillageData.FailianEnemy ||
                        TerrorEventData.UsesOwnRareStatistics(deserialized.StageId, rareEnemyId))
                        AddEnemy(rareEnemyId, 0);
                    else
                        AddEnemy(rareEnemyId, 0, hp: generalHpAverage, atk: generalAttackAverage);
                }
            }

            // The manor's Tengu replaces Lodo alone and uses its own 9812/190/6
            // parameter row, not the generic rare encounter average.
            var manorRareId = ManorInteriorMapData.RollRareEnemy(deserialized.StageId, Random.Shared.NextDouble());
            if (manorRareId.HasValue && isAfterJibanyan)
            {
                res.EnemyYoukaiList.Clear();
                AddEnemy(manorRareId.Value, 0);
            }

            // The Model Zero crafting materials are shared by all Classic/Wicked
            // enemies in the four maps where those enemies start appearing.
            var modelZeroYoukaiIds = new HashSet<long>();
            var mericanYoukaiIds = new HashSet<long>();
            int currentMapId = deserialized.StageId / 1000;
            if ((currentMapId >= 1009 && currentMapId <= 1012) || currentMapId == 1013)
            {
                var groupRoot = JObject.Parse(DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_group"]);
                var groupRows = groupRoot["data"] as JArray;
                if (groupRows != null)
                {
                    foreach (var row in groupRows)
                    {
                        if (row.Value<int>("youkaiGroupId") == 1)
                        {
                            modelZeroYoukaiIds.Add(row.Value<long>("youkaiId"));
                        }
                        else if (row.Value<int>("youkaiGroupId") == 2)
                        {
                            mericanYoukaiIds.Add(row.Value<long>("youkaiId"));
                        }
                    }
                }
            }

            var groundItemBattle = GroundItemDropManager.CreateBattle(
                deserialized.StageId, pointTeam, YwpUserYoukaiSkillTab);
            // Roll item drops on the server and persist the result with last_enemy.
            // GameEnd will only award this stored result, never an item ID supplied
            // by the client.
            foreach (var enemy in res.EnemyYoukaiList)
            {
                var enemyParamsIdx = enemyParams.FindIndex([enemy.EnemyID.ToString()]);
                if (enemyParamsIdx == -1)
                {
                    continue;
                }

                var youkaiId = long.Parse(enemyParams.Table[enemyParamsIdx][1]);
                var dropEnemyMst = mstYokai.Items.FirstOrDefault(x => x.YoukaiId == youkaiId);
                if (GroundItemDropManager.TryPrepare(groundItemBattle, enemy, LevelData, youkaiId,
                    modelZeroYoukaiIds.Contains(youkaiId) ? dropEnemyMst?.YoukaiKind == 10 ? 39001 : 30040 : 0,
                    currentMapId == 1013 && MasterStageData.StageItems[stageInfoIdx].StageType == 1 &&
                        MasterStageData.StageItems[stageInfoIdx].BossFlag == 0 && mericanYoukaiIds.Contains(youkaiId),
                    dropEnemyMst?.FoodType > 0, mstItems))
                    continue;
                if (LevelData.ItemDrops != null)
                {
                    var matchingDrops = LevelData.ItemDrops.Where(drop =>
                    {
                        bool matchesEnemy = drop.EnemyId == 0 || drop.EnemyId == enemy.EnemyID;
                        bool matchesYoukai = drop.YoukaiId == 0 || drop.YoukaiId == youkaiId;
                        return matchesEnemy && matchesYoukai && drop.ItemId > 0 &&
                            drop.ItemCount > 0 && drop.RatePercent > 0;
                    }).ToList();

                    // Legacy entries remain independent and keep their exact
                    // behavior. They are checked before pooled rewards.
                    foreach (var drop in matchingDrops.Where(x => x.DropPoolId == 0))
                    {
                        var ratePercent = Math.Min(drop.RatePercent, 100d);
                        if (Random.Shared.NextDouble() * 100d < ratePercent)
                        {
                            enemy.DropItemID = drop.ItemId;
                            enemy.DropItemCount = drop.ItemCount;
                            enemy.DropItemType = drop.ItemType;
                            break;
                        }
                    }

                    // Drop pools make a single server-side roll, then select
                    // one weighted reward. This is used by Goldy Bones so his
                    // coin chance can increase between the three boss stages
                    // without accidentally awarding several items at once.
                    if (enemy.DropItemID == 0)
                    {
                        foreach (var pool in matchingDrops
                            .Where(x => x.DropPoolId > 0)
                            .GroupBy(x => x.DropPoolId)
                            .OrderBy(x => x.Key))
                        {
                            var poolRate = Math.Min(pool.First().RatePercent, 100d);
                            if (Random.Shared.NextDouble() * 100d >= poolRate)
                                continue;

                            var weightedDrops = pool.Where(x => x.DropWeight > 0).ToList();
                            var totalWeight = weightedDrops.Sum(x => x.DropWeight);
                            if (totalWeight <= 0)
                                continue;

                            var selection = Random.Shared.NextDouble() * totalWeight;
                            var selectedDrop = weightedDrops[^1];
                            foreach (var candidate in weightedDrops)
                            {
                                selection -= candidate.DropWeight;
                                if (selection < 0)
                                {
                                    selectedDrop = candidate;
                                    break;
                                }
                            }

                            enemy.DropItemID = selectedDrop.ItemId;
                            enemy.DropItemCount = selectedDrop.ItemCount;
                            enemy.DropItemType = selectedDrop.ItemType;
                            break;
                        }
                    }
                }

                if (enemy.DropItemID == 0 && modelZeroYoukaiIds.Contains(youkaiId) &&
                    Random.Shared.NextDouble() * 100d < 10d)
                {
                    var modelZeroEnemyMst = mstYokai.Items.FirstOrDefault(x => x.YoukaiId == youkaiId);
                    bool isWicked = modelZeroEnemyMst?.YoukaiKind == 10;
                    enemy.DropItemID = isWicked ? 39001 : 30040;
                    enemy.DropItemCount = 1;
                    enemy.DropItemType = 1;
                }

                // In the Scrapyard, regular 'Merican Yo-kai can rarely drop the
                // chip used to craft the Yo-kai Watch U1. Hidden and boss stages
                // are excluded, matching the original map rules.
                if (enemy.DropItemID == 0 &&
                    currentMapId == 1013 &&
                    MasterStageData.StageItems[stageInfoIdx].StageType == 1 &&
                    MasterStageData.StageItems[stageInfoIdx].BossFlag == 0 &&
                    mericanYoukaiIds.Contains(youkaiId) &&
                    Random.Shared.NextDouble() * 100d < 10d)
                {
                    enemy.DropItemID = 39005;
                    enemy.DropItemCount = 1;
                    enemy.DropItemType = 1;
                }

                // Ordinary, befriendable enemies may leave a random food item.
                // Special stage drops above keep priority and bosses (FoodType 0)
                // do not use this generic pool.
                var enemyMst = mstYokai.Items.FirstOrDefault(x =>
                    x.YoukaiId == youkaiId);
                if (enemy.DropItemID == 0 &&
                    enemyMst?.FoodType > 0 &&
                    RegularItemDropManager.TryRollBaseFoodDrop(
                        mstItems,
                        out int foodItemId))
                {
                    enemy.DropItemID = foodItemId;
                    enemy.DropItemCount = 1;
                    enemy.DropItemType = 1;
                }
            }
            int mapChip = ItemDropManager.MapChipItem(deserialized.StageId, MasterStageData.StageItems[stageInfoIdx].BossFlag);
            if (mapChip != 0)
                ItemDropManager.PrepareMapChip(mapChip, Random.Shared.NextDouble(), res.EnemyYoukaiList, groundItemBattle);
            foreach (var enemy in res.EnemyYoukaiList)
                if (groundItemBattle?.Enemies.ContainsKey(enemy.EnemyID) != true)
                    enemy.LotItemInfoList = ItemDropManager.CreateGroundDropLot(enemy, pointTeam,
                        RegularItemDropManager.IsFoodItem(mstItems, enemy.DropItemID));
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Gdkey, "last_enemy", res.EnemyYoukaiList);
            void AddToUserYoukaiList(long youkaiId)
            {
                //get index of yokai info in general ywpuseryokai table
                var yokaiInfoIndex = YoukaiManager.GetYoukaiIndex(YwpUserYoukaiTab, youkaiId);
                var YwpUserYoukaiSkillIndex = YwpUserYoukaiSkillTab.FindIndex([youkaiId.ToString()]);
                var YwpUserYoukaiSSkillIndex = YwpUserYoukaiSSkillTab.FindIndex([youkaiId.ToString()]);
                var item = new UserYoukaiItem()
                {
                    YoukaiId = (int)YwpUserYoukaiTab.Items[yokaiInfoIndex].YoukaiId,
                    Hp = YwpUserYoukaiTab.Items[yokaiInfoIndex].Hp,
                    AttackPower = YwpUserYoukaiTab.Items[yokaiInfoIndex].Atk,
                };
                if (YwpUserYoukaiSSkillIndex != -1)
                    item.SSkillLevel = int.Parse(YwpUserYoukaiSSkillTab.Table[YwpUserYoukaiSSkillIndex][1]);
                if (YwpUserYoukaiSkillIndex != -1)
                    item.SkillLevel = YwpUserYoukaiSkillTab.Items[YwpUserYoukaiSkillIndex].Level;
                res.UserYoukaiList.Add(item);
            }

            var currentDeck = UserDeck.Items[0];
            AddToUserYoukaiList(currentDeck.MiddleYoukaiId);
            AddToUserYoukaiList(currentDeck.MiddleLeftYoukaiId);
            AddToUserYoukaiList(currentDeck.MiddleRightYoukaiId);
            AddToUserYoukaiList(currentDeck.FarLeftYoukaiId);
            AddToUserYoukaiList(currentDeck.FarRightYoukaiId);

            var globuleBonuses = await GlobalGlobuleCombat.ReconcileAsync(deserialized.Gdkey!);
            var bonusEffects = globuleBonuses.ToString();
            if (GlobalGlobuleEvent.Enabled)
                GlobalGlobuleCombat.ApplyStats(res.UserYoukaiList, globuleBonuses);
            var tribePercentages = TribeUnityBonus.GetPercentages(
                res.UserYoukaiList.Select(yokai => (long)yokai.YoukaiId), bonusEffects);
            foreach (var yokai in res.UserYoukaiList)
            {
                int percentage = tribePercentages.GetValueOrDefault(yokai.YoukaiId);
                yokai.Hp = TribeUnityBonus.Apply(yokai.Hp, percentage);
                yokai.AttackPower = TribeUnityBonus.Apply(yokai.AttackPower, percentage);
            }

            // Watch effects come from ywp_mst_watch_effect and the matching
            // ywp_mst_youkai_group. HP is returned through the protocol's
            // dedicated aggregate field; attack is applied per Yo-kai.
            int addedHpByWatch = 0;
            int eventScope = TerrorPointData.EventForMap(deserialized.StageId / 1000);
            int teamHpPercent = TerrorPointData.TeamHpPercent(eventScope, pointTeam);
            foreach (var yokai in res.UserYoukaiList)
            {
                WatchStatBonus watchBonus = WatchEffectManager.GetBonus(
                    userData.EquipWatchID,
                    yokai.YoukaiId,
                    yokai.Hp,
                    yokai.AttackPower);
                int eventHpPercent = teamHpPercent + TerrorPointData.MemberHpPercent(eventScope, yokai.YoukaiId);
                addedHpByWatch += watchBonus.Hp + (int)Math.Ceiling(watchBonus.Hp * eventHpPercent / 100d);
                yokai.AttackPower += watchBonus.Attack;
                // HP is summed by the native client. Count each flat team
                // contribution once, on its provider, after percentage boosts.
                // Only response copies change; owned/saved stats stay intact.
                yokai.Hp += (int)Math.Ceiling(yokai.Hp * eventHpPercent / 100d)
                    + TerrorPointData.FlatTeamHp(eventScope, yokai.YoukaiId);
            }
            res.AddHpByWatchEffect = addedHpByWatch;

            // Edit tutorial flg
            if (LevelData.TutorialEdit != null && LevelData.TutorialEdit.TutorialReq != null)
            {
                foreach (TutorialEntry item in LevelData.TutorialEdit.TutorialReq)
                {
                    if (item.FirstClear == 0 || (item.FirstClear == 1 && res.IsFirstClear == 1))
                    {
                        var index = tutorialList.GetTutorialFlgIndex(item.TutorialId, item.TutorialType);
                        if (index == -1)
                        {
                            tutorialList.Entries.Add(item);
                        }
                        //Set the tutorial status
                        tutorialList.EditTutorialFlg(item.TutorialType, item.TutorialId, item.TutorialStatus);
                    }
                }
            }
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_tutorial_list", tutorialList);

            //always seemingly OK on 0
            res.YoukaiHp = 0;

            res.StageType = MasterStageData.StageItems[stageInfoIdx].StageType; //maybe, not sure
            res.BattleType = deserialized.BattleType; //maybe, not sure
            if (christmasBattle != null)
            {
                res.EventFlag = ScrambleBattleProtocol.EventFlag;
                res.EventStatus = ScrambleBattleProtocol.EventStatus(christmasBattle);
                res.BattleType = ScrambleBattleProtocol.BattleType(christmasBattle);
                res.EventPointMaterial = ScrambleBattleProtocol.PointMaterial(christmasBattle);
            }
            // Mystery Way is exposed through the Event map button, but its
            // stages use the regular puzzle rules. Marking them as event
            // battles makes the client construct PuzzleEventData for a
            // ywp_mst event-stage row that does not exist and crashes it.
            //Console.WriteLine(deserialized.StageId);
            // save userdata and send response
            res.RequestID = BattleSessionManager.CreateRequestId();
            if (groundItemBattle != null)
                groundItemBattle.RequestId = res.RequestID;
            if (groundItemBattle != null)
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    deserialized.Gdkey, GroundItemDropBattle.TableName, groundItemBattle);
            else
                await UserDataManager.Logic.UserDataManager.DeleteYwpUserAsync(
                    deserialized.Gdkey, GroundItemDropBattle.TableName);
            var dictionary = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Gdkey!, "ywp_user_dictionary");
            var dictionaryTable = new TableParser.Logic.TableParser(dictionary!);
            res.DictionaryDiff = dictionaryTable.ToString();
            if (startLease != null)
                await startLease.RegisterAsync(res.RequestID, deserialized.StageId, BattleSessionManager.NormalBattle,
                    res.UserYoukaiList.Select(y => (long)y.YoukaiId), christmasBattle);
            else
                await BattleSessionManager.RegisterAsync(deserialized.Gdkey, res.RequestID, deserialized.StageId,
                    BattleSessionManager.NormalBattle, res.UserYoukaiList.Select(y => (long)y.YoukaiId));

            res.UserData = userData;
            var resdict = JsonConvert.DeserializeObject<Dictionary<string,object?>>(JsonConvert.SerializeObject(res));
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Gdkey!, "ywp_user_data", userData);
            
            await GeneralUtils.AddTablesToResponse(Consts.GAME_START_TABLES, resdict!, true, deserialized!.Gdkey!);
            if (GlobalGlobuleEvent.Enabled)
                resdict!["ywp_user_youkai_bonus_effect"] = bonusEffects;
            if (christmasFriends != null)
            {
                // Match the friend vector used for the native gift bonus to the
                // same frozen vector recorded in the server battle snapshot.
                resdict![StageFriendData.MapTable] = christmasFriends.FriendStages;
                resdict[StageFriendData.RankingTable] = christmasFriends.Rankings;
            }
            
            var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(resdict));
            
            ctx.Response.Headers.ContentType = "application/json";
            
            await ctx.Response.WriteAsync(encryptedRes);

        }
    }
}

