using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public static class ScrambleRuntimeUserTables
{
    public static Dictionary<string, object?> Build(IReadOnlyDictionary<string, object?> source, ScrambleSave save,
        IReadOnlyList<ScrambleReward> rewards, int? enterMapId = null)
    {
        string Packed(string key) => source.TryGetValue(key, out var raw) && raw != null ? JToken.FromObject(raw).Value<string>() ?? "" : "";
        var events = new TableParser<YwpUserEvent>(Packed("ywp_user_event"));
        var maps = new TableParser<YwpUserMap>(Packed("ywp_user_map"));
        var stages = new TableParser<YwpUserStage>(Packed("ywp_user_stage"));
        foreach (var pair in save.Rounds)
        {
            if (pair.Key is < 1 or > 5 || pair.Value.Team is < 1 or > 3) throw new ScrambleException("Invalid saved Christmas team.");
            var native = ScrambleNativeProjection.UserEvent(save, pair.Key, rewards);
            var row = events.Items.SingleOrDefault(r => r.EventId == 23 && r.EventNo == pair.Key);
            if (row == null)
            {
                row = new YwpUserEvent { EventId = 23, EventNo = pair.Key, ChanceTimeSec = "0", ChanceTimeOpenFlg = "0",
                    GeneralStringValue1 = "", GeneralStringValue2 = "", GeneralStringValue3 = "", GeneralStringValue4 = "", GeneralStringValue5 = "" };
                events.AddItem(row);
            }
            row.GeneralIntValue1 = native.Value<int>("generalIntValue1");
            row.GeneralIntValue3 = native.Value<int>("generalIntValue3");
            row.GeneralStringValue1 = native.Value<string>("generalStringValue1")!;
            int map = 3901 + (pair.Key - 1) * 3 + pair.Value.Team - 1;
            var ownMap = maps.Items.SingleOrDefault(m => m.MapId == map);
            if (ownMap == null) maps.AddItem(new YwpUserMap { MapId = map, IsUnlocked = 1, FriendCount = 0 });
            else ownMap.IsUnlocked = 1;
            if (!stages.Items.Any(s => s.StageId == map * 1000 + 1)) StageManager.AddStage(stages, map * 1000 + 1);
            foreach (var invasion in pair.Value.StageInvasions)
            {
                var stage = stages.Items.SingleOrDefault(s => s.StageId == invasion.Key);
                if (stage == null) { StageManager.AddStage(stages, invasion.Key); stage = stages.Items.Single(s => s.StageId == invasion.Key); }
                // Native isSpecialAttack compares this eighth field to the
                // opposing summary's Santa mascot. Regular mascots announce
                // normal invasions without enabling the special Santa attack.
                stage.Unk2 = invasion.Value ? (ScrambleRuntimeBattles.Current?.InvasionMarker(invasion.Key)
                    ?? throw new InvalidDataException("Christmas invasion catalog is not installed.")) : 0;
            }
        }
        // Capture/plunder points are not normal next-stage battles. The map
        // needs native user-stage rows as well as the derived steal progress.
        foreach (int point in ScrambleTargets.UnlockedStageIds(save)) StageManager.AddStage(stages, point);
        var result = new Dictionary<string, object?> { ["ywp_user_event"] = events.ToString(), ["ywp_user_map"] = maps.ToString(), ["ywp_user_stage"] = stages.ToString() };
        if (enterMapId is { } destination)
        {
            if (!ScrambleStageCatalog.IsMap(destination)) throw new ScrambleException("Unknown Christmas map.");
            int roundNumber = (destination - 3901) / 3 + 1;
            int team = (destination - 3901) % 3 + 1;
            if (!save.Rounds.TryGetValue(roundNumber, out var joined) || joined.Team != team)
                throw new ScrambleException("Choose your team before entering its Christmas map.");
            if (!source.TryGetValue("ywp_user_data", out var rawUser) || rawUser == null || JToken.FromObject(rawUser) is not JObject user)
                throw new ScrambleException("Account location is missing.");
            int current = user.Value<int?>("nowStageId") ?? 0;
            int slot = current % 1000;
            bool keepPosition = current / 1000 == destination &&
                (slot == 1 || slot is >= 2 and <= 24 && joined.ClearedStages.Contains(current - 1) ||
                 slot is 29 or 30 && joined.HiddenStages.Contains(current));
            // Keep an accessible position on the same map; otherwise enter at
            // its first stage. Clone preserves wallet and imported user fields.
            user["nowStageId"] = keepPosition ? current : destination * 1000 + 1;
            result["ywp_user_data"] = user;
        }
        else if (ScrambleRoundTransition.NeedsStoryReturn(source, save) || ScrambleDevDecember.NeedsStoryReturn(source, save))
        {
            // A native Event button on the old event map only accepts its
            // gotoMap branch. Move back to the ordinary map before restoring
            // the session, so the next Event entry can open team selection.
            var user = JObject.FromObject(source["ywp_user_data"]!);
            user["nowStageId"] = save.StoryStageId is >= 1001001 and < 2000000 ? save.StoryStageId : 1001001;
            result["ywp_user_data"] = user;
        }
        if (ScrambleRuntimeMissions.Enabled)
        {
            var missions = new TableParser<Puniemu.Src.Server.GameServer.DataClasses.Mission.YwpUserMission>(Packed("ywp_user_mission"));
            ScrambleRuntimeMissions.Refresh(missions, save, source);
            var badges = new Puniemu.Src.TableParser.Logic.TableParser(Packed("ywp_user_icon_budge"));
            MissionManager.UpdateMissionIconBadge(missions, badges);
            result["ywp_user_mission"] = missions.ToString();
            result["ywp_user_icon_budge"] = badges.ToString();
        }
        return result;
    }
}
