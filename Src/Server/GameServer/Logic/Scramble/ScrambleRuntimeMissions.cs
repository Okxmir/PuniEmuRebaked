using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public static class ScrambleRuntimeMissions
{
    public static bool Enabled => ScrambleRuntimeBattles.Current != null;
    public static string MasterRows(Func<ScrambleGrant, string> name) => string.Join('*', ScrambleDecemberMissions.All.Select(m => {
        var grant = m.Grant;
        return $"{m.Id}|3|{m.Title}|{m.Description}|||1|0|0|0|0|1|0|0|0|{name(grant)}|{grant.Type}|{grant.Id}|{grant.Count}|0";
    }));

    public static void Refresh(TableParser<YwpUserMission> table, ScrambleSave save,
        IReadOnlyDictionary<string, object?> accountTables)
    {
        foreach (var old in table.Items.Where(m => ScrambleMissionCatalog.IsMission(m.MissionID)))
        { old.IsAppear = 0; old.NewStatus = MissionNewStatus.None; }
        if (!ScrambleRuntimeFeature.IsButtonVisible(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ||
            ScrambleRuntimeBattles.Current is not { } current) return;
        var progress = new ScrambleDecemberMissions.Progress(save, accountTables, current.SpiritCommunity?.Sent ?? 0);
        foreach (var mission in ScrambleDecemberMissions.All)
        {
            if (!ScrambleDecemberMissions.Unlocked(save, mission)) continue;
            var row = table.Items.SingleOrDefault(m => m.MissionID == mission.Id);
            if (row == null) { row = new() { MissionID = mission.Id, SeqNo = 3000000 + mission.Id }; table.Items.Add(row); }
            bool acquired = ScrambleDecemberMissions.Claimed(save, mission.Id);
            row.MissionParamTarget = mission.Target;
            row.MissionParamProgress = checked((int)Math.Min(mission.Target, progress.Get(mission)));
            row.MissionCompleteStatus = acquired ? MissionCompleteStatus.CompleteRewardAcquired :
                row.MissionParamProgress >= row.MissionParamTarget ? MissionCompleteStatus.CompletePendingReward : MissionCompleteStatus.NotComplete;
            row.IsAppear = acquired ? 0 : 3;
            row.NewStatus = row.MissionCompleteStatus == MissionCompleteStatus.CompletePendingReward ? MissionNewStatus.ShowNewTag : MissionNewStatus.None;
        }
    }

    public static async Task RefreshAsync(string key, TableParser<YwpUserMission> table)
    {
        if (!Enabled)
        {
            foreach (var old in table.Items.Where(m => ScrambleMissionCatalog.IsMission(m.MissionID)))
            { old.IsAppear = 0; old.NewStatus = MissionNewStatus.None; }
            return;
        }
        var tables = await UDM.GetEntireUserData(key);
        Refresh(table, ScrambleRuntimeRepository.ReadSave(tables), tables);
    }

    public static async Task<IReadOnlyList<ScrambleGrant>> ClaimAllOnLeaseAsync(string key)
    {
        if (ScrambleRuntimeBattles.Current is not { } current) return [];
        return (await current.Workflow.ClaimDecemberMissionsAsync(key, null, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            current.SpiritCommunity?.Sent ?? 0, accountLeaseHeld: true)).Grants;
    }

    public static async Task ClaimSingleAsync(HttpContext context, string key, int id)
    {
        JObject response;
        try
        {
            var current = ScrambleRuntimeBattles.Current ?? throw new ScrambleException("Christmas missions are unavailable.");
            if (!ScrambleDecemberMissions.IsMission(id)) throw new ScrambleException("This Christmas mission has ended.");
            var result = await current.Workflow.ClaimDecemberMissionsAsync(key, id, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), current.SpiritCommunity?.Sent ?? 0);
            // Re-read while holding the common lease so a concurrent battle
            // cannot splice together different versions of the wallet/tables.
            await using var lease = await BattleSessionManager.AcquireAsync(key);
            var tables = await UDM.GetEntireUserData(key);
            response = JObject.FromObject(new CommonResponse());
            string[] allowed = ["ywp_user_data", "ywp_user_item", "ywp_user_mission", "ywp_user_icon_budge", "ywp_user_youkai",
                "ywp_user_youkai_skill", "ywp_user_youkai_bonus_effect", "ywp_user_dictionary", "ywp_user_player_icon", "ywp_user_player_title"];
            foreach (var table in tables.Where(t => allowed.Contains(t.Key, StringComparer.Ordinal)))
                if (table.Value != null) response[table.Key] = JToken.FromObject(table.Value);
            response["ywp_mst_mission"] = MissionManager.GetMstDailyMission().ToString();
            response["responseRewardStatus"] = 1;
            response["rewardUpMissionIdList"] = new JArray();
            var grant = result.Grants.FirstOrDefault();
            response["item"] = grant?.Type == 1 ? JObject.FromObject(new ItemWonPopup { ItemId = grant.Id, Count = grant.Count }) : null;
        }
        catch (ScrambleException error) { response = JObject.FromObject(new MsgBoxResponse(error.Message, "Christmas mission")); }
        await context.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(response.ToString(Formatting.None)));
    }
}
