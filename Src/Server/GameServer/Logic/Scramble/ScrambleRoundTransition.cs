using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>The native notification contains an event ID, not a status code.</summary>
public static class ScrambleRoundTransition
{
    public const int EventId = 23;

    public static int UnreadRound(ScrambleCalendar calendar, ScrambleSave save, long now) =>
        save.Rounds.Where(r => r.Value.Team is >= 1 and <= 3 && !r.Value.ResultsRead &&
            now >= calendar.Round(r.Key).EndAt).Select(r => r.Key).DefaultIfEmpty(0).Min();

    // ResponseCodeTeamEvent writes UserDataManager +0xa00. On map activation,
    // ChkTeamEventResultRequestProcess uses this value in searchEventMaster(id,0)
    // and invokes mapWarpTeamEvent's native results branch. Sending 1/2 here
    // would look up the wrong event; leaving it at zero skips the whole flow.
    public static int Notification(ScrambleCalendar calendar, ScrambleSave save, long now) =>
        UnreadRound(calendar, save, now) == 0 ? 0 : EventId;

    public static ScrambleSave RefreshLocation(ScrambleSave source, ScramblePhase phase,
        IReadOnlyDictionary<string, object?> tables)
    {
        int accessRound = phase.IsEnded ? 6 : phase.Round;
        int current = CurrentStage(tables);
        int story = current is >= 1001001 and < 2000000 ? current : source.StoryStageId;
        if (story is < 1001001 or >= 2000000) story = 1001001;
        if (source.MapAccessRound == accessRound && source.StoryStageId == story) return source;
        var save = source.Copy();
        save.MapAccessRound = accessRound;
        save.StoryStageId = story;
        return save;
    }

    public static bool NeedsStoryReturn(IReadOnlyDictionary<string, object?> tables, ScrambleSave save)
    {
        int map = CurrentStage(tables) / 1000;
        return ScrambleStageCatalog.IsMap(map) && (map - 3901) / 3 + 1 < save.MapAccessRound;
    }

    private static int CurrentStage(IReadOnlyDictionary<string, object?> tables) =>
        tables.TryGetValue("ywp_user_data", out var raw) && raw != null
            ? JToken.FromObject(raw).Value<int?>("nowStageId") ?? 0 : 0;
}
