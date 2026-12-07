using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>
/// Detached native map/event overlay. Construction never edits the global cache,
/// opens an event clock or unlocks a player's stages. Camera/audio choices are
/// explicit inputs; the shipped Christmas background is visually verified.
/// </summary>
public sealed class ScrambleRuntimeMasters
{
    public const int Version = 2055000673;
    public const int RewardVersion = 2055000698;
    public const int MapVersion = 2055000696;
    public const string ChristmasBackground = "map_m_053.ez";
    public const string ChristmasMapMusic = "ywp_bgm_map_ep04.m4a";
    public const string ChristmasMapButton = "e013_map_btn_20161121_1.png";
    public const string ChristmasPresentImage = "e013_all_image_event01_02.png";
    public const int ChristmasSnowEffect = 2;
    private static readonly string[] TeamNames = ["Jibanyan Santa", "Koma Santa", "Komajiro Santa"];
    private static readonly long[] RegularMascots = [2152000, 2159000, 2159010];
    private static readonly long[] ChristmasMascots = [9000084, 9000085, 9000086];
    private readonly ScrambleCalendar calendar;
    private readonly JArray foreignEvents;
    private readonly JArray foreignMaps;
    private readonly JArray foreignSummaries;
    private readonly JArray maps = new();
    private readonly JArray summaries = new();
    private readonly JObject eventTemplate;
    private readonly JObject contribution;
    private readonly IReadOnlyList<ScrambleRankingReward> rankingRewards;
    private readonly Func<ScrambleGrant, string> rewardName;
    private readonly Dictionary<string, string> versionSources;
    private readonly IReadOnlyDictionary<string, string> additionalMasters;

    /// <summary>
    /// Original background textures match the US video mHcINjrLTyA at 9:12
    /// (illuminated tower, trees and Christmas tree). The model's original path
    /// remains 4.0.4/20171211. Keep the supplied camera and play the original
    /// Christmas song already registered in the native sound manifest.
    /// </summary>
    public static IReadOnlyList<JObject> ShippedScenery(JObject mapTemplate) => Enumerable.Range(0, 3).Select(_ =>
    {
        var map = (JObject)mapTemplate.DeepClone();
        map["backGroundName"] = ChristmasBackground;
        map["bgmName"] = ChristmasMapMusic;
        // APK64 FilterConfigReader's native type 2 is map_ef_snowfilter01.dat.
        map["screenEffectType"] = ChristmasSnowEffect;
        return map;
    }).ToArray();

    public ScrambleRuntimeMasters(ScrambleCalendar calendar, IReadOnlyDictionary<string, string> source,
        IReadOnlyList<JObject> scenery, IReadOnlyList<ScrambleReward> rewards, Func<ScrambleGrant, string> rewardName,
        IReadOnlyDictionary<string, string>? additionalMasters = null,
        IReadOnlyList<ScrambleRankingReward>? rankingRewards = null)
    {
        this.calendar = calendar;
        this.rankingRewards = rankingRewards ?? ScrambleChristmasRewards.RankingAll();
        this.rewardName = rewardName;
        this.additionalMasters = additionalMasters ?? new Dictionary<string, string>();
        if (this.additionalMasters.Keys.Any(k => !k.StartsWith("ywp_mst_", StringComparison.Ordinal)))
            throw new InvalidDataException("Invalid Christmas master name.");
        versionSources = new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" }
            .ToDictionary(name => name, name => source.TryGetValue(name, out string? value) ? value :
                throw new InvalidDataException("Missing native version index: " + name));
        if (scenery.Count != 3) throw new InvalidDataException("Three explicit Christmas scenery definitions are required.");
        var originalEvents = ReadRows(source["ywp_mst_event"]);
        eventTemplate = originalEvents.OfType<JObject>().FirstOrDefault()?.DeepClone() as JObject
            ?? throw new InvalidDataException("Missing native event template.");
        foreignEvents = new(originalEvents.Where(e => e.Value<int>("eventId") != 23).Select(e => e.DeepClone()));
        foreignMaps = new(ReadRows(source["ywp_mst_map"]).Where(m => !ScrambleStageCatalog.IsMap(m.Value<int>("mapId"))).Select(m => m.DeepClone()));
        foreignSummaries = source.TryGetValue("ywp_mst_summary", out string? rawSummary)
            ? new JArray(ReadRows(rawSummary).Where(s => s.Value<int>("summaryId") is < 94 or > 108).Select(s => s.DeepClone())) : new();
        for (int round = 1; round <= 5; round++)
        for (int team = 1; team <= 3; team++)
        {
            var phase = calendar.Round(round);
            var map = (JObject)scenery[team - 1].DeepClone();
            foreach (string required in new[] { "backGroundName", "cameraName", "bgmName" })
                if (string.IsNullOrWhiteSpace(map.Value<string>(required)))
                    throw new InvalidDataException("Missing verified Christmas scenery field: " + required);
            int asset = 62 + team;
            map["mapId"] = phase.MapId(team);
            map["eventId"] = 23;
            map["mapType"] = 3;
            map["mapSubType"] = 1;
            map["mapName"] = "Springdale — " + TeamNames[team - 1];
            map["description"] = "Christmas Present Scramble Battle";
            map["routeName"] = $"map_e_{asset:000}.ez";
            map["miniBackGroundName"] = $"map_image_e{asset:000}.png";
            map["tagName"] = $"map_text_e{asset:000}.png";
            // No normal next-map progression may unlock another team or round.
            foreach (string zero in new[] { "nextMapId", "reverseMapId", "extraMapId", "needFriendPoint", "needYmoney", "needYoukaiId", "needYoukaiLevel" }) map[zero] = 0;
            map["openDt"] = "";
            map["closeDt"] = "";
            map["dayOfWeek"] = "1111111";
            map["sort"] = round * 3 + team;
            maps.Add(map);
            var summary = new JObject { ["summaryId"] = phase.SummaryId(team) };
            for (int n = 1; n <= 5; n++) { summary[$"generalIntParam{n}"] = 0; summary[$"generalStringParam{n}"] = ""; }
            summary["generalIntParam1"] = phase.MapId(team);
            // Native getTeamColor matches either mascot to param2/param4,
            // then returns param3. These identities are reconstructed from the
            // complete original invasion formations, not an archived summary row.
            summary["generalIntParam2"] = RegularMascots[team - 1];
            summary["generalIntParam3"] = team;
            summary["generalIntParam4"] = ChristmasMascots[team - 1];
            summary["generalStringParam1"] = TeamNames[team - 1];
            summaries.Add(summary);
        }
        contribution = ScrambleNativeProjection.ContributionMaster(rewards, rewardName, RewardVersion);
        if (source.TryGetValue("ywp_mst_event_ranking_reward", out string? previousRewards))
            foreach (var foreign in ReadRows(previousRewards).Where(r => r.Value<int>("eventId") != 23))
                ((JArray)contribution["data"]!).Add(foreign.DeepClone());
    }

    public JObject Tables(long now)
    {
        var tables = StoredTables(now);
        // Resource versions are downloaded through getMaster, not alongside
        // every event action. Avoid attaching the complete resource manifest.
        tables.Remove("ywp_mst_version_resource");
        foreach (var property in tables.Properties())
            if (property.Value is JObject wrapper && wrapper["data"] is JArray data) property.Value = data.DeepClone();
        return tables;
    }

    /// <summary>Cache/download representation; native response adapters send only its data arrays.</summary>
    public JObject StoredTables(long now)
    {
        var events = (JArray)foreignEvents.DeepClone();
        var current = calendar.At(now);
        events.Add(Event(0, current, now));
        for (int round = 1; round <= 5; round++) events.Add(Event(round, current, now));
        var rewardMaster = (JObject)contribution.DeepClone();
        // The native preview selects by eventId only. Expose the current round's
        // ranking prizes once, while preserving all contribution claim masters.
        int previewRound = now >= calendar.EndedAt ? 5 : Math.Clamp(current.Round, 1, 5);
        foreach (var row in ScrambleNativeProjection.RankingMaster(rankingRewards, previewRound, rewardName))
            ((JArray)rewardMaster["data"]!).Add(row);
        var result = new JObject {
            ["ywp_mst_event"] = events,
            ["ywp_mst_map"] = new JObject { ["version"] = MapVersion, ["data"] = new JArray(foreignMaps.Concat(maps).Select(m => m.DeepClone())) },
            ["ywp_mst_summary"] = new JObject { ["version"] = Version, ["data"] = new JArray(foreignSummaries.Concat(summaries).Select(s => s.DeepClone())) },
            ["ywp_mst_event_ranking_reward"] = rewardMaster
        };
        foreach (var table in additionalMasters) result[table.Key] = JToken.Parse(table.Value);
        return result;
    }

    public JObject Map(int mapId) => (JObject)(maps.SingleOrDefault(m => m.Value<int>("mapId") == mapId)
        ?? throw new ScrambleException("Unknown Christmas map.")).DeepClone();

    /// <summary>Explicit host installation patch. Does not change resources or the source cache.</summary>
    public IReadOnlyDictionary<string, string> CachePatch(long now)
    {
        var patch = StoredTables(now).Properties().ToDictionary(p => p.Name, p => p.Value.ToString(Newtonsoft.Json.Formatting.None));
        string[] changedMasters = patch.Keys.ToArray();
        // Keep the event, prize, and downloadable asset checksums independent.
        int resourceRevision = patch.TryGetValue("ywp_mst_version_resource", out string? resources)
            ? JObject.Parse(resources).Value<int>("version") : 0;
        int indexRevision = Math.Max(Math.Max(Version, MapVersion), Math.Max(RewardVersion, resourceRevision)) + 1;
        foreach (var index in versionSources)
        {
            var table = JObject.Parse(index.Value);
            var versions = (table.Value<string>("tableData") ?? throw new InvalidDataException("Missing master version rows."))
                .Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|')).ToArray();
            if (versions.Any(r => r.Length != 2 || !int.TryParse(r[1], out _)) || versions.Select(r => r[0]).Distinct().Count() != versions.Length)
                throw new InvalidDataException("Invalid native master version index.");
            var rows = versions.ToDictionary(r => r[0], r => r[1], StringComparer.Ordinal);
            foreach (string master in changedMasters)
                rows[master] = (master switch {
                    "ywp_mst_map" => MapVersion,
                    "ywp_mst_event_ranking_reward" or "ywp_mst_daily_event_mission" => RewardVersion,
                    "ywp_mst_version_resource" => resourceRevision,
                    _ => Version
                })
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (string versionIndex in versionSources.Keys)
                if (rows.ContainsKey(versionIndex)) rows[versionIndex] = indexRevision.ToString(System.Globalization.CultureInfo.InvariantCulture);
            table["tableData"] = string.Join('*', rows.Select(r => r.Key + "|" + r.Value));
            table["version"] = indexRevision;
            patch[index.Key] = table.ToString(Newtonsoft.Json.Formatting.None);
        }
        patch["mstVersionMaster"] = (indexRevision + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return patch;
    }

    public int RequireMap(ScrambleSave save, int mapId, long now)
    {
        var phase = calendar.At(now);
        if (!phase.IsOpen || !save.Rounds.TryGetValue(phase.Round, out var round) || round.Team is < 1 or > 3 || phase.MapId(round.Team) != mapId)
            throw new ScrambleException("Choose your team for the current Christmas round first.");
        return mapId;
    }

    /// <summary>Hide expired/opposing destinations on the wire while retaining all saved progress.</summary>
    public string VisibleUserMaps(string stored, ScrambleSave save, long now)
    {
        stored = GlobalGlobuleEvent.VisibleUserMaps(stored);
        var phase = calendar.At(now);
        int own = phase.IsOpen && save.Rounds.TryGetValue(phase.Round, out var round) && round.Team is >= 1 and <= 3 ? phase.MapId(round.Team) : 0;
        return string.Join('*', stored.Split('*', StringSplitOptions.RemoveEmptyEntries).Where(row => {
            if (!int.TryParse(row.Split('|')[0], out int map)) throw new InvalidDataException("Invalid saved map identity.");
            return !ScrambleStageCatalog.IsMap(map) || map == own;
        }));
    }

    private JObject Event(int number, ScramblePhase current, long now)
    {
        var phase = number == 0 ? current : calendar.Round(number);
        bool open = now >= phase.StartAt && now < phase.EndAt;
        var row = (JObject)eventTemplate.DeepClone();
        foreach (var property in row.Properties().ToArray())
            if (property.Name.StartsWith("generalStringParam", StringComparison.Ordinal)) property.Value = "";
            else if (property.Name.StartsWith("generalIntParam", StringComparison.Ordinal)) property.Value = 0;
        row["eventId"] = 23; row["eventNo"] = number; row["eventType"] = 3;
        row["description"] = "Christmas Present Scramble Battle";
        // Native ranking/result cells use this filename before their generic
        // purple-orb fallback. Reuse the original Christmas presents artwork.
        row["generalStringParam1"] = ChristmasPresentImage;
        row["generalStringParam5"] = "e013"; // Original Christmas team-selection/flag resource prefix.
        row["pointName"] = "Presents";
        row["spPointName"] = "Contribution";
        row["eventName"] = "Christmas Scramble Battle";
        row["eventStatus"] = open ? 1 : 0;
        row["teamEventStatus"] = open ? 1 : 0;
        row["teamEventNo"] = phase.Round;
        row["teamEventDispNum"] = phase.Round.ToString(System.Globalization.CultureInfo.InvariantCulture);
        row["teamEventSummaryIds"] = string.Join('|', Enumerable.Range(1, 3).Select(phase.SummaryId));
        row["teamEventFinalFlg"] = phase.Round == 5 ? 1 : 0;
        // Leave one week for final results and unclaimed rewards; combat stays
        // closed at the exact end of the seventeenth day.
        row["eventButtonHiddenFlg"] = now >= calendar.EndedAt + 7 * 86400L ? 1 : 0;
        row["eventEndSec"] = checked((int)Math.Max(0, (number == 0 ? calendar.EndedAt : phase.EndAt) - now));
        row["phaseId"] = 0; row["phaseType"] = 0;
        row["phaseStartSec"] = checked((int)Math.Max(0, phase.StartAt - now));
        row["phaseEndSec"] = checked((int)Math.Max(0, phase.EndAt - now));
        // APK64 EventButton::initialize takes its image from mapIconName.
        // Only the parent advertises the shortcut; phase rows would create
        // duplicate buttons. Event type 3 keeps the native team-selection path.
        bool showShortcut = number == 0 && now >= calendar.StartedAt && now < calendar.EndedAt + 7 * 86400L;
        row["mapIconName"] = showShortcut ? ChristmasMapButton : "";
        row["mapIconSort"] = 1;
        row["parameter"] = null;
        return row;
    }

    private static JArray ReadRows(string json)
    {
        JToken token = JToken.Parse(json);
        return token as JArray ?? token["data"] as JArray ?? throw new InvalidDataException("Invalid native master table.");
    }
}
