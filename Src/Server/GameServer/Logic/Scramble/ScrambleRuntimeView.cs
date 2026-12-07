using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Native public view. Private saves and departure loot rolls never become response tables.</summary>
public sealed class ScrambleRuntimeView(ScrambleWorkflow workflow, IScrambleRepository repository,
    IReadOnlyList<ScrambleReward> rewards, Func<long, JObject> masterTables,
    Func<string, Task<IReadOnlySet<string>>> mutualFriends,
    Func<ScrambleExpedition, string> expeditionDeck, ScrambleRuntimeMasters? mapMasters = null,
    Func<ScrambleGrant, string>? rewardName = null)
{
    private static readonly string[] AccountTables = ["ywp_user_data", "ywp_user_map", "ywp_user_stage",
        "ywp_user_youkai", "ywp_user_youkai_skill", "ywp_user_youkai_bonus_effect", "ywp_user_dictionary",
        "ywp_user_item", "ywp_user_player_icon", "ywp_user_player_title", "ywp_user_mission", "ywp_user_icon_budge"];

    public async Task<JObject> RenderAsync(string route, string key, JObject request, ScrambleNativeResult result, long now)
    {
        var account = await repository.ReadAsync(key);
        var save = account.Save;
        var phase = workflow.Calendar.At(now);
        int round = request.Value<int?>("eventNo") ?? phase.Round;
        if (round == 0) round = phase.Round;
        if (route is "mapWarpTeamEvent" or "selectTeam") round = phase.Round;
        int unreadRound = ScrambleRoundTransition.UnreadRound(workflow.Calendar, save, now);
        if (route == "mapWarpTeamEvent" && unreadRound != 0) round = unreadRound;
        var response = (JObject)result.Fields.DeepClone();
        // Direct event entry already presents the unread results itself. Other
        // native requests must notify the map process when a round expired
        // while a ranking, capture, or another event screen was open.
        response["responseCodeTeamEvent"] = route == "mapWarpTeamEvent" ? 0 :
            ScrambleRoundTransition.Notification(workflow.Calendar, save, now);
        foreach (string name in AccountTables)
            if (account.Tables.TryGetValue(name, out var table) && table != null) response[name] = JToken.FromObject(table);
        if (mapMasters != null && response["ywp_user_map"]?.Type == JTokenType.String)
            response["ywp_user_map"] = mapMasters.VisibleUserMaps(response.Value<string>("ywp_user_map")!, save, now);
        foreach (var property in masterTables(now).Properties())
        {
            if (!property.Name.StartsWith("ywp_mst_", StringComparison.Ordinal))
                throw new InvalidDataException("Only public master tables may be supplied to the native event view.");
            response[property.Name] = property.Value.DeepClone();
        }
        var events = UserEventWire.FromStored(account.Tables.GetValueOrDefault("ywp_user_event"));
        foreach (var old in events.Where(r => r.Value<int>("eventId") == 23).ToArray()) old.Remove();
        foreach (int number in save.Rounds.Keys.Append(phase.Round).Distinct().Order())
            events.Add(ScrambleNativeProjection.UserEvent(save, number, rewards));
        response["ywp_user_event"] = events;
        response["ywp_user_event_condition"] = account.Tables.GetValueOrDefault("ywp_user_event_condition") is { } conditions
            ? JToken.FromObject(conditions) : new JArray();
        response["ywp_user_steal_progress"] = ScrambleProgressWire.Table(save, now, expeditionDeck);
        response["ywp_user_event_tutorial"] = TutorialTable(account.Tables.GetValueOrDefault("ywp_user_event_tutorial"), save);

        ScrambleStandingsSnapshot? standings = null;
        if (route is "mapWarpTeamEvent" or "selectTeam" or "getEventRanking" or "resultEventRanking" or "stealEnd")
        {
            standings = result.Standings ?? await workflow.StandingsAsync(round, now);
            int start = request.Value<int?>("rowStart") ?? 1, count = request.Value<int?>("rowCnt") ?? 50;
            response.Merge(ScrambleNativeProjection.Rankings(standings, account.PublicId, await mutualFriends(key), start, count,
                workflow.Calendar.Round(round).EndAt, now));
        }
        if (standings != null && now >= workflow.Calendar.Round(round).EndAt &&
            (route == "resultEventRanking" || route == "mapWarpTeamEvent" && unreadRound != 0))
        {
            // Native getSummaryRankByTeamId resolves the parent event's summary
            // IDs even while the result staging is presenting an older round.
            // Keep that transient parent on the displayed result round; the
            // acknowledgement/next entry sends the current parent again. Do not
            // change the shared master cache or the persistent event calendar.
            var parent = (response["ywp_mst_event"] as JArray)?.OfType<JObject>()
                .SingleOrDefault(e => e.Value<int>("eventId") == 23 && e.Value<int>("eventNo") == 0);
            if (parent != null)
            {
                parent["teamEventNo"] = round;
                parent["teamEventDispNum"] = round.ToString(CultureInfo.InvariantCulture);
                parent["teamEventSummaryIds"] = string.Join('|', standings.Teams.OrderBy(t => t.Team).Select(t => t.SummaryId));
                parent["teamEventFinalFlg"] = round == 5 ? 1 : 0;
            }
        }
        if (route == "mapWarpTeamEvent")
        {
            save.Rounds.TryGetValue(phase.Round, out var joined);
            // Original TeamRequestProcess::callSuccess branches on responseCode:
            // 0 gotoMap, 1 introductory movie then team selection, 2 results.
            // responseCodeTeamEvent is not the field used by this dispatch.
            response["responseCode"] = unreadRound != 0 ? 2 : !phase.IsOpen ? 4 : joined?.Team is >= 1 and <= 3 ? 0 : 1;
            response["eventId"] = 23;
            response["eventNo"] = round;
            response["mapId"] = phase.IsOpen && joined?.Team is >= 1 and <= 3 ? phase.MapId(joined.Team) : 0;
            response["teamEventDispNum"] = round.ToString(CultureInfo.InvariantCulture);
            response["recommendSummaryId"] = standings!.Teams.OrderBy(t => t.Presents).ThenBy(t => t.SummaryId).First().SummaryId;
            response["rewardCategList"] = new JArray(Enum.GetValues<ScrambleRankingKind>().Select(kind =>
            {
                save.Receipts.TryGetValue($"ranking:{round}:{kind}", out var receipt);
                return new JObject { ["rewardCateg"] = kind == ScrambleRankingKind.Team ? 1 : 2,
                    ["rewardList"] = new JArray((receipt?.Grants ?? []).Select(g => new JObject {
                        // The misspelling is the original APK field name.
                        ["rewrdName"] = rewardName?.Invoke(g) ?? "Reward", ["rewardType"] = g.Type,
                        ["rewardId"] = g.Id, ["rewardCnt"] = g.Count, ["dispUnit"] = g.Type is 3 or 4 ? 0 : 1 })) };
            }));
            response["teamEventFinalFlg"] = round == 5 ? 1 : 0;
            response["finalPhase"] = round == 5 ? 1 : 0;
            response["countingDate"] = DateTimeOffset.FromUnixTimeSeconds(workflow.Calendar.Round(round).EndAt).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (route == "recvEventReward" && result.Grants?.FirstOrDefault() is { } single)
        {
            response["item"] = single.Type == 1 ? new JObject { ["isLimitOver"] = 0, ["itemId"] = single.Id, ["cnt"] = single.Count } : null;
            int rewardNo = request.Value<int>("rewardNo");
            if (save.Receipts.TryGetValue($"contribution:{round}:{rewardNo}", out var receipt) && receipt.YoukaiPopups.FirstOrDefault() is { } popup)
                response["youkai"] = popup.DeepClone();
        }
        if (route == "resultEventRanking" && standings != null)
        {
            var self = standings.Players.FirstOrDefault(p => p.UserId == account.PublicId);
            response["eventType"] = 3;
            response["eventPlayType"] = 0;
            response["truncateItemList"] = new JArray();
            response["eventRankingResultList"] = new JArray(Enum.GetValues<ScrambleRankingKind>().Select(kind =>
            {
                save.Receipts.TryGetValue($"ranking:{round}:{kind}", out var receipt);
                return new JObject { ["rankTarget"] = kind == ScrambleRankingKind.Team ? 1 : 2, ["difficulty"] = 0,
                    ["rank"] = self == null ? 0 : kind == ScrambleRankingKind.Individual ? self.Rank : standings.Teams.Single(t => t.Team == self.Team).Rank,
                    ["score"] = self?.Contribution ?? 0, ["rewardList"] = new JArray((receipt?.Grants ?? []).Select(g => new JObject {
                        ["rewardType"] = g.Type, ["rewardId"] = g.Id })) };
            }));
        }
        if (route == "stealEnd" && result.Expedition is { } returned)
            response.Merge(ScrambleNativeProjection.ExpeditionResult(save.Expeditions[returned.PointId], standings!, account.PublicId, result.Grants ?? []));
        return response;
    }

    private static string TutorialTable(object? stored, ScrambleSave save)
    {
        if (stored is JArray array)
            stored = string.Join('*', array.Select(r => $"{r.Value<int>("eventId")}|{r.Value<int>("eventNo")}|{r.Value<int>("tutorialId")}|{r.Value<int>("tutorialStatus")}"));
        string packed = stored is JValue value ? value.Value<string>() ?? "" : stored?.ToString() ?? "";
        var rows = packed.Split('*', StringSplitOptions.RemoveEmptyEntries).Where(r => r.Split('|')[0] != "23").ToList();
        foreach (var tutorial in save.TutorialStates.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            string[] id = tutorial.Key.Split(':');
            if (id.Length != 2 || !int.TryParse(id[0], out int number) || !int.TryParse(id[1], out int tutorialId))
                throw new InvalidDataException("Invalid saved event tutorial identity.");
            rows.Add($"23|{number}|{tutorialId}|{tutorial.Value}");
        }
        return string.Join('*', rows);
    }
}
