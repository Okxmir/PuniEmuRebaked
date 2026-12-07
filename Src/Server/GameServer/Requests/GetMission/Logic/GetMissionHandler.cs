using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.Server.GameServer.Requests.LevelLockOff.DataClasses;
using System.Text;
using System.Buffers;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GetMission.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.Logic;
using Puniemu.Src.Server.GameServer.Logic;
namespace Puniemu.Src.Server.GameServer.Requests.GetMission.Logic
{
    public class GetMissionHandler
    {
        public static async Task HandleAsync(HttpContext ctx, int alreadyRewardIsAppear)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<CommonRequest>(requestJsonString!)!;
            await using var missionLease = await BattleSessionManager.AcquireAsync(deserialized.Level5UserID);
            var userMission = new TableParser<YwpUserMission>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_mission"));
            var userStage = new TableParser<YwpUserStage>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_stage"));
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data");
            var userIconBudge = new TableParser.Logic.TableParser(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Level5UserID,
                    "ywp_user_icon_budge"));
            await MissionManager.EnsureDailyMissionsAsync(
                deserialized.Level5UserID,
                userMission);
            await MissionManager.RefreshMapStarMissions(
                deserialized.Level5UserID,
                userStage,
                userMission,
                true);
            InfiniteInfernoMissionData.RefreshStageProgress(
                userMission,
                userStage);
            DivineParadiseMissionData.RefreshStageProgress(
                userMission,
                userStage);
            OldMansionMissionData.RefreshStarProgress(
                userMission,
                userStage);
            ManorUsapyonMissionData.RefreshStarProgress(userMission, userStage);
            MuseumMissionData.RefreshStars(userMission, userStage);
            var ownedYoukai = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                deserialized.Level5UserID, "ywp_user_youkai"));
            ManorUsapyonMissionData.RefreshOwnedProgress(userMission, ownedYoukai);
            await ScrambleRuntimeMissions.RefreshAsync(deserialized.Level5UserID, userMission);
            await GlobalGlobuleProgress.RefreshAsync(deserialized.Level5UserID, userMission);
            MissionManager.SortUserMission(userMission, alreadyRewardIsAppear, true);
            MissionManager.ClearNewStatusWhenNothingIsClaimable(userMission);
            MissionManager.UpdateMissionIconBadge(userMission, userIconBudge);
            var res = new GetMissionResponse();
            res.UserData = userData;
            res.UserMission = userMission.ToString();
            res.UserIconBudge = userIconBudge.ToString();
            // The client stores this legacy slot as the daily/event mission
            // master. Sending normal rows here corrupts every daily label.
            res.MstMission = MissionManager.GetMstDailyMission().ToString();
            var marshalledResponse = JsonConvert.SerializeObject(res);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_mission", userMission.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                deserialized.Level5UserID,
                "ywp_user_icon_budge",
                res.UserIconBudge);
            var encryptedResponse = NHNCrypt.Logic.NHNCrypt.EncryptResponse(marshalledResponse);
            await ctx.Response.WriteAsync(encryptedResponse);
        }
    }
}
