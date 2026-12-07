using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;
using Puniemu.Src.Server.GameServer.Logic.Scramble;

namespace Puniemu.Src.Server.GameServer.Requests.Event.GetEventMaster.Logic
{
    public static class GetEventMasterHandler
    {
        private static readonly string[] EventTables =
        [
            "ywp_mst_event",
            "ywp_mst_map",
            "ywp_mst_stage",
            "ywp_mst_stage_condition",
            "ywp_mst_event_block",
            "ywp_mst_event_friend_bonus",
            "ywp_mst_event_point_buff",
            "ywp_mst_event_point_buff_lv",
            "ywp_mst_event_point_trade",
            "ywp_mst_event_point_trade_release",
            "ywp_mst_event_stage_assist",
            "ywp_mst_event_tutorial",
            "ywp_mst_event_tutorial_message",
            "ywp_mst_event_youkai_assist",
            "ywp_user_data",
            "ywp_user_map",
            "ywp_user_stage",
            "ywp_user_event",
            "ywp_user_event_condition",
            "ywp_user_event_point_trade",
            "ywp_user_event_ranking_reward",
            "ywp_user_event_tutorial",
            "ywp_user_steal_progress",
            "ywp_user_icon_budge"
        ];

        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            string encryptedRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);

            string? requestJson = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encryptedRequest);
            var request = JsonConvert.DeserializeObject<CommonRequest>(requestJson!);
            if (request == null || string.IsNullOrWhiteSpace(request.Level5UserID))
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            string gdkey = request.Level5UserID;
            var christmasRuntime = ScrambleRuntimeBattles.Current is { Masters: not null } running ? running : null;
            if (christmasRuntime != null)
                await christmasRuntime.Workflow.RefreshAsync(gdkey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            // Refresh takes the same lease internally. Acquire it afterwards,
            // then keep native progress reads/writes serialized with battles and claims.
            await using var eventLease = christmasRuntime != null || GlobalGlobuleEvent.Enabled
                ? await BattleSessionManager.AcquireAsync(gdkey) : null;
            await HalloweenRetirement.ApplyAsync(gdkey);
            await GlobalGlobuleEvent.ReturnAccountToStoryAsync(gdkey);

            // Event maps use the regular user_map/user_stage tables.  Only the
            // first map and first stage are opened initially; the standard
            // GameEnd progression unlocks the rest in order.
            var userMap = new TableParser<YwpUserMap>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_map"));
            var userStage = new TableParser<YwpUserStage>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_stage"));
            var userEvent = new TableParser<YwpUserEvent>(
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_event") ?? "");

            if (MysteryWayAccess.IsEnabled)
            {
                EnsureMap(userMap, 4001, 1);
                EnsureMap(userMap, 4002, 0);
                EnsureMap(userMap, 4003, 0);

                if (StageManager.GetStageIndex(userStage, 4001001) == -1)
                    StageManager.AddStage(userStage, 4001001);

                if (!userEvent.Items.Any(x => x.EventId == 1))
                {
                    userEvent.AddItem(new YwpUserEvent
                    {
                        EventId = 1,
                        EventNo = 1,
                        GeneralIntValue1 = 1,
                        ChanceTimeSec = "",
                        ChanceTimeOpenFlg = "",
                        GeneralStringValue1 = "",
                        GeneralStringValue2 = "",
                        GeneralStringValue3 = "",
                        GeneralStringValue4 = "",
                        GeneralStringValue5 = ""
                    });
                }
            }
            else
            {
                // Keep stage/event progress, but do not expose any Mystery Way
                // destination through the Teleport menu while the event is hidden.
                userMap.Items.RemoveAll(
                    map => MysteryWayAccess.IsMysteryWayMap(map.MapId));
            }

            await RetiredEventCleanup.ApplyAsync(gdkey, userEvent);
            TerrorEventData.EnsureUnlocked(userMap, userStage, userEvent);
            GlobalGlobuleEvent.EnsureMap(userMap, userStage);
            (await TerrorPointProgress.LoadAsync(gdkey)).ApplyToUserEvents(userEvent);

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_map", userMap.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_stage", userStage.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                gdkey, "ywp_user_event", userEvent.ToString());

            var common = new CommonResponse
            {
                ResultCode = 0,
                ResultType = 0,
                NextScreenType = 0
            };
            // CommonResponse.ToDictionary only walks public fields and would
            // omit its result properties. Serialize normally so the client
            // always receives resultCode/resultType/nextScreenType.
            var response = JsonConvert.DeserializeObject<Dictionary<string, object?>>(
                JsonConvert.SerializeObject(common))!;

            // Read tables independently so older imported saves that do not yet
            // contain every optional event table produce null entries instead of
            // throwing while the Event screen opens.
            await GeneralUtils.AddTablesToResponse(EventTables, response, false, gdkey);
            response["ywp_user_map"] = GlobalGlobuleEvent.VisibleUserMaps(userMap.ToString());
            response["ywp_user_stage"] = GlobalGlobuleEvent.VisibleUserStages(userStage.ToString());
            response["ywp_user_event"] = UserEventWire.FromRows(userEvent.Items);
            response["eventMapIds"] = (MysteryWayAccess.IsEnabled
                ? new long[] { 4001, 4002, 4003 } : Array.Empty<long>())
                .Concat(TerrorEventData.IsEnabled ? TerrorEventData.OrderedMapIds.Select(id => (long)id) : [])
                .Concat(TerrorEventData.IsEnabled ? new long[] { OrcanosMLairData.MapId } : [])
                .Concat(GlobalGlobuleEvent.Enabled ? [GlobalGlobuleCatalog.MapId] : Array.Empty<long>())
                .ToArray();
            response["eventPlayerMessage"] = "";
            if (ScrambleRuntimeBattles.Current is { Masters: { } christmasMasters } christmas)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var save = await christmas.ReadSaveAsync(gdkey);
                foreach (var property in christmasMasters.Tables(now).Properties()) response[property.Name] = property.Value;
                string storedMaps = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_map") ?? "";
                response["ywp_user_map"] = christmasMasters.VisibleUserMaps(storedMaps, save, now);
                response["ywp_user_stage"] = GlobalGlobuleEvent.VisibleUserStages(
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(gdkey, "ywp_user_stage"));
                response["ywp_user_event"] = UserEventWire.FromStored(
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<object>(gdkey, "ywp_user_event"));
                var phase = christmas.Workflow.Calendar.At(now);
                response["teamEventButtonHiddenFlg"] = ScrambleRuntimeFeature.IsButtonVisible(now) ? 0 : 1;
                if (phase.IsOpen && save.Rounds.TryGetValue(phase.Round, out var joined) && joined.Team is >= 1 and <= 3)
                    response["eventMapIds"] = ((long[])response["eventMapIds"]!).Append((long)phase.MapId(joined.Team)).ToArray();
            }

            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(
                JsonConvert.SerializeObject(response)));
        }

        private static void EnsureMap(TableParser<YwpUserMap> userMap, long mapId, int unlocked)
        {
            int index = MapManager.GetMapIndex(userMap, mapId);
            if (index == -1)
            {
                userMap.AddItem(new YwpUserMap
                {
                    MapId = mapId,
                    IsUnlocked = unlocked,
                    FriendCount = 0
                });
                return;
            }

            if (unlocked == 1)
                MapManager.UpdateMap(userMap, mapId, 1);
        }
    }
}
