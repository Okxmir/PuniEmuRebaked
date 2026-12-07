using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

public sealed record ScrambleNativeResult(JObject Fields,
    [property: JsonIgnore] ScrambleSave? Save = null,
    [property: JsonIgnore] ScrambleExpedition? Expedition = null,
    [property: JsonIgnore] IReadOnlyList<ScrambleGrant>? Grants = null,
    [property: JsonIgnore] ScrambleStandingsSnapshot? Standings = null);

/// <summary>Validated native request dispatch. Account keys come from the authenticated HTTP adapter.</summary>
public sealed class ScrambleNativeRequests(ScrambleWorkflow workflow, IReadOnlySet<(int EventNo, int TutorialId)> tutorials)
{
    public static readonly string[] Routes = ["mapWarpTeamEvent", "selectTeam", "stealStart", "stealEnd", "stealStop",
        "recvEventReward", "recvEventRewardAll", "getEventRanking", "resultEventRanking", "getEventCondition",
        "updateTeamResultReadFlg", "updateEventTutorialFlg", "getEventMessage"];

    public async Task<ScrambleNativeResult> DispatchAsync(string route, string authenticatedAccountKey, JObject request, long now)
    {
        if (string.IsNullOrWhiteSpace(authenticatedAccountKey) || !Routes.Contains(route, StringComparer.Ordinal))
            throw new ScrambleException("Unknown Scramble request.");
        if (request["eventId"] != null && Integer(request, "eventId") != 23)
            throw new ScrambleException("This request does not belong to Christmas Scramble.");
        int round = OptionalInteger(request, "eventNo", workflow.Calendar.At(now).Round);
        if (round == 0) round = workflow.Calendar.At(now).Round;
        if (round is < 1 or > 5) throw new ScrambleException("Invalid event round.");
        if (route is "selectTeam" or "stealStart" && round != workflow.Calendar.At(now).Round)
            throw new ScrambleException("The event round has changed. Please reopen the event.");
        var fields = new JObject { ["resultCode"] = 0, ["resultType"] = 0, ["nextScreenType"] = 0,
            ["responseCode"] = 0, ["responseCodeEvent"] = 0, ["responseCodeTeamEvent"] = 0 };
        switch (route)
        {
            case "mapWarpTeamEvent":
                var entry = await workflow.OpenEventAsync(authenticatedAccountKey, now);
                return new(fields, entry.Save, Grants: entry.Grants, Standings: entry.Standings);
            case "selectTeam":
                var selected = await workflow.SelectTeamAsync(authenticatedAccountKey, Integer(request, "summaryId"), now);
                int currentRound = workflow.Calendar.At(now).Round;
                fields["mapId"] = workflow.Calendar.At(now).MapId(selected.Save.Round(currentRound).Team);
                return new(fields, selected.Save);
            case "stealStart":
                if (request["userYoukaiList"] is not JArray roster || roster.Count is < 1 or > 5 || roster.Any(r => r is not JObject))
                    throw new ScrambleException("Choose up to five owned Yo-kai.");
                long[] ids = roster.Cast<JObject>().Select(r => (long)Integer(r, "youkaiId")).ToArray();
                // Native stealPower/stealSec are preview values. Do not accept
                // either as authority for presents, duration, loot or rewards.
                var started = await workflow.StartAsync(authenticatedAccountKey, Integer(request, "stealPointId"),
                    OptionalInteger(request, "watchId", 0), ids, now);
                return new(fields, started.Save, started.Value);
            case "stealStop":
                var stopped = await workflow.StopAsync(authenticatedAccountKey, Integer(request, "stealPointId"), now);
                return new(fields, stopped.Save, stopped.Value);
            case "stealEnd":
                var returned = await workflow.ClaimExpeditionAsync(authenticatedAccountKey, Integer(request, "stealPointId"), now);
                return new(fields, returned.Save, returned.Value, returned.Grants);
            case "recvEventReward":
            case "recvEventRewardAll":
                int? rewardNo = route == "recvEventReward" ? Integer(request, "rewardNo") : null;
                var rewards = await workflow.ClaimContributionAsync(authenticatedAccountKey, round, rewardNo, now);
                if (route == "recvEventRewardAll") fields.Merge(ScrambleNativeProjection.ClaimAllReceipt(rewards.Grants));
                else fields["responeCode"] = 0; // Original ResponseRecvEventReward misspelling.
                return new(fields, rewards.Save, Grants: rewards.Grants);
            case "resultEventRanking":
                var ranking = await workflow.ClaimRankingAsync(authenticatedAccountKey, round, now);
                return new(fields, ranking.Save, Grants: ranking.Grants,
                    Standings: await workflow.StandingsAsync(round, now));
            case "getEventRanking":
                return new(fields, Standings: await workflow.StandingsAsync(round, now));
            case "updateTeamResultReadFlg":
                await workflow.ClaimRankingAsync(authenticatedAccountKey, round, now);
                var read = await workflow.MarkResultsReadAsync(authenticatedAccountKey, round, now);
                return new(fields, read.Save);
            case "updateEventTutorialFlg":
                int tutorialEvent = OptionalInteger(request, "eventNo", 0);
                var tutorial = await workflow.RememberTutorialAsync(authenticatedAccountKey, tutorialEvent,
                    Integer(request, "tutorialId"), Integer(request, "tutorialStatus"), tutorials, now);
                return new(fields, tutorial.Save);
            case "getEventMessage":
                fields["eventPlayerMessage"] = "";
                return new(fields);
            default: // mapWarpTeamEvent / getEventCondition: refresh only server-unlocked targets.
                var refreshed = await workflow.RefreshAsync(authenticatedAccountKey, now);
                return new(fields, refreshed.Save);
        }
    }

    private static int OptionalInteger(JObject request, string key, int fallback) => request[key] == null ? fallback : Integer(request, key);
    private static int Integer(JObject request, string key)
    {
        if (request[key] is not JValue { Type: JTokenType.Integer } value ||
            !long.TryParse(value.ToString(System.Globalization.CultureInfo.InvariantCulture), out long number) ||
            number is < int.MinValue or > int.MaxValue)
            throw new ScrambleException("Invalid native request field: " + key);
        return (int)number;
    }
}
