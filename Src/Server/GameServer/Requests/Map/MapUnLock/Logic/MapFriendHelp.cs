using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;
using FriendRow = Puniemu.Src.Server.GameServer.DataClasses.FriendEntry;
using Data = Puniemu.Src.DataManager.Logic.DataManager;

namespace Puniemu.Src.Server.GameServer.Requests.Map.MapUnLock.Logic;

public static class MapFriendHelp
{
    private const int HelpMessageType = 60;
    private const string FriendsTable = "ywp_user_friend";
    private const string MapsTable = "ywp_user_map";
    private const string InboxTable = "ywp_user_present_box_list";
    private const string RequestsTable = "server_map_friend_help_v1";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InboxGates = new();
    // Serialize a recipient's help sends with their claims.
    internal static SemaphoreSlim InboxGate(string key) => InboxGates.GetOrAdd(key, _ => new(1, 1));

    private sealed class Request : CommonRequest
    {
        [JsonProperty("mapId")]
        public long MapId { get; set; }

        [JsonProperty("targetUserId")]
        public string? TargetUserId { get; set; }
    }

    public static Task ListAsync(HttpContext context) => HandleAsync(context, false);
    public static Task SendAsync(HttpContext context) => HandleAsync(context, true);

    private static async Task HandleAsync(HttpContext context, bool send)
    {
        context.Request.EnableBuffering();
        var body = await context.Request.BodyReader.ReadAsync();
        var request = JsonConvert.DeserializeObject<Request>(
            NHNCrypt.Logic.NHNCrypt.DecryptRequest(Encoding.UTF8.GetString(body.Buffer.ToArray()))!);
        context.Request.BodyReader.AdvanceTo(body.Buffer.End);
        context.Response.ContentType = "application/json";
        object response;
        try
        {
            if (string.IsNullOrEmpty(request?.Level5UserID))
                throw new MapUnlockException("Could not load your save.");
            string key = request.Level5UserID;
            if (send)
            {
                await SendRequestAsync(key, request.MapId, request.TargetUserId);
                response = new CommonResponse();
            }
            else
            {
                var player = await UDM.GetYwpUserAsync<YwpUserData>(key, "ywp_user_data")
                    ?? throw new MapUnlockException("Could not load your save.");
                // ProtocolFriendList uses only the common header. Map warp saves the current stage.
                long mapId = request.MapId > 0 ? request.MapId : player.CurrentStageID / 1000;
                var friends = await ReadFriendsAsync(key);
                var requests = await ReadRequestsAsync(key);
                requests.TryGetValue(mapId, out var mapRequests);
                foreach (var friend in friends)
                    friend.MapLockSendFlg = friend.UserId != null && mapRequests?.ContainsKey(friend.UserId) == true ? 1 : 0;
                var packet = JObject.FromObject(new CommonResponse());
                packet[FriendsTable] = JArray.FromObject(friends);
                packet["ywp_user_friend_request_recv"] = JArray.FromObject(
                    await UDM.GetYwpUserAsync<List<FriendRequestEntry>>(key, "ywp_user_friend_request_recv") ?? []);
                response = packet;
            }
        }
        catch (MapUnlockException error)
        {
            response = new MsgBoxResponse(error.Message, "Friend Points");
        }
        await context.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(response)));
    }

    private static async Task SendRequestAsync(string senderKey, long mapId, string? targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId) || targetId.Length > 256)
            throw new MapUnlockException("Choose a friend first.");

        var sender = await UDM.GetYwpUserAsync<YwpUserData>(senderKey, "ywp_user_data")
            ?? throw new MapUnlockException("Could not load your save.");
        if (string.IsNullOrEmpty(sender.UserID) || targetId == sender.UserID ||
            !(await ReadFriendsAsync(senderKey)).Any(friend => friend.UserId == targetId))
            throw new MapUnlockException("You can only ask your friends for help.");

        string targetKey = await UDM.GetGdkeyFromUserId(targetId);
        if (string.IsNullOrEmpty(targetKey) || targetKey == senderKey)
            throw new MapUnlockException("This friend is no longer available.");

        var gate = InboxGate(targetKey);
        await gate.WaitAsync();
        try
        {
            // Keep the ordering stable if a second account operation also needs both leases.
            bool senderFirst = string.CompareOrdinal(senderKey, targetKey) < 0;
            await using var first = await BattleSessionManager.AcquireAsync(senderFirst ? senderKey : targetKey);
            await using var second = await BattleSessionManager.AcquireAsync(senderFirst ? targetKey : senderKey);

            var requests = await ReadRequestsAsync(senderKey);
            if (!requests.TryGetValue(mapId, out var mapRequests))
                requests[mapId] = mapRequests = new(StringComparer.Ordinal);
            if (mapRequests.ContainsKey(targetId)) return;

            var (_, map, requirement) = await ReadGateAsync(senderKey, mapId);
            if (map.IsUnlocked != 0 || map.FriendCount >= requirement)
                throw new MapUnlockException("This door no longer needs help.");

            var inbox = await UDM.GetYwpUserAsync<List<PresentBoxList>>(targetKey, InboxTable) ?? [];
            long seq = RequestSequence(sender.UserID, targetId, mapId);
            if (!inbox.Any(p => IsHelpRequest(p) && p.Seq == seq && p.TargetUserId == sender.UserID &&
                p.UserId == targetId && p.DistItemId == mapId))
            {
                var present = PresentBoxManager.CreatePresent(targetId, false, false, sender,
                    checked((int)mapId), RewardType.None, 0, $"{sender.PlayerName} asks for help opening a door.");
                present.MsgType = HelpMessageType;
                // Native receivePresentBox identifies the selected message by sequence.
                // A stable sequence makes an interrupted send safe to retry.
                present.Seq = seq;
                inbox.Add(present);
                await UDM.SetYwpUserDictDurableAsync(targetKey, new() { [InboxTable] = inbox });
            }
            mapRequests[targetId] = false;
            await UDM.SetYwpUserDictDurableAsync(senderKey, new() { [RequestsTable] = requests });
        }
        finally
        {
            gate.Release();
        }
    }

    internal static bool IsHelpRequest(PresentBoxList present) => present.MsgType == HelpMessageType &&
        present.DistItemType == (int)RewardType.None && present.DistItemId > 0;

    internal static async Task RequireEnoughPointsAsync(string key, long mapId)
    {
        var (_, map, requirement) = await ReadGateAsync(key, mapId);
        if (map.FriendCount < requirement)
            throw new MapUnlockException($"You need {requirement} Friend Points to open this door.");
    }

    // Called while the inbox is serialized. Credit the requester before removing the message,
    // so a retry can finish a partially persisted response without awarding twice.
    internal static async Task AnswerAsync(string helperKey, List<PresentBoxList> inbox, PresentBoxList present)
    {
        if (present.UserId is { Length: > 0 } helperId && present.TargetUserId is { Length: > 0 } senderId &&
            senderId != helperId && present.Seq == RequestSequence(senderId, helperId, present.DistItemId) &&
            (!DateTime.TryParseExact(present.LimitDtStr, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var limit) || limit > DateTime.Now))
        {
            string senderKey = await UDM.GetGdkeyFromUserId(senderId);
            if (!string.IsNullOrEmpty(senderKey) && senderKey != helperKey)
            {
                await using var lease = await BattleSessionManager.AcquireAsync(senderKey);
                var requests = await ReadRequestsAsync(senderKey);
                if (!requests.TryGetValue(present.DistItemId, out var mapRequests))
                    requests[present.DistItemId] = mapRequests = new(StringComparer.Ordinal);
                if (!mapRequests.GetValueOrDefault(helperId))
                {
                    try
                    {
                        var (maps, map, requirement) = await ReadGateAsync(senderKey, present.DistItemId);
                        if (map.IsUnlocked == 0 && map.FriendCount < requirement)
                        {
                            map.FriendCount = Math.Max(0, map.FriendCount) + 1;
                            mapRequests[helperId] = true;
                            await UDM.SetYwpUserDictDurableAsync(senderKey, new()
                            {
                                [MapsTable] = maps.ToString(),
                                [RequestsTable] = requests
                            });
                        }
                    }
                    catch (MapUnlockException)
                    {
                        // A map that was retired while the request was pending cannot award points.
                    }
                }
            }
        }

        await using var helperLease = await BattleSessionManager.AcquireAsync(helperKey);
        inbox.Remove(present);
        await UDM.SetYwpUserDictDurableAsync(helperKey, new() { [InboxTable] = inbox });
    }

    private static async Task<(TableParser<YwpUserMap> Maps, YwpUserMap Map, long Requirement)> ReadGateAsync(
        string key, long mapId)
    {
        if (mapId <= 0 || mapId > int.MaxValue / 1000)
            throw new MapUnlockException("This map does not accept Friend Points.");
        var definition = JObject.Parse(Data.GameDataManager.GamedataCache["ywp_mst_map"])["data"]!
            .FirstOrDefault(row => row.Value<long>("mapId") == mapId);
        long requirement = definition?.Value<long>("needFriendPoint") ?? 0;
        if (requirement <= 0)
            throw new MapUnlockException("This map does not accept Friend Points.");
        var maps = new TableParser<YwpUserMap>(await UDM.GetYwpUserAsync<string>(key, MapsTable));
        var map = maps.Items.FirstOrDefault(row => row.MapId == mapId);
        var stages = new TableParser<YwpUserStage>(await UDM.GetYwpUserAsync<string>(key, "ywp_user_stage"));
        if (map == null || !stages.Items.Any(row => row.StageId == mapId * 1000 + 1) ||
            mapId == WalnerVillageAccess.MapId && (!WalnerVillageAccess.IsEnabled ||
                !stages.Items.Any(row => row.StageId == WalnerVillageAccess.YoppleBossStageId &&
                    (row.StageStatus == 1 || row.NumClear > 0))))
            throw new MapUnlockException("Reach this door before asking for help.");
        return (maps, map, requirement);
    }

    private static async Task<List<FriendRow>> ReadFriendsAsync(string key) =>
        await UDM.GetYwpUserAsync<List<FriendRow>>(key, FriendsTable) ?? [];

    private static async Task<Dictionary<long, Dictionary<string, bool>>> ReadRequestsAsync(string key) =>
        await UDM.GetYwpUserAsync<Dictionary<long, Dictionary<string, bool>>>(key, RequestsTable) ?? [];

    private static long RequestSequence(string sender, string target, long mapId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"map-help:{mapId}:{sender.Length}:{sender}:{target}"));
        // Reserve a range above ordinary random inbox sequences and below the exact JSON integer limit.
        return (long)((1UL << 51) | (BinaryPrimitives.ReadUInt64LittleEndian(hash) & ((1UL << 51) - 1)));
    }
}
