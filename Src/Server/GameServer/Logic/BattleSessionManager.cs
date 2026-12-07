using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using UDM = Puniemu.Src.UserDataManager.Logic.UserDataManager;

namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Keeps every battle started by a save active until its matching gameEnd
    /// is processed. The old implementation stored only one request id, which
    /// made multi-phase battles and HTTP retries invalidate each other.
    /// </summary>
    public static class BattleSessionManager
    {
        public const string NormalBattle = "normal";
        public const string ScoreAttackBattle = "scoreAttack";

        private const string SessionTable = "server_active_battle_sessions_v2";
        private static readonly TimeSpan ActiveLifetime = TimeSpan.FromHours(12);
        private static readonly TimeSpan CompletedLifetime = TimeSpan.FromHours(2);
        private const int MaximumActiveSessions = 16;
        private const int MaximumCompletedSessions = 4;

        private static readonly ConcurrentDictionary<string, SemaphoreSlim> AccountLocks = new();
        private static readonly ConcurrentDictionary<string, CompletedBattleResponse> CompletedResponses = new();

        public static string CreateRequestId() => Guid.NewGuid().ToString("N");

        public static async Task RegisterAsync(
            string gdkey,
            string requestId,
            long stageId,
            string battleType,
            IEnumerable<long>? teamYoukaiIds = null)
        {
            await using var lease = await AcquireAsync(gdkey);
            await lease.RegisterAsync(requestId, stageId, battleType, teamYoukaiIds);
        }

        /// <summary>
        /// Records one paid continue on the active normal battle. Keeping the
        /// counter inside the persisted battle session means a server restart
        /// cannot lose Dianyan S unlock progress for the current fight.
        /// </summary>
        public static async Task<bool> RecordNormalContinueAsync(
            string gdkey,
            string? requestId,
            long? stageId)
        {
            if (string.IsNullOrWhiteSpace(gdkey))
            {
                return false;
            }

            await using var lease = await AcquireAsync(gdkey);
            IEnumerable<BattleSession> candidates = lease.Registry.Sessions
                .Where(item => item.BattleType == NormalBattle);

            // Some Wib Wob clients omit requestId and stageId from
            // gameContinue.nhn even though they send them again at gameEnd.
            // Prefer every identifier the client did provide; otherwise the
            // newest active normal battle is the only safe association.
            if (!string.IsNullOrWhiteSpace(requestId))
            {
                candidates = candidates.Where(
                    item => item.RequestId == requestId);
            }
            if (stageId.HasValue)
            {
                candidates = candidates.Where(
                    item => item.StageId == stageId.Value);
            }

            var matchingSessions = candidates.ToArray();
            BattleSession? session = matchingSessions
                .OrderByDescending(item => item.StartedAtUnixMs)
                .FirstOrDefault();
            if (session == null || HalloweenRetirement.IsStage(session.StageId) || OrcanosMLairData.IsLairStage(session.StageId) ||
                session.StageId == GlobalGlobuleCatalog.BossStage)
            {
                return false;
            }

            session.ContinueCount++;
            await lease.SaveRegistryAsync();
            Console.WriteLine(
                $"[BattleSession] Continue {session.ContinueCount} recorded " +
                $"for stage {session.StageId} ({session.RequestId}).");
            return true;
        }

        public static async Task<(Puniemu.Src.Server.GameServer.DataClasses.YwpUserData? Data, string? Error)> PayNormalContinueAsync(
            string gdkey, string? requestId, long? stageId)
        {
            await using var lease = await AcquireAsync(gdkey);
            var session = lease.Registry.Sessions
                .Where(s => s.BattleType == NormalBattle &&
                    (string.IsNullOrWhiteSpace(requestId) || s.RequestId == requestId) &&
                    (!stageId.HasValue || s.StageId == stageId.Value))
                .OrderByDescending(s => s.StartedAtUnixMs).FirstOrDefault();
            if (session == null) return (null, "No matching active battle.");
            if (HalloweenRetirement.IsStage(session.StageId)) return (null, "The Halloween event has ended.");
            if (OrcanosMLairData.IsLairStage(session.StageId)) return (null, "Continuing is not allowed in Orcanos M Lair.");
            if (session.StageId == GlobalGlobuleCatalog.BossStage) return (null, "Continuing is not allowed against Mega Puninyan.");
            var data = await UDM.GetYwpUserAsync<Puniemu.Src.Server.GameServer.DataClasses.YwpUserData>(gdkey, "ywp_user_data");
            if (data == null || data.YMoney < 500) return (null, "You don't have enough Ymoney.");
            data.YMoney -= 500;
            session.ContinueCount++;
            await UDM.SetYwpUserAsync(gdkey, "ywp_user_data", data);
            await lease.SaveRegistryAsync();
            return (data, null);
        }

        public static async Task<BattleSessionLease> AcquireAsync(string gdkey)
        {
            SemaphoreSlim accountLock = AccountLocks.GetOrAdd(
                gdkey,
                static _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync();

            try
            {
                BattleSessionRegistry registry;
                try
                {
                    registry = await UDM.GetYwpUserAsync<BattleSessionRegistry>(
                        gdkey, SessionTable) ?? new BattleSessionRegistry();
                    registry.Sessions ??= new List<BattleSession>();
                    registry.Completed ??= new List<CompletedBattle>();
                }
                catch (Exception exception)
                {
                    Console.WriteLine(
                        $"[BattleSession] Rebuilding invalid registry for {gdkey}: {exception.Message}");
                    registry = new BattleSessionRegistry();
                }

                var lease = new BattleSessionLease(gdkey, accountLock, registry);
                lease.PruneActiveSessions();
                PruneCompletedResponses();
                return lease;
            }
            catch
            {
                accountLock.Release();
                throw;
            }
        }

        private static string CompletedKey(string gdkey, string requestId) =>
            $"{gdkey}:{requestId}";

        private static void PruneCompletedResponses()
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach ((string key, CompletedBattleResponse response) in CompletedResponses)
            {
                if (now - response.CompletedAt > CompletedLifetime)
                {
                    CompletedResponses.TryRemove(key, out _);
                }
            }
        }

        public sealed class BattleSessionLease : IAsyncDisposable
        {
            private readonly string _gdkey;
            private readonly SemaphoreSlim _accountLock;
            private bool _disposed;

            internal BattleSessionRegistry Registry { get; }

            internal BattleSessionLease(
                string gdkey,
                SemaphoreSlim accountLock,
                BattleSessionRegistry registry)
            {
                _gdkey = gdkey;
                _accountLock = accountLock;
                Registry = registry;
            }

            public bool IsActive(string requestId, string battleType) =>
                Registry.Sessions.Any(session =>
                    session.RequestId == requestId &&
                    session.BattleType == battleType);

            public bool IsActive(string requestId, string battleType, long stageId) =>
                Registry.Sessions.Any(session =>
                    session.RequestId == requestId &&
                    session.BattleType == battleType &&
                    session.StageId == stageId);

            public int GetContinueCount(string requestId, long stageId) =>
                Registry.Sessions.FirstOrDefault(session =>
                    session.RequestId == requestId &&
                    session.StageId == stageId &&
                    session.BattleType == NormalBattle)?.ContinueCount ?? 0;

            public long[] GetTeamYoukaiIds(string requestId, long stageId) =>
                Registry.Sessions.FirstOrDefault(session =>
                    session.RequestId == requestId && session.StageId == stageId &&
                    session.BattleType == NormalBattle)?.TeamYoukaiIds?.ToArray() ?? [];

            public long[] GetScoreAttackTeamYoukaiIds(string requestId) =>
                Registry.Sessions.FirstOrDefault(session => session.RequestId == requestId &&
                    session.BattleType == ScoreAttackBattle)?.TeamYoukaiIds?.ToArray() ?? [];

            public long GetStartedAtUnixMs(string requestId, long stageId) =>
                Registry.Sessions.FirstOrDefault(session => session.RequestId == requestId &&
                    session.StageId == stageId && session.BattleType == NormalBattle)?.StartedAtUnixMs ?? 0;

            public Scramble.ScrambleBattle? GetScrambleBattle(string requestId, long stageId)
            {
                var context = Registry.Sessions.SingleOrDefault(s => s.RequestId == requestId &&
                    s.StageId == stageId && s.BattleType == NormalBattle)?.Scramble;
                return context == null ? null : JsonConvert.DeserializeObject<Scramble.ScrambleBattle>(JsonConvert.SerializeObject(context));
            }

            /// <summary>Register while already owning the account lease; never acquire it recursively.</summary>
            public async Task RegisterAsync(string requestId, long stageId, string battleType,
                IEnumerable<long>? teamYoukaiIds = null, Scramble.ScrambleBattle? scramble = null)
            {
                if (scramble != null && (battleType != NormalBattle || scramble.StageId != stageId ||
                    !Scramble.ScrambleStageCatalog.IsStage(checked((int)stageId))))
                    throw new InvalidOperationException("Scramble context does not match the registered battle.");
                Registry.Sessions.RemoveAll(session => session.RequestId == requestId);
                Registry.Sessions.Add(new BattleSession
                {
                    RequestId = requestId, StageId = stageId, BattleType = battleType,
                    StartedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    TeamYoukaiIds = teamYoukaiIds?.Where(id => id > 0).Take(5).Distinct().ToArray() ?? [],
                    Scramble = scramble == null ? null : JsonConvert.DeserializeObject<Scramble.ScrambleBattle>(JsonConvert.SerializeObject(scramble)),
                });
                PruneActiveSessions();
                await SaveRegistryAsync();
                await UDM.SetYwpUserAsync(_gdkey, "ywp_user_requestid", requestId);
            }

            public bool TryGetCompletedResponse(string requestId, out string responseJson)
            {
                string key = CompletedKey(_gdkey, requestId);
                if (CompletedResponses.TryGetValue(key, out CompletedBattleResponse? completed) &&
                    DateTimeOffset.UtcNow - completed.CompletedAt <= CompletedLifetime)
                {
                    responseJson = DecompressResponse(completed.CompressedResponse);
                    return true;
                }

                CompletedBattle? persisted = Registry.Completed.FirstOrDefault(
                    completed => completed.RequestId == requestId);
                if (persisted != null)
                {
                    try
                    {
                        responseJson = DecompressResponse(persisted.Response);
                        CompletedResponses[key] = new CompletedBattleResponse(
                            persisted.Response,
                            DateTimeOffset.FromUnixTimeMilliseconds(
                                persisted.CompletedAtUnixMs));
                        return true;
                    }
                    catch (Exception exception)
                    {
                        Console.WriteLine(
                            $"[BattleSession] Ignoring invalid completed response for {_gdkey}: {exception.Message}");
                        Registry.Completed.Remove(persisted);
                    }
                }

                CompletedResponses.TryRemove(key, out _);
                responseJson = string.Empty;
                return false;
            }

            public async Task CompleteAsync(string requestId, string responseJson, bool cacheResponse = true)
            {
                string compressedResponse = CompressResponse(responseJson);
                // Cache first: if persistence fails after rewards were applied,
                // a retry receives the same response and cannot apply them again.
                if (cacheResponse)
                    CompletedResponses[CompletedKey(_gdkey, requestId)] =
                        new CompletedBattleResponse(compressedResponse, DateTimeOffset.UtcNow);

                Registry.Sessions.RemoveAll(session => session.RequestId == requestId);
                Registry.Completed.RemoveAll(completed =>
                    completed.RequestId == requestId);
                Registry.Completed.Add(new CompletedBattle
                {
                    RequestId = requestId,
                    CompletedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Response = compressedResponse
                });
                PruneActiveSessions();
                await SaveRegistryAsync();

                string? legacyRequestId =
                    await UDM.GetYwpUserAsync<string>(
                        _gdkey, "ywp_user_requestid");
                if (legacyRequestId == requestId)
                {
                    await UDM.SetYwpUserAsync(
                        _gdkey, "ywp_user_requestid", string.Empty);
                }
            }

            /// <summary>Persist replay receipt together with the detached ordinary loot and event points.</summary>
            public async Task CompleteDurableAsync(string requestId, string responseJson,
                Puniemu.Src.UserDataManager.Logic.AccountTableEdit edit)
            {
                if (!ReferenceEquals(Puniemu.Src.UserDataManager.Logic.AccountTableEdit.Current, edit) || edit.Account.Gdkey != _gdkey)
                    throw new InvalidOperationException("A matching detached account edit is required.");
                await CompleteWithCommitAsync(requestId, responseJson, () => UDM.CommitAccountTableEditAsync(_gdkey, edit));
            }

            /// <summary>Complete with an atomic table commit supplied by the host's persistence adapter.</summary>
            public async Task CompleteWithCommitAsync(string requestId, string responseJson, Func<Task> commit)
            {
                // The response must not enter the fast cache before its rewards
                // are durable. A lost acknowledgement is recovered from the SAME
                // saved registry/response before the next account read.
                await CompleteAsync(requestId, responseJson, cacheResponse: false);
                await commit();
                CompletedResponses[CompletedKey(_gdkey, requestId)] =
                    new CompletedBattleResponse(CompressResponse(responseJson), DateTimeOffset.UtcNow);
            }

            internal void PruneActiveSessions()
            {
                long oldestAllowed = DateTimeOffset.UtcNow
                    .Subtract(ActiveLifetime)
                    .ToUnixTimeMilliseconds();
                Registry.Sessions.RemoveAll(session =>
                    string.IsNullOrWhiteSpace(session.RequestId) ||
                    session.StartedAtUnixMs < oldestAllowed);

                long oldestCompleted = DateTimeOffset.UtcNow
                    .Subtract(CompletedLifetime)
                    .ToUnixTimeMilliseconds();
                Registry.Completed.RemoveAll(completed =>
                    string.IsNullOrWhiteSpace(completed.RequestId) ||
                    string.IsNullOrWhiteSpace(completed.Response) ||
                    completed.CompletedAtUnixMs < oldestCompleted);

                if (Registry.Sessions.Count > MaximumActiveSessions)
                {
                    Registry.Sessions = Registry.Sessions
                        .OrderByDescending(session => session.StartedAtUnixMs)
                        .Take(MaximumActiveSessions)
                        .ToList();
                }

                if (Registry.Completed.Count > MaximumCompletedSessions)
                {
                    Registry.Completed = Registry.Completed
                        .OrderByDescending(completed => completed.CompletedAtUnixMs)
                        .Take(MaximumCompletedSessions)
                        .ToList();
                }
            }

            internal Task SaveRegistryAsync() =>
                UDM.SetYwpUserAsync(_gdkey, SessionTable, Registry);

            public ValueTask DisposeAsync()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _accountLock.Release();
                }

                return ValueTask.CompletedTask;
            }
        }

        public sealed class BattleSessionRegistry
        {
            [JsonProperty("sessions")]
            public List<BattleSession> Sessions { get; set; } = new();

            [JsonProperty("completed")]
            public List<CompletedBattle> Completed { get; set; } = new();
        }

        public sealed class BattleSession
        {

            [JsonProperty("requestId")]
            public string RequestId { get; set; } = string.Empty;

            [JsonProperty("stageId")]
            public long StageId { get; set; }

            [JsonProperty("battleType")]
            public string BattleType { get; set; } = NormalBattle;

            [JsonProperty("startedAt")]
            public long StartedAtUnixMs { get; set; }

            [JsonProperty("continueCount")]
            public int ContinueCount { get; set; }

            [JsonProperty("teamYoukaiIds")]
            public long[] TeamYoukaiIds { get; set; } = [];

            [JsonProperty("scramble", NullValueHandling = NullValueHandling.Ignore)]
            public Scramble.ScrambleBattle? Scramble { get; set; }

        }

        public sealed class CompletedBattle
        {
            [JsonProperty("requestId")]
            public string RequestId { get; set; } = string.Empty;

            [JsonProperty("completedAt")]
            public long CompletedAtUnixMs { get; set; }

            [JsonProperty("response")]
            public string Response { get; set; } = string.Empty;
        }

        private static string CompressResponse(string responseJson)
        {
            byte[] input = Encoding.UTF8.GetBytes(responseJson);
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(
                       output, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(input, 0, input.Length);
            }

            return Convert.ToBase64String(output.ToArray());
        }

        private static string DecompressResponse(string compressedResponse)
        {
            byte[] input = Convert.FromBase64String(compressedResponse);
            using var source = new MemoryStream(input);
            using var gzip = new GZipStream(source, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private sealed record CompletedBattleResponse(
            string CompressedResponse,
            DateTimeOffset CompletedAt);
    }
}
