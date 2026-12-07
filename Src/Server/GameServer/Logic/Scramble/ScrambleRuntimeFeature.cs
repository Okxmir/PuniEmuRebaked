using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Data = Puniemu.Src.DataManager.Logic.DataManager;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>One canonical build for both instances; each keeps its own database and event calendar.</summary>
public sealed class ScrambleRuntimeFeature
{
    public required ScrambleRuntimeBattles Battles { get; init; }
    public required ScrambleRuntimeHttp Http { get; init; }
    public required ScrambleBalance Balance { get; init; }
    public required IReadOnlyDictionary<string, string> CachePatch { get; init; }

    public static bool SupportsInstance(bool isWibWob, bool isDev, bool? enabled)
    {
        return isWibWob && enabled == true;
    }

    public static bool IsButtonVisible(long now) => ScrambleRuntimeBattles.Current is { } current &&
        now >= current.Workflow.Calendar.StartedAt && now < current.Workflow.Calendar.EndedAt + 7 * 86400L;

    public static string PublicMasterJson(string name, string fallback) => name == "ywp_mst_event" && ScrambleRuntimeBattles.Current is { Masters: { } overlay }
        ? overlay.StoredTables(DateTimeOffset.UtcNow.ToUnixTimeSeconds())[name]!.ToString(Formatting.None) : fallback;

    public static bool ReturnToStoryIfPaused(YwpUserData data, IReadOnlyDictionary<string, object?>? tables)
    {
        if (!IsPausedMap(data.CurrentStageID / 1000))
            return false;
        int story = tables != null && tables.TryGetValue(ScrambleSave.StorageTable, out var raw) && raw != null &&
            JToken.FromObject(raw) is JObject saved ? saved.Value<int?>(nameof(ScrambleSave.StoryStageId)) ?? 0 : 0;
        data.CurrentStageID = story is >= 1001001 and < 2000000 ? story : 1001001;
        return true;
    }

    public static bool IsPausedMap(long id) => Data.IsWibWob && ScrambleRuntimeBattles.Current == null && id is >= 3901 and <= 3915;

    public static string VisibleUserMaps(string? packed)
    {
        packed = GlobalGlobuleEvent.VisibleUserMaps(packed);
        if (!Data.IsWibWob || ScrambleRuntimeBattles.Current != null) return packed;
        return string.Join('*', (packed ?? "").Split('*', StringSplitOptions.RemoveEmptyEntries)
            .Where(row => !long.TryParse(row.Split('|', 2)[0], out long id) || !IsPausedMap(id)));
    }

    public static void Configure(WebApplication app)
    {
        if (!SupportsInstance(Data.IsWibWob, Data.DevInstanceMode, app.Configuration.GetValue<bool?>("ScrambleChristmasEnabled")))
        {
            if (Data.IsWibWob) HidePausedMaps(Data.GameDataManager.GamedataCache);
            return;
        }
        if (app.Configuration.GetValue<bool>(ScrambleDevDecember.Switch) && !Data.DevInstanceMode)
        {
            HidePausedMaps(Data.GameDataManager.GamedataCache);
            Console.Error.WriteLine("[Christmas Scramble] DEV fresh run refused: DevInstanceMode with the dedicated PostgreSQL database is required.");
            return;
        }
        ScrambleDevDecember.Select(app.Configuration.GetValue<bool>(ScrambleDevDecember.Switch), Data.DevInstanceMode);
        var feature = Create(app.Environment.ContentRootPath, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Data.GameDataManager.GamedataCache);
        foreach (var entry in feature.CachePatch) Data.GameDataManager.GamedataCache[entry.Key] = entry.Value;
        ScrambleRuntimeBattles.Install(feature.Battles);
        feature.Http.MapRoutes(app);
        Console.WriteLine("[Christmas Scramble] Players event ready; persistent five-round calendar loaded.");
        if (ScrambleDevDecember.IsEnabled)
        {
            var calendar = feature.Battles.Workflow.Calendar;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Console.WriteLine($"[Christmas Scramble] DEV December test: round={calendar.At(now).Round} open={calendar.At(now).IsOpen} startedAt={calendar.StartedAt}.");
        }
    }

    private static void HidePausedMaps(System.Collections.Concurrent.ConcurrentDictionary<string, string> cache)
    {
        const int pauseRevision = 2055000609;
        var root = JObject.Parse(cache["ywp_mst_map"]);
        var maps = (JArray)root["data"]!;
        foreach (var row in maps.Where(row => IsPausedMap(row.Value<long>("mapId"))).ToArray()) row.Remove();
        int revision = Math.Max(pauseRevision, root.Value<int>("version"));
        root["version"] = revision;
        cache["ywp_mst_map"] = root.ToString(Formatting.None);
        foreach (string name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = JObject.Parse(cache[name]);
            index["tableData"] = string.Join('*', index.Value<string>("tableData")!.Split('*').Select(row =>
                row.StartsWith("ywp_mst_map|", StringComparison.Ordinal) ? $"ywp_mst_map|{revision}" : row));
            index["version"] = Math.Max(revision, index.Value<int>("version"));
            cache[name] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(revision, int.Parse(cache["mstVersionMaster"])).ToString();
    }

    // Construction can be tested offline: no account, database or HTTP listener
    // is opened here. Only the explicitly supplied event-state directory is used.
    public static ScrambleRuntimeFeature Create(string root, long now, IReadOnlyDictionary<string, string> cache)
    {
        string Packed(string key) => JObject.Parse(cache[key]).Value<string>("tableData")
            ?? throw new InvalidDataException("Missing packed Christmas master: " + key);
        var stages = new ScrambleStageCatalog(cache["ywp_mst_stage"], cache["ywp_mst_youkai_enemy_param"],
            cache["ywp_mst_event_stage_assist"], cache["ywp_mst_stage_condition"]);
        var assistMaster = ScrambleChristmasBonuses.DecemberMaster(cache["ywp_mst_event_youkai_assist"]);
        var bonuses = ScrambleChristmasBonuses.FromMaster(assistMaster);
        var calculator = new ScrambleExpeditionCalculator(Packed("ywp_mst_youkai_compatibility"),
            Packed("ywp_mst_steal_compatibility_bonus"), Packed("ywp_mst_steal_skill_bonus"));
        var youkai = new Puniemu.Src.TableParser.Logic.TableParser<YwpMstYoukai>(Packed("ywp_mst_youkai")).Items.ToDictionary(y => (long)y.YoukaiId);
        var itemNames = Packed("ywp_mst_item").Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|'))
            // The shipped item master contains a few historical duplicate IDs;
            // use the same first-match rule as the ordinary item manager.
            .GroupBy(r => long.Parse(r[0], System.Globalization.CultureInfo.InvariantCulture)).ToDictionary(g => g.Key, g => g.First()[2]);
        string Name(ScrambleGrant grant) => grant.Type switch {
            1 => itemNames.TryGetValue(grant.Id, out var name) ? name : throw new InvalidDataException("Unknown Christmas item."),
            2 => youkai.TryGetValue(grant.Id, out var master) ? master.YoukaiName ?? "Yo-kai" : throw new InvalidDataException("Unknown Christmas Yo-kai."),
            3 => "Y-Money", 4 => "Spirit", _ => throw new InvalidDataException("Unsupported Christmas reward.") };
        var rewards = ScrambleDecemberRewards.Contributions();
        var rankings = ScrambleDecemberRewards.Rankings();
        var missions = ScrambleDecemberMissions.All;
        var balance = ScrambleBalance.Load(Path.Combine(root, "config", "scramble-christmas-balance.json"));
        balance.Validate(itemNames.Keys.ToHashSet());
        foreach (var grant in rewards.SelectMany(r => r.Grants).Concat(rankings.SelectMany(r => r.Grants)).Concat(missions.Select(m => m.Grant)))
            _ = Name(grant);
        var points = Packed("ywp_mst_steal_point").Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|'))
            .Where(r => r[2] == "23").ToDictionary(r => int.Parse(r[0], System.Globalization.CultureInfo.InvariantCulture));
        if (points.Count != 60) throw new InvalidDataException("Missing Christmas expedition points.");
        foreach (var point in points.Values) _ = ScrambleExpeditionCalculator.ReadChristmasPoint(string.Join('|', point), 1);
        var tutorials = Packed("ywp_mst_event_tutorial").Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|'))
            .Where(r => r.Length == 4 && r[0] == "23").Select(r => (int.Parse(r[1]), int.Parse(r[2]))).ToHashSet();
        var mapRows = (JArray)JObject.Parse(cache["ywp_mst_map"])["data"]!;
        var template = (JObject)mapRows.First(m => m.Value<int>("mapId") == 1001);
        var missionMaster = JObject.Parse(cache["ywp_mst_daily_event_mission"]);
        string oldMissions = missionMaster.Value<string>("tableData") ?? throw new InvalidDataException("Missing mission master.");
        var oldRows = oldMissions.Split('*', StringSplitOptions.RemoveEmptyEntries).Where(r => !ScrambleMissionCatalog.IsMission(int.Parse(r.Split('|')[0])));
        missionMaster["tableData"] = string.Join('*', oldRows.Append(ScrambleRuntimeMissions.MasterRows(Name)));
        missionMaster["version"] = ScrambleRuntimeMasters.RewardVersion;
        var doubleUp = new JObject { ["version"] = ScrambleRuntimeMasters.Version, ["data"] = new JArray(new[] { 2, 10, 100 }.Select((rate, i) => {
            var row = new JObject { ["doubleUpType"] = 1, ["doubleUpId"] = i + 1, ["rate"] = rate };
            for (int n = 1; n <= 5; n++) { row[$"generalNumberParam{n}"] = 0; row[$"generalStringParam{n}"] = ""; }
            return row;
        })) };
        var extraMasters = new Dictionary<string, string> { ["ywp_mst_version_resource"] = ScrambleVisualResources.Master(cache["ywp_mst_version_resource"]),
            ["ywp_mst_daily_event_mission"] = missionMaster.ToString(Formatting.None),
            ["ywp_mst_event_youkai_assist"] = assistMaster,
            ["ywp_mst_steal_double_up"] = doubleUp.ToString(Formatting.None) };
        var friendBonus = new ScrambleFriendBonus(cache["ywp_mst_event_friend_bonus"]);
        // Validate the map, event and version-index shapes before creating the
        // persistent date. A failed installation must not consume event days.
        var scenery = ScrambleRuntimeMasters.ShippedScenery(template);
        _ = new ScrambleRuntimeMasters(new(now), cache, scenery, rewards, Name, extraMasters, rankings).CachePatch(now);
        string stateRoot = ScrambleDevDecember.StateDirectory(root);
        var calendar = ScrambleCalendar.OpenOrCreate(stateRoot, now);
        extraMasters["ywp_mst_event_youkai_assist_disp"] = ScrambleChristmasBonuses.DecemberDisplayMaster(
            cache["ywp_mst_event_youkai_assist_disp"], calendar);
        var repository = new ScrambleRuntimeRepository(bonuses, calculator,
            youkai.ToDictionary(y => y.Key, y => ((int)y.Value.YoukaiRarity, y.Value.YoukaiKind)),
            points.ToDictionary(p => p.Key, p => int.Parse(p.Value[9])), rewards, capturesAbandonBattles: true);
        var workflow = new ScrambleWorkflow(calendar, repository, new(stateRoot, calendar), rewards, rankings, [],
            (id, tribe) => points.TryGetValue(id, out var row) ? ScrambleExpeditionCalculator.ReadChristmasPoint(string.Join('|', row), tribe) :
                throw new ScrambleException("Unknown Christmas expedition."),
            (point, estimate) => balance.Roll(point, estimate), () => RandomNumberGenerator.GetInt32(1, 9), capturesAbandonBattles: true);
        var overlay = new ScrambleRuntimeMasters(calendar, cache, scenery, rewards, Name, extraMasters, rankings);
        var battles = new ScrambleRuntimeBattles(workflow, repository, stages, bonuses, friendBonus,
            rewards, () => balance.DrawInvasion(), _ => balance.DrawSlush())
            { Masters = overlay, SpiritCommunity = new(stateRoot, calendar) };
        var view = new ScrambleRuntimeView(workflow, repository, rewards, overlay.Tables, MutualFriendsAsync,
            trip => string.Join('*', trip.YoukaiIds.Select(id => $"{id}|0|0")), overlay, Name);
        return new() { Battles = battles, Http = new(new(workflow, tutorials), view.RenderAsync, () => DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Balance = balance, CachePatch = overlay.CachePatch(now) };
    }

    private static async Task<IReadOnlySet<string>> MutualFriendsAsync(string key)
    {
        var me = await UDM.GetAccountFromGdkeyAsync(key);
        var friends = await UDM.GetYwpUserAsync<List<FriendEntry>>(key, "ywp_user_friend") ?? [];
        var mutual = new HashSet<string>(StringComparer.Ordinal);
        foreach (string friendId in friends.Where(f => !string.IsNullOrWhiteSpace(f.UserId)).Select(f => f.UserId!).Distinct())
        {
            string friendKey = await UDM.GetGdkeyFromUserId(friendId);
            if (string.IsNullOrWhiteSpace(friendKey)) continue;
            var theirs = await UDM.GetYwpUserAsync<List<FriendEntry>>(friendKey, "ywp_user_friend") ?? [];
            if (theirs.Any(f => f.UserId == me.UserId)) mutual.Add(friendId);
        }
        return mutual;
    }
}
