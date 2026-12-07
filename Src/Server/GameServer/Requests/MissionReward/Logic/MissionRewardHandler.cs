using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.MissionReward.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.DataClasses;
namespace Puniemu.Src.Server.GameServer.Requests.MissionReward.Logic
{
    public class MissionRewardHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<MissionRewardRequest>(requestJsonString!);
            if (GlobalGlobuleCatalog.IsMission(deserialized.MissionID) && !GlobalGlobuleEvent.Enabled)
            {
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(
                    new MsgBoxResponse("Global Globule is closed.", "Event unavailable"))));
                return;
            }
            if (ScrambleMissionCatalog.IsMission(deserialized.MissionID))
            {
                await ScrambleRuntimeMissions.ClaimSingleAsync(ctx, deserialized.Level5UserID, deserialized.MissionID);
                return;
            }
            await using var missionLease = await BattleSessionManager.AcquireAsync(deserialized.Level5UserID);
            using var globuleEdit = GlobalGlobuleEvent.Enabled && GlobalGlobuleCatalog.IsMission(deserialized.MissionID)
                ? new Puniemu.Src.UserDataManager.Logic.AccountTableEdit(await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(deserialized.Level5UserID)) : null;
            await HalloweenRetirement.ApplyAsync(deserialized.Level5UserID);
            var userMission = new TableParser<YwpUserMission>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_mission"));
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data");
            var userItem = new TableParser<YwpUserItem>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_item"));
            var userYokai = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_youkai"));
            var userSkill = new TableParser<YwpUserYoukaiSkill>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_youkai_skill"));
            var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_youkai_bonus_effect"));
            var userDict = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_dictionary"));
            var userShop = new TableParser<YwpUserShopItemUnlock>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_shop_item_unlock"));
            var userIcon = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_player_icon"));
            var userTitle = new TableParser.Logic.TableParser(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_player_title"));
            var userIconBudge = new TableParser.Logic.TableParser(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Level5UserID,
                    "ywp_user_icon_budge"));
            await MissionManager.EnsureDailyMissionsAsync(
                deserialized.Level5UserID,
                userMission);
            if (GlobalGlobuleCatalog.IsMission(deserialized.MissionID))
                await GlobalGlobuleProgress.RefreshAsync(deserialized.Level5UserID, userMission);
            MissionManager.SortUserMission(userMission, 0, true);
            //Check if have mission
            var uMissionItem = userMission.Items.FirstOrDefault(x => x.MissionID == deserialized.MissionID);
            if (uMissionItem == null)
            {
                var err = new MsgBoxResponse("Can't find mission", "Err");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }

            //Check if mission we supposedly need the reward for is even complete
            if (uMissionItem.IsAppear == 0 || uMissionItem.MissionCompleteStatus != MissionCompleteStatus.CompletePendingReward)
            {
                var err = new MsgBoxResponse("Can't get reward for this mission", "Err");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }

            //Check the reward type
            var mstMissionItem = MissionManager.FindMstMission(
                deserialized.MissionID);
            if (mstMissionItem == null)
            {
                var err = new MsgBoxResponse("Can't find mission", "Err");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }

            var res = new MissionRewardResponse()
            {
                MstMission = MissionManager.GetMstDailyMission().ToString(),
                UserData = userData
            };
            if(mstMissionItem.RewardType == RewardType.YMoney)
            {
                userData.YMoney += mstMissionItem.YMoneySpiritCount;
            }
            else if(mstMissionItem.RewardType == RewardType.Hitodama)
            {
                userData.Hitodama += mstMissionItem.YMoneySpiritCount;
            }
            else if(mstMissionItem.RewardType == RewardType.Icon)
            {
                var existing = userIcon.Table.FirstOrDefault(x => x[0] == mstMissionItem.RewardID.ToString());
                if(existing == null)
                {
                    userIcon.AddRow([mstMissionItem.RewardID.ToString()]);
                }
            }
            else if (mstMissionItem.RewardType == RewardType.Title)
            {
                var existing = userTitle.Table.FirstOrDefault(x => x[0] == mstMissionItem.RewardID.ToString());
                if (existing == null)
                {
                    userTitle.AddRow([mstMissionItem.RewardID.ToString()]);
                }
            }
            else if(mstMissionItem.RewardType == RewardType.Item)
            {
                int itemCount = Math.Max(
                    1,
                    mstMissionItem.YMoneySpiritCount);
                res.Item = new ItemWonPopup()
                {
                    ItemId = mstMissionItem.RewardID,
                    Count = itemCount,
                };
                ItemManager.AddItem(
                    userItem,
                    mstMissionItem.RewardID,
                    itemCount);
            }
            else if(mstMissionItem.RewardType == RewardType.Yokai)
            {
                res.Youkai = new YokaiWonPopup(mstMissionItem.RewardID, userYokai, userSkill);
                await YoukaiManager.AddYoukai(userYokai, mstMissionItem.RewardID, userSkill, userBonus, deserialized.Level5UserID, userMission, true);
                DictionaryManager.EditDictionary(userDict, mstMissionItem.RewardID, true, true);
            }
            else if(mstMissionItem.RewardType == RewardType.AddItemToShop)
            {
                userShop.Items.Add(new() { ItemID = mstMissionItem.RewardID });
            }
            else if(mstMissionItem.RewardType == RewardType.IncreaseMaxFriends)
            {
                userData.FriendMaxCount += 1;
            }
            else
            {
                var err = new MsgBoxResponse("Unsupported reward type.", "Err");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(err)));
                return;
            }

            userData.YMoney += ExtendedTribeMissionData
                .GetSupplementalYMoney(uMissionItem.MissionID);

            uMissionItem.MissionCompleteStatus = MissionCompleteStatus.CompleteRewardAcquired;
            res.UserData = userData;
            res.UserYoukai = userYokai.ToString();
            res.UserSkill = userSkill.ToString();
            res.UserBonus = userBonus.ToString();
            await MissionManager.TryUnlockNextMission(deserialized.MissionID, userMission, userYokai, deserialized.Level5UserID);
            MissionManager.SortUserMission(userMission, 0, false);
            MissionManager.UpdateMissionIconBadge(userMission, userIconBudge);
            // Send the new-step announcement even when that step has no reward
            // ready yet. Consume the transient hint only in the saved table.
            res.UserMission = userMission.ToString();
            MissionManager.ClearDeliveredMissionPopups(userMission);
            var persistedUserMission = userMission.ToString();
            res.UserIconBudge = userIconBudge.ToString();
            res.UserItem = userItem.ToString();
            res.UserShop = userShop.ToString();
            res.UserIcon = userIcon.ToString();
            res.UserTitle = userTitle.ToString();
            res.UserDict = userDict.ToString();
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_data", userData);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_youkai", res.UserYoukai);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_youkai_skill", res.UserSkill);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_youkai_bonus_effect", res.UserBonus);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_player_icon", res.UserIcon);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_player_title", res.UserTitle);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_mission", persistedUserMission);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_icon_budge", res.UserIconBudge);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_item", res.UserItem);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_dictionary", res.UserDict);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_shop_item_unlock", res.UserShop);
            if (globuleEdit != null)
                await UserDataManager.Logic.UserDataManager.CommitAccountTableEditAsync(deserialized.Level5UserID, globuleEdit);
            await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(res)));

        }
    }
}
