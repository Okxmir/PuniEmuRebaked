using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.MissionReward.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.MissionRewardAll.DataClasses;

namespace Puniemu.Src.Server.GameServer.Requests.MissionRewardAll.Logic
{
    public class MissionRewardAllHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<MissionRewardRequest>(requestJsonString!);

            await using var missionLease = await BattleSessionManager.AcquireAsync(deserialized.Level5UserID);
            await HalloweenRetirement.ApplyAsync(deserialized.Level5UserID);
            var christmasGrants = await ScrambleRuntimeMissions.ClaimAllOnLeaseAsync(deserialized.Level5UserID);
            using var globuleEdit = GlobalGlobuleEvent.Enabled
                ? new Puniemu.Src.UserDataManager.Logic.AccountTableEdit(await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(deserialized.Level5UserID)) : null;
            // Replicate SingleRewardHandler's load sequence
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
            await GlobalGlobuleProgress.RefreshAsync(deserialized.Level5UserID, userMission);
            MissionManager.SortUserMission(userMission, 0, true);

            // Find all missions awaiting reward and call the single-reward handler for each.
            // We isolate the HttpContext here is shared across awaits, but since we serialize them
            // sequentially and never re-enter the request body, it's safe to reuse ctx for the final write.
            var pending = userMission.Items
                .Where(x => !ScrambleMissionCatalog.IsMission(x.MissionID) && x.IsAppear != 0 && x.MissionCompleteStatus == MissionCompleteStatus.CompletePendingReward)
                .Take(10)
                .ToList();

            var receivedRewards = christmasGrants.Select(g => new MissionRewardAllRecieve {
                LimitOver = false, ItemType = (RewardType)g.Type, ItemID = checked((int)g.Id), ItemCount = g.Count }).ToList();

            foreach (var pendingMission in pending)
            {
                // Replicate the data-mutation logic of MissionRewardHandler (everything after the request checks).
                // Since HttpContext request body is already consumed, we mimic by calling the same reward logic
                // inline rather than re-invoking the full handler (which would re-read the body).
                var mstMissionItem = MissionManager.FindMstMission(
                    pendingMission.MissionID);
                if (mstMissionItem == null) continue;

                if (mstMissionItem.RewardType == RewardType.YMoney)
                {
                    userData.YMoney += mstMissionItem.YMoneySpiritCount;
                }
                else if (mstMissionItem.RewardType == RewardType.Hitodama)
                {
                    userData.Hitodama += mstMissionItem.YMoneySpiritCount;
                }
                else if (mstMissionItem.RewardType == RewardType.Icon)
                {
                    var existing = userIcon.Table.FirstOrDefault(x => x[0] == mstMissionItem.RewardID.ToString());
                    if (existing == null) userIcon.AddRow([mstMissionItem.RewardID.ToString()]);
                }
                else if (mstMissionItem.RewardType == RewardType.Title)
                {
                    var existing = userTitle.Table.FirstOrDefault(x => x[0] == mstMissionItem.RewardID.ToString());
                    if (existing == null) userTitle.AddRow([mstMissionItem.RewardID.ToString()]);
                }
                else if (mstMissionItem.RewardType == RewardType.Item)
                {
                    ItemManager.AddItem(
                        userItem,
                        mstMissionItem.RewardID,
                        Math.Max(1, mstMissionItem.YMoneySpiritCount));
                }
                else if (mstMissionItem.RewardType == RewardType.Yokai)
                {
                    await YoukaiManager.AddYoukai(userYokai, mstMissionItem.RewardID, userSkill, userBonus, deserialized.Level5UserID, userMission, true);
                    DictionaryManager.EditDictionary(userDict, mstMissionItem.RewardID, true, true);
                }
                else if (mstMissionItem.RewardType == RewardType.AddItemToShop)
                {
                    userShop.Items.Add(new() { ItemID = mstMissionItem.RewardID });
                }
                else if (mstMissionItem.RewardType == RewardType.IncreaseMaxFriends)
                {
                    userData.FriendMaxCount += 1;
                }

                userData.YMoney += ExtendedTribeMissionData
                    .GetSupplementalYMoney(pendingMission.MissionID);

                pendingMission.MissionCompleteStatus = MissionCompleteStatus.CompleteRewardAcquired;
                receivedRewards.Add(new MissionRewardAllRecieve
                {
                    LimitOver = false,
                    ItemType = mstMissionItem.RewardType,
                    ItemID = mstMissionItem.RewardID,
                    ItemCount = mstMissionItem.RewardType is RewardType.YMoney or RewardType.Hitodama
                        ? mstMissionItem.YMoneySpiritCount
                        : mstMissionItem.RewardType == RewardType.Item
                            ? Math.Max(1, mstMissionItem.YMoneySpiritCount)
                            : 1,
                });
                await MissionManager.TryUnlockNextMission(pendingMission.MissionID, userMission, userYokai, deserialized.Level5UserID);
            }

            MissionManager.SortUserMission(userMission, 0, false);
            MissionManager.UpdateMissionIconBadge(userMission, userIconBudge);

            // Keep ShowNewPopup in the response so the APK can display the
            // newly unlocked missions after the Claim All receipt. It is only
            // a transient client hint: the persisted table is cleared below
            // so the Missions notification cannot remain stuck afterwards.
            var responseUserMission = userMission.ToString();

            var res = new MissionRewardAllResponse()
            {
                MstMission = MissionManager.GetMstDailyMission().ToString(),
                UserData = userData,
                RecieveList = receivedRewards,
                UserMission = responseUserMission,
                UserIconBudge = userIconBudge.ToString(),
                UserYoukai = userYokai.ToString(),
                UserSkill = userSkill.ToString(),
                UserBonus = userBonus.ToString(),
                UserItem = userItem.ToString(),
                UserShop = userShop.ToString(),
                UserIcon = userIcon.ToString(),
                UserTitle = userTitle.ToString(),
                UserDict = userDict.ToString()
            };

            MissionManager.ClearDeliveredMissionPopups(userMission);
            var persistedUserMission = userMission.ToString();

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
