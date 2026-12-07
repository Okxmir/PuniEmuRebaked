using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.DataClasses;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic;

// These are the two distinct wire formats parsed by StageRank/StageRankData
// and FriendStage/FriendStageData in the existing Wib Wob client.
public sealed class StageRankRow
{
    [JsonProperty("rank")] public int Rank { get; set; }
    [JsonProperty("playerName")] public string PlayerName { get; init; } = "";
    [JsonProperty("titleId")] public int TitleId { get; init; }
    [JsonProperty("iconId")] public int IconId { get; init; }
    [JsonProperty("youkaiId")] public long YoukaiId { get; init; }
    [JsonProperty("score")] public int Score { get; init; }
    [JsonProperty("self")] public int Self { get; init; }
}

public sealed class StageRankGroup
{
    [JsonProperty("stageId")] public long StageId { get; init; }
    [JsonProperty("list")] public List<StageRankRow> List { get; init; } = [];
}

public sealed class FriendStageRow
{
    [JsonProperty("userId")] public string UserId { get; init; } = "";
    [JsonProperty("playerName")] public string PlayerName { get; init; } = "";
    [JsonProperty("titleId")] public int TitleId { get; init; }
    [JsonProperty("iconId")] public int IconId { get; init; }
    [JsonProperty("youkaiId")] public long YoukaiId { get; init; }
    [JsonProperty("hitodamaSendFlg")] public int HitodamaSendFlg { get; init; }
    [JsonProperty("score")] public int Score { get; init; }
}

public sealed class FriendStageGroup
{
    [JsonProperty("stageId")] public long StageId { get; init; }
    [JsonProperty("list")] public List<FriendStageRow> List { get; init; } = [];
}

public sealed class StageFriendView
{
    public List<StageRankGroup> Rankings { get; } = [];
    public List<FriendStageGroup> FriendStages { get; } = [];
}

public static class StageFriendData
{
    public const string RankingTable = "ywp_user_stage_rank";
    public const string MapTable = "ywp_user_friend_stage";
    public const string PositionTable = "server_last_cleared_stage_v1";

    public sealed class LastClearedStage
    {
        [JsonProperty("stageId")] public long StageId { get; init; }
        [JsonProperty("completedAt")] public long CompletedAt { get; init; }
    }

    private sealed record StageInfo(long Id, long MapId, long Number, int Type);
    private sealed record Player(YwpUserData Profile,
        Dictionary<long, YwpUserStage> Stages, int SendFlag, LastClearedStage? LastClear);
    private static readonly Lazy<Dictionary<long, StageInfo>> Catalog = new(ReadCatalog);

    public static bool IsDerivedTable(string table) =>
        table is RankingTable or MapTable;

    // Called only after the authenticated, validated normal battle has saved
    // its stage result. Map navigation, starts, defeats and retires do not move
    // the marker. Replaying an older cleared stage DOES move it to that stage.
    public static async Task<bool> RecordBattleResultAsync(string gdkey,
        long stageId, bool cleared)
    {
        if (!cleared || !Catalog.Value.ContainsKey(stageId)) return false;
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        if (!ReadStages(account).TryGetValue(stageId, out var progress)
            || !Cleared(progress)) return false;
        await UDM.SetYwpUserAsync(gdkey, PositionTable, new LastClearedStage
        {
            StageId = stageId,
            CompletedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        return true;
    }

    // Only read source saves. In particular, GetYwpUserAsync<YwpUserData>
    // also recovers hearts: reading a friend's public stats must not do that.
    // Results belong to this response, never to either player's stored tables.
    public static async Task<StageFriendView> BuildAsync(string gdkey,
        long? stageId = null, bool singleStage = false, bool includeRankings = true)
    {
        var result = new StageFriendView();
        var account = await UDM.GetAccountFromGdkeyAsync(gdkey);
        var me = Read<YwpUserData>(account, "ywp_user_data");
        if (me == null || string.IsNullOrWhiteSpace(me.UserID)) return result;

        long selectedStage = stageId ?? me.CurrentStageID;
        if (!Catalog.Value.TryGetValue(selectedStage, out var selected)) return result;
        var mapStages = Catalog.Value.Values.Where(s => s.MapId == selected.MapId)
            .OrderBy(s => s.Number).ThenBy(s => s.Id).ToArray();
        var myStages = ReadStages(account);
        var friends = Read<List<FriendEntry>>(account, "ywp_user_friend") ?? [];
        var players = new List<Player>();
        var sendTimes = Read<Dictionary<string, long>>(account,
            "ywp_user_hitodama_send_times") ?? [];
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool friendDataUnavailable = false;

        foreach (var friend in friends.Where(f => f != null && !string.IsNullOrWhiteSpace(f.UserId)
                     && f.UserId != me.UserID).DistinctBy(f => f.UserId))
        {
            try
            {
                string friendKey = await UDM.GetGdkeyFromUserId(friend.UserId!);
                if (string.IsNullOrWhiteSpace(friendKey)) continue;
                var friendAccount = await UDM.GetAccountFromGdkeyAsync(friendKey);
                var profile = Read<YwpUserData>(friendAccount, "ywp_user_data");
                if (profile == null || profile.UserID != friend.UserId) continue;
                // A removed, pending or one-sided relationship is not a friend.
                if (!(Read<List<FriendEntry>>(friendAccount, "ywp_user_friend") ?? [])
                    .Any(f => f?.UserId == me.UserID)) continue;

                int sendFlag = sendTimes.TryGetValue(friend.UserId!, out long sentAt)
                    && now - sentAt < 3600 ? 1 : 0;
                players.Add(new Player(profile, ReadStages(friendAccount), sendFlag,
                    Read<LastClearedStage>(friendAccount, PositionTable)));
            }
            catch (Exception)
            {
                // Optional social data must not fail a completed battle if one
                // friend lookup is unavailable. Never log credentials/profiles.
                friendDataUnavailable = true;
            }
        }
        if (friendDataUnavailable)
            Console.WriteLine("[StageFriends] Some friend data was unavailable.");

        if (includeRankings)
        {
            foreach (var stage in singleStage ? new[] { selected } : mapStages)
            {
                var rows = new List<(string UserId, StageRankRow Row)>();
                myStages.TryGetValue(stage.Id, out var own);
                rows.Add((me.UserID, RankRow(me, Score(own), 1)));
                foreach (var player in players)
                {
                    if (!player.Stages.TryGetValue(stage.Id, out var played)
                        || (Score(played) == 0 && !Cleared(played))) continue;
                    rows.Add((player.Profile.UserID, RankRow(player.Profile, Score(played), 0)));
                }
                var ordered = rows.OrderByDescending(r => r.Row.Score)
                    .ThenBy(r => r.UserId, StringComparer.Ordinal).Select(r => r.Row).ToList();
                // Native ranking widgets expect one position per row. Public
                // user IDs make equal scores stable across players/refreshes.
                for (int i = 0; i < ordered.Count; i++)
                    ordered[i].Rank = i + 1;
                result.Rankings.Add(new StageRankGroup { StageId = stage.Id, List = ordered });
            }
        }

        var positions = new SortedDictionary<long, List<FriendStageRow>>();
        foreach (var player in players)
        {
            // Resolve ONE position globally, then filter by the displayed map.
            // Computing a separate maximum on each map duplicated the avatar
            // at the boss of every previously completed map.
            var position = LastPosition(player);
            if (position == null || position.MapId != selected.MapId) continue;
            if (!positions.TryGetValue(position.Id, out var list))
                positions[position.Id] = list = [];
            list.Add(new FriendStageRow
            {
                UserId = player.Profile.UserID,
                PlayerName = player.Profile.PlayerName ?? "",
                TitleId = player.Profile.CharacterTitleID,
                IconId = player.Profile.IconID,
                YoukaiId = player.Profile.YoukaiId,
                HitodamaSendFlg = player.SendFlag,
                Score = Score(player.Stages[position.Id])
            });
        }
        foreach (var (id, list) in positions)
            result.FriendStages.Add(new FriendStageGroup
            {
                StageId = id,
                List = list.OrderBy(p => p.UserId, StringComparer.Ordinal).ToList()
            });
        return result;
    }

    private static StageInfo? LastPosition(Player player)
    {
        if (player.LastClear is { CompletedAt: > 0 } last
            && Catalog.Value.TryGetValue(last.StageId, out var recorded)
            && player.Stages.TryGetValue(last.StageId, out var completed)
            && Cleared(completed)) return recorded;

        // Old saves have no per-stage completion time. Until the next clear,
        // use only their saved navigation map as a single legacy approximation,
        // never recreate a position independently for every map being viewed.
        if (!Catalog.Value.TryGetValue(player.Profile.CurrentStageID, out var current))
            return null;
        return player.Stages.Values.Where(Cleared)
            .Select(s => Catalog.Value[s.StageId])
            .Where(s => s.MapId == current.MapId && s.Type != 2)
            .OrderBy(s => s.Number).ThenBy(s => s.Id).LastOrDefault();
    }

    private static StageRankRow RankRow(YwpUserData profile, int score, int self) => new()
    {
        PlayerName = profile.PlayerName ?? "",
        TitleId = profile.CharacterTitleID,
        IconId = profile.IconID,
        YoukaiId = profile.YoukaiId,
        Score = score,
        Self = self
    };

    private static bool Cleared(YwpUserStage stage) =>
        stage.StageStatus == 1 || stage.NumClear > 0;
    private static int Score(YwpUserStage? stage) =>
        stage != null && stage.StageStatus != 2 && stage.Score is >= 0 and <= int.MaxValue
            ? (int)stage.Score : 0;

    private static T? Read<T>(Account? account, string table)
    {
        if (account?.YwpUserTables == null
            || !account.YwpUserTables.TryGetValue(table, out var value) || value == null)
            return default;
        try { return JToken.FromObject(value).ToObject<T>(); }
        catch (JsonException) { return default; }
    }

    private static Dictionary<long, YwpUserStage> ReadStages(Account? account) =>
        new TableParser<YwpUserStage>(Read<string>(account, "ywp_user_stage")).Items
            .Where(s => Catalog.Value.ContainsKey(s.StageId) && s.StageStatus is 0 or 1)
            .GroupBy(s => s.StageId).ToDictionary(g => g.Key,
                g => g.OrderByDescending(Cleared).ThenByDescending(Score).First());

    private static Dictionary<long, StageInfo> ReadCatalog()
    {
        var source = JObject.Parse(DataManager.Logic.DataManager.GameDataManager
            .GamedataCache["ywp_mst_stage"]);
        IEnumerable<StageInfo> stages = source["data"] is JArray data
            ? data.ToObject<List<WibwobMstStageItem>>()!.Select(s =>
                new StageInfo(s.StageID, s.MapID, s.StageNo, s.StageType))
            : new TableParser<PuniMstStageItem>(source.Value<string>("tableData"))
                .Items.Select(s => new StageInfo(s.StageId, s.MapId, s.StageNo, s.StageType));
        return stages.Where(s => s.Id is > 0 and <= int.MaxValue && s.MapId > 0)
            .DistinctBy(s => s.Id).ToDictionary(s => s.Id);
    }
}
