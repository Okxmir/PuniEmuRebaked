using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager.DataClasses;
using Supabase;
using Supabase.Gotrue;
using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security.Cryptography;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Puniemu.Src.UserDataManager.Logic
{
    public static class UserDataManager
    {
        public class TableNotFoundException : Exception
        {
            public TableNotFoundException() : base() { }
        }

        public static Supabase.Client? SupabaseClient;

        private static bool UsePostgres =>
            DataManager.Logic.DataManager.IsPostgresDatabase;

        private static ConcurrentDictionary<string, Account> _accountCache = new();
        private static readonly ConcurrentDictionary<string, SemaphoreSlim>
            _accountLoadLocks = new();
        private static readonly DurableAccountCommits DurableCommits = new(
            ReadPersistedAccountAsync, PersistFrozenAccountAsync, PublishTableCommit);
        private static readonly SemaphoreSlim _allAccountsLoadLock = new(1, 1);
        private static readonly TimeSpan AllAccountsSnapshotLifetime =
            TimeSpan.FromSeconds(5);
        private static List<Account>? _allAccountsSnapshot;
        private static DateTimeOffset _allAccountsSnapshotExpiresAt =
            DateTimeOffset.MinValue;

        // Timer variables for background flushing
        private static PeriodicTimer? _flushTimer;
        private static Task? _flushTask;
        private static CancellationTokenSource _cts = new();
        // connect to supabase
        public static void Initialize()
        {
            try
            {
                if (UsePostgres)
                {
                    PostgresStore.InitializeAsync(
                        DataManager.Logic.DataManager.PostgresConnectionString!)
                        .GetAwaiter()
                        .GetResult();
                }
                else
                {
                    SupabaseClient = new Supabase.Client(
                        DataManager.Logic.DataManager.SupabaseURL!,
                        DataManager.Logic.DataManager.SupabaseKey!,
                        new SupabaseOptions
                        {
                            AutoRefreshToken = true,
                        });
                }

                // Start the 5-minute background flush loop
                _flushTimer = new PeriodicTimer(TimeSpan.FromMinutes(5));
                _flushTask = FlushLoopAsync(_cts.Token);
                Console.WriteLine(
                    $"db service started ({(UsePostgres ? "Postgres" : "Supabase")})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Couldn't initialize database: {ex.Message}");
                Environment.Exit(1);
            }
        }

        private static async Task FlushLoopAsync(CancellationToken token)
        {
            try
            {
                while (await _flushTimer!.WaitForNextTickAsync(token))
                {
                    await FlushAllDirtyAccountsAsync();
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("bg flush stopped gracefully");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in background flush loop: {ex.Message}");
            }
        }

        private static async Task FlushAllDirtyAccountsAsync()
        {
            foreach (var kvp in _accountCache)
            {
                await FlushAccount(kvp.Key);
                Console.WriteLine($"Saved account. gdkey:" + kvp.Key);
            }
        }

        private static Task FlushAccount(string gdkey) => DurableCommits.ExclusiveAsync(gdkey, async () =>
        {
            if (!_accountCache.TryGetValue(gdkey, out var account)) return;

            if (account.IsDirty)
            {
                account.IsDirty = false;

                try
                {
                    if (UsePostgres)
                    {
                        await PostgresStore.UpdateAccountAsync(account);
                    }
                    else
                    {
                        await account.Update<Account>();
                    }
                }
                catch (Exception ex)
                {
                    account.IsDirty = true;
                    Console.WriteLine($"Failed to flush account {gdkey}: {ex.Message}");
                }
            }
            else
            {
                _accountCache.TryRemove(gdkey, out _);
            }
        });

        public static async Task FlushAccountNowAsync(string gdkey)
        {
            if (_accountCache.ContainsKey(gdkey))
            {
                await FlushAccount(gdkey);
            }
        }
        public static async Task ShutdownAsync()
        {
            _cts.Cancel(); 
            await FlushAllDirtyAccountsAsync();
            if (UsePostgres)
            {
                await PostgresStore.DisposeAsync();
            }
        }

        public static async Task<Account> GetAccountFromGdkeyAsync(string gdkey)
        {
            if (AccountTableEdit.Current?.For(gdkey) is { } edited) return edited;
            return await GetPublishedAccountAsync(gdkey);
        }

        private static async Task<Account> GetPublishedAccountAsync(string gdkey)
        {
            // A lost database acknowledgement must be resolved before another
            // request reads an old wallet or consumes the same reward again.
            await DurableCommits.RecoverAsync(gdkey);
            if (_accountCache.TryGetValue(gdkey, out Account? acc))
            {
                return acc;
            }

            // The game often sends several requests for the same player at
            // once. Without a per-account gate, every request downloads the
            // complete save before the first one can populate the cache.
            SemaphoreSlim loadLock = _accountLoadLocks.GetOrAdd(
                gdkey,
                static _ => new SemaphoreSlim(1, 1));
            await loadLock.WaitAsync();
            try
            {
                if (_accountCache.TryGetValue(gdkey, out acc))
                {
                    return acc;
                }

                Account? account;
                if (UsePostgres)
                {
                    account = await PostgresStore.GetAccountByGdkeyAsync(gdkey);
                }
                else
                {
                    var response = await SupabaseClient!
                        .From<Account>()
                        .Where(a => a.Gdkey == gdkey)
                        .Get();
                    account = response.Models.FirstOrDefault();
                }
                if (account != null)
                {
                    _accountCache[gdkey] = account;
                }
                return account!;
            }
            finally
            {
                loadLock.Release();
            }
        }

        public static async Task<List<Account>> GetAllAccountsAsync()
        {
            var accounts = UsePostgres ? await PostgresStore.GetAllAccountsAsync()
                : (await SupabaseClient!.From<Account>().Get()).Models.ToList();
            return OverlayCachedAccounts(accounts);
        }

        private static List<Account>? _christmasAccountsSnapshot;
        private static DateTimeOffset _christmasAccountsExpiresAt = DateTimeOffset.MinValue;
        private static readonly SemaphoreSlim _christmasAccountsLoadLock = new(1, 1);

        internal static Account ProjectChristmasScrambleAccount(Account account)
        {
            var tables = new Dictionary<string, object?>();
            foreach (string name in new[] { "ywp_user_data", Server.GameServer.Logic.Scramble.ScrambleSave.StorageTable })
                if (account.YwpUserTables?.TryGetValue(name, out var value) == true) tables[name] = value;
            return new Account { Gdkey = account.Gdkey, CharacterId = account.CharacterId, UserId = account.UserId,
                Udkey = string.Empty, YwpUserTables = tables };
        }

        public static async Task<List<Account>> GetChristmasScrambleAccountsAsync()
        {
            await _christmasAccountsLoadLock.WaitAsync();
            try
            {
                if (_christmasAccountsSnapshot == null || DateTimeOffset.UtcNow >= _christmasAccountsExpiresAt)
                {
                    var accounts = UsePostgres ? await PostgresStore.GetChristmasScrambleAccountsAsync()
                        : (await SupabaseClient!.From<Account>().Get()).Models.ToList();
                    _christmasAccountsSnapshot = accounts.Select(ProjectChristmasScrambleAccount).ToList();
                    _christmasAccountsExpiresAt = DateTimeOffset.UtcNow.AddSeconds(5);
                }
                // The common durable commit publishes to _accountCache only
                // after acknowledgement. Overlay every live change/new join
                // immediately; the database snapshot is only a read fallback.
                return OverlayCachedAccounts(_christmasAccountsSnapshot)
                    .Where(a => a.YwpUserTables?.ContainsKey(Server.GameServer.Logic.Scramble.ScrambleSave.StorageTable) == true)
                    .Select(ProjectChristmasScrambleAccount).ToList();
            }
            finally { _christmasAccountsLoadLock.Release(); }
        }

        private static readonly string[] RankingTableIds =
            ["ywp_user_data", "ywp_user_score_attack_season", "ywp_user_self_rank"];

        internal static Account ProjectRankingAccount(Account account)
        {
            var tables = new Dictionary<string, object?>();
            foreach (string id in RankingTableIds)
                if (account.YwpUserTables?.TryGetValue(id, out var value) == true) tables[id] = value;
            return new Account { Gdkey = account.Gdkey, CharacterId = account.CharacterId,
                UserId = account.UserId, Udkey = string.Empty, YwpUserTables = tables };
        }

        public static async Task<List<Account>> GetRankingAccountsAsync()
        {
            if (_allAccountsSnapshot != null &&
                DateTimeOffset.UtcNow < _allAccountsSnapshotExpiresAt)
            {
                return OverlayCachedAccounts(_allAccountsSnapshot, rankingOnly: true);
            }

            await _allAccountsLoadLock.WaitAsync();
            try
            {
                if (_allAccountsSnapshot == null ||
                    DateTimeOffset.UtcNow >= _allAccountsSnapshotExpiresAt)
                {
                    if (UsePostgres)
                    {
                        _allAccountsSnapshot = await PostgresStore.GetRankingAccountsAsync();
                    }
                    else
                    {
                        var response = await SupabaseClient!.From<RankingAccountProjection>()
                            .Select(RankingAccountProjection.Columns).Get();
                        _allAccountsSnapshot = response.Models.Select(row => row.ToRankingAccount()).ToList();
                    }
                    _allAccountsSnapshotExpiresAt =
                        DateTimeOffset.UtcNow + AllAccountsSnapshotLifetime;
                }

                return OverlayCachedAccounts(_allAccountsSnapshot, rankingOnly: true);
            }
            finally
            {
                _allAccountsLoadLock.Release();
            }
        }

        private static List<Account> OverlayCachedAccounts(
            IEnumerable<Account> snapshot, bool rankingOnly = false)
        {
            var accounts = snapshot.ToList();
            var knownGdkeys = new HashSet<string>(
                accounts
                    .Where(account => !string.IsNullOrWhiteSpace(account.Gdkey))
                    .Select(account => account.Gdkey!),
                StringComparer.Ordinal);

            // Prefer the in-memory copy when a connected player has changes
            // that have not reached the periodic database flush yet.
            for (int index = 0; index < accounts.Count; index++)
            {
                string? gdkey = accounts[index].Gdkey;
                if (!string.IsNullOrWhiteSpace(gdkey) &&
                    _accountCache.TryGetValue(gdkey, out Account? cached))
                {
                    accounts[index] = rankingOnly ? ProjectRankingAccount(cached) : cached;
                }
            }

            // A newly created account may not be present in a snapshot made a
            // few seconds earlier. Include its cached copy immediately.
            foreach ((string gdkey, Account cached) in _accountCache)
            {
                if (knownGdkeys.Add(gdkey))
                {
                    accounts.Add(rankingOnly ? ProjectRankingAccount(cached) : cached);
                }
            }

            return accounts;
        }

        public static async Task<string> NewDeviceAsync(string? udkey = null)
        {
            Device dev = new Device();
            dev.Gdkeys = new();
            if (udkey == null)
            {
                dev.UdKey = Guid.NewGuid().ToString();
            }
            else dev.UdKey = udkey;
            if (UsePostgres)
            {
                await PostgresStore.InsertDeviceAsync(dev);
                return dev.UdKey!;
            }

            var response = await SupabaseClient!.From<Device>().Insert(dev);
            return response.Models.First().UdKey!;
        }

        // checks if udkey exists
        public static async Task<bool> IsDeviceExists(string udkey)
        {
            if (UsePostgres)
            {
                return await PostgresStore.DeviceExistsAsync(udkey);
            }

            var response = await SupabaseClient!
                .From<Device>()
                .Where(d => d.UdKey == udkey)
                .Count(Supabase.Postgrest.Constants.CountType.Exact);
            return response > 0;
        }

        // returns the gdkey of the newly created account
        public static async Task<string> NewAccountAsync(string udkey)
        {
            var fc = GenerateFriendCode();
            var acc = new Account()
            {
                Gdkey = Guid.NewGuid().ToString(),
                YwpUserTables = new(),
                LastLoginTime = "",
                CharacterId = fc,
                UserId = System.IO.Hashing.Crc32.HashToUInt32(System.Text.Encoding.UTF8.GetBytes(fc)).ToString(),
                Udkey = udkey
            };
            Account newAcc;
            if (UsePostgres)
            {
                await PostgresStore.InsertAccountAsync(acc);
                newAcc = acc;
            }
            else
            {
                var response = await SupabaseClient!.From<Account>().Insert(acc);
                newAcc = response.Models.First();
            }

            // Immediately cache the new account
            _accountCache[newAcc.Gdkey!] = newAcc;
            _allAccountsSnapshotExpiresAt = DateTimeOffset.MinValue;
            return newAcc.Gdkey!;
        }

        private static string GenerateFriendCode()
        {
            char[] LetterBytes = "abcdefghijklmnopqrstuvwxyz0123456789".ToCharArray();
            const int CodeLength = 8;
            var code = new char[CodeLength];

            byte[] buffer = new byte[CodeLength];

            RandomNumberGenerator.Fill(buffer);

            for (int i = 0; i < code.Length; i++)
            {
                code[i] = LetterBytes[buffer[i] % LetterBytes.Length];
            }

            return new string(code);
        }

        // Sets user data for specific account
        public static async Task SetYwpUserAsync(string gdkey, string tableId, object data)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            lock (account)
            {
                var updated = new Dictionary<string, object?>(account.YwpUserTables!);
                updated[tableId] = data;
                account.YwpUserTables = updated;
                account.IsDirty = true;
            }
        }

        public static async Task SetYwpUserDictAsync(string gdkey, Dictionary<string, object?> data)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            lock (account)
            {
                var updated = new Dictionary<string, object?>(account.YwpUserTables!);
                foreach (var kvp in data) updated[kvp.Key] = kvp.Value;
                // Publish all reward tables together. Readers see either snapshot.
                account.YwpUserTables = updated;
                account.IsDirty = true;
            }
        }

        /// <summary>
        /// Persist reward tables and their receipt together in one account-row write.
        /// The caller must own the normal BattleSessionManager account lease.
        /// Failed or uncertain writes stay pending and block stale account reads
        /// until recovery confirms/replays the SAME frozen snapshot.
        /// </summary>
        public static Task SetYwpUserDictDurableAsync(string gdkey, Dictionary<string, object?> patch) =>
            DurableCommits.CommitAsync(gdkey, () => GetPublishedAccountAsync(gdkey), patch);

        /// <summary>Commit a detached handler edit while the caller holds its account lease.</summary>
        public static Task CommitAccountTableEditAsync(string gdkey, AccountTableEdit edit)
        {
            if (!ReferenceEquals(edit, AccountTableEdit.Current) || edit.Account.Gdkey != gdkey)
                throw new InvalidOperationException("The edit does not belong to this account flow.");
            return edit.CommitAsync(patch => SetYwpUserDictDurableAsync(gdkey, patch));
        }

        public static Task RecoverPendingTableCommitsAsync() => DurableCommits.RecoverPendingAsync();

        private static async Task PersistFrozenAccountAsync(Account snapshot)
        {
            if (UsePostgres) await PostgresStore.UpdateAccountAsync(snapshot);
            else await SupabaseClient!.From<Account>().Update(snapshot);
        }

        private static async Task<Account?> ReadPersistedAccountAsync(string gdkey) => UsePostgres
            ? await PostgresStore.GetAccountByGdkeyAsync(gdkey)
            : (await SupabaseClient!.From<Account>().Where(a => a.Gdkey == gdkey).Get()).Models.FirstOrDefault();

        private static void PublishTableCommit(string gdkey, Account account, IReadOnlyDictionary<string, object?> patch)
        {
            lock (account)
            {
                var tables = new Dictionary<string, object?>(account.YwpUserTables ?? new());
                foreach (var pair in patch) tables[pair.Key] = pair.Value;
                account.YwpUserTables = tables;
                account.IsDirty = true;
                _accountCache[gdkey] = account;
            }
        }

        public static async Task SetEntireUserData(string gdkey, Dictionary<string, object?> data)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            lock (account)
            {
                account.YwpUserTables = data;
                account.IsDirty = true;
            }
        }

        public static async Task DeleteUser(string udkey, string gdkey)
        {
            await RemoveGdkeyFromUdkey(udkey, gdkey);
            if (UsePostgres)
            {
                await PostgresStore.DeleteAccountAsync(gdkey);
            }
            else
            {
                await SupabaseClient!
                    .From<Account>()
                    .Where(a => a.Gdkey == gdkey)
                    .Delete();
            }

            _accountCache.TryRemove(gdkey, out _);
            _allAccountsSnapshotExpiresAt = DateTimeOffset.MinValue;
        }

        private static async Task RemoveGdkeyFromUdkey(string udkey, string gdkey)
        {
            Device? device;
            if (UsePostgres)
            {
                device = await PostgresStore.GetDeviceAsync(udkey);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Device>()
                    .Where(d => d.UdKey == udkey)
                    .Get();
                device = response.Models.FirstOrDefault();
            }

            if (device == null)
            {
                return;
            }

            device.Gdkeys?.Remove(gdkey);

            if (UsePostgres)
            {
                await PostgresStore.UpdateDeviceAsync(device);
            }
            else
            {
                await device.Update<Device>();
            }
        }

        // Gets user data from specific account
        public static async Task<T?> GetYwpUserAsync<T>(string gdkey, string tableId)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            if (account == null) return default;
            if (!account.YwpUserTables.TryGetValue(tableId, out var tbl) || tbl == null)
                return default;
            JToken token = JToken.FromObject(tbl);
            var obj = token.ToObject<T>();

            if (obj is YwpUserData ywp)
            {
                await ywp.HitodamaRecover(gdkey);
            }

            return obj;
        }

        public static async Task<T?> GetYwpUserFreshAsync<T>(string gdkey, string tableId)
        {
            Account? account;
            if (UsePostgres)
            {
                account = await PostgresStore.GetAccountByGdkeyAsync(gdkey);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Account>()
                    .Where(item => item.Gdkey == gdkey)
                    .Get();
                account = response.Models.FirstOrDefault();
            }
            if (account?.YwpUserTables == null ||
                !account.YwpUserTables.TryGetValue(tableId, out var table) ||
                table == null)
            {
                return default;
            }

            return JToken.FromObject(table).ToObject<T>();
        }

        public static async Task DeleteYwpUserAsync(string gdkey, string tableId)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            account.YwpUserTables!.Remove(tableId);
            account.IsDirty = true;
        }
        public static async Task<T?> GetYwpUserFromJson<T>(string tableId, Dictionary<string, object?> YwpUserTables, string? gdkey)
        {
            var tbl = YwpUserTables[tableId];
            if (tbl == null)
                return default;
            JToken token = JToken.FromObject(tbl);
            var obj = token.ToObject<T>();

            if (gdkey != null && obj is YwpUserData ywp)
            {
                await ywp.HitodamaRecover(gdkey);
            }
            return obj;
        }

        public static async Task<Dictionary<string, object?>> GetEntireUserData(string gdkey)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey);
            return account.YwpUserTables!;
        }
        
        public static async Task<string> GetGdkeyFromCharacterId(string charId)
        {
            Account? cachedAccount = _accountCache.Values.FirstOrDefault(
                account => string.Equals(
                    account.CharacterId,
                    charId,
                    StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(cachedAccount?.Gdkey))
            {
                return cachedAccount.Gdkey;
            }

            Account? account;
            if (UsePostgres)
            {
                account = await PostgresStore.GetAccountByCharacterIdAsync(charId);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Account>()
                    .Where(a => a.CharacterId == charId)
                    .Get();
                account = response.Models.FirstOrDefault();
            }
            if (!string.IsNullOrWhiteSpace(account?.Gdkey))
            {
                _accountCache[account.Gdkey] = account;
            }
            return account?.Gdkey ?? string.Empty;
        }

        public static async Task TransferGdkeys(string udkeyFrom, string udkeyTo)
        {
            if (string.IsNullOrWhiteSpace(udkeyFrom) ||
                string.IsNullOrWhiteSpace(udkeyTo))
            {
                throw new ArgumentException("Both device identifiers are required.");
            }

            if (string.Equals(udkeyFrom, udkeyTo, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The source and destination devices are identical.");
            }

            Device? fromDevice;
            Device? toDevice;
            if (UsePostgres)
            {
                fromDevice = await PostgresStore.GetDeviceAsync(udkeyFrom);
                toDevice = await PostgresStore.GetDeviceAsync(udkeyTo);
            }
            else
            {
                var fromResponse = await SupabaseClient!
                    .From<Device>()
                    .Where(d => d.UdKey == udkeyFrom)
                    .Get();

                var toResponse = await SupabaseClient!
                    .From<Device>()
                    .Where(d => d.UdKey == udkeyTo)
                    .Get();

                fromDevice = fromResponse.Models.FirstOrDefault();
                toDevice = toResponse.Models.FirstOrDefault();
            }

            if (fromDevice == null)
                throw new Exception($"Device {udkeyFrom} not found");

            if (toDevice == null)
                throw new Exception($"Device {udkeyTo} not found");

            List<string> transferredGdkeys = (fromDevice.Gdkeys ?? [])
                .Where(gdkey => !string.IsNullOrWhiteSpace(gdkey))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (transferredGdkeys.Count == 0)
            {
                throw new InvalidOperationException(
                    "The linked email does not contain any saves.");
            }

            // Persist every pending save before changing device ownership, then
            // keep account.udkey in sync with the device association.
            foreach (string gdkey in transferredGdkeys)
            {
                await FlushAccountNowAsync(gdkey);
                Account account = await GetAccountFromGdkeyAsync(gdkey);
                if (account == null)
                {
                    throw new InvalidOperationException(
                        $"Linked save {gdkey} no longer exists.");
                }

                account.Udkey = udkeyTo;
                account.IsDirty = true;
                await FlushAccountNowAsync(gdkey);
            }

            // Restoring replaces the temporary saves created on the new
            // installation with the saves linked to the verified email.
            toDevice.Gdkeys = transferredGdkeys;
            fromDevice.Gdkeys = [];

            if (UsePostgres)
            {
                await PostgresStore.UpdateDeviceAsync(toDevice);
                await PostgresStore.UpdateDeviceAsync(fromDevice);
            }
            else
            {
                await SupabaseClient!
                    .From<Device>()
                    .Update(toDevice);

                await SupabaseClient!
                    .From<Device>()
                    .Update(fromDevice);
            }
        }
        public static async Task<Mail?> GetDataByMail(string email)
        {
            string normalizedEmail = email.Trim().ToLowerInvariant();
            if (UsePostgres)
            {
                return await PostgresStore.GetMailAsync(normalizedEmail);
            }

            var response = await SupabaseClient!
                .From<Mail>()
                .Where(a => a.MailAddress == normalizedEmail)
                .Get();
            return response.Models.FirstOrDefault();
        }
        public static async Task AddOrEditEmail(string email, string udkey)
        {
            var mail = new Mail
            {
                MailAddress = email.Trim().ToLowerInvariant(),
                CurrentUdkey = udkey
            };

            if (UsePostgres)
            {
                await PostgresStore.UpsertMailAsync(mail);
            }
            else
            {
                await SupabaseClient!
                    .From<Mail>()
                    .Upsert(mail);
            }
        }
        public static async Task<string> GetGdkeyFromUserId(string userId)
        {
            Account? cachedAccount = _accountCache.Values.FirstOrDefault(
                account => string.Equals(
                    account.UserId,
                    userId,
                    StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(cachedAccount?.Gdkey))
            {
                return cachedAccount.Gdkey;
            }

            Account? account;
            if (UsePostgres)
            {
                account = await PostgresStore.GetAccountByUserIdAsync(userId);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Account>()
                    .Where(a => a.UserId == userId)
                    .Get();
                account = response.Models.FirstOrDefault();
            }
            if (!string.IsNullOrWhiteSpace(account?.Gdkey))
            {
                _accountCache[account.Gdkey] = account;
            }
            return account?.Gdkey ?? string.Empty;
        }

        public static async Task<string> GetLastLoginTime(string gdkey)
        {
            var account = await GetAccountFromGdkeyAsync(gdkey); // Pull from cache first
            return account?.LastLoginTime!;
        }

        // Gets all corresponding GDKeys from under a specified UDKey.
        public static async Task<List<string>> GetGdkeysFromUdkeyAsync(string udkey)
        {
            Device? device;
            if (UsePostgres)
            {
                device = await PostgresStore.GetDeviceAsync(udkey);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Device>()
                    .Where(d => d.UdKey == udkey)
                    .Get();
                device = response.Models.FirstOrDefault();
            }

            if (device?.Gdkeys != null)
            {
                foreach (var gdkey in device.Gdkeys)
                {
                    var account = await GetAccountFromGdkeyAsync(gdkey);

                    if (string.IsNullOrEmpty(account.Udkey))
                    {
                        account.Udkey = udkey;
                        account.IsDirty = true;
                    }
                }
            }

            return device?.Gdkeys ?? new List<string>();
        }

        // Add a gdkey association to a udkey
        public static async Task AddAccountToDevice(string udkey, string gdkey)
        {
            Device? device;
            if (UsePostgres)
            {
                device = await PostgresStore.GetDeviceAsync(udkey);
            }
            else
            {
                var response = await SupabaseClient!
                    .From<Device>()
                    .Where(d => d.UdKey == udkey)
                    .Get();
                device = response.Models.FirstOrDefault();
            }

            if (device == null)
            {
                device = new Device { UdKey = udkey, Gdkeys = new List<string> { gdkey } };
                if (UsePostgres)
                {
                    await PostgresStore.InsertDeviceAsync(device);
                }
                else
                {
                    await SupabaseClient!.From<Device>().Insert(device);
                }
            }
            else
            {
                if (device.Gdkeys == null) device.Gdkeys = new List<string>();
                if (!device.Gdkeys.Contains(gdkey, StringComparer.Ordinal))
                {
                    device.Gdkeys.Add(gdkey);
                }

                if (UsePostgres)
                {
                    await PostgresStore.UpdateDeviceAsync(device);
                }
                else
                {
                    await device.Update<Device>();
                }
            }
        }

        public static async Task<Account?> FindAccountByAnyIdAsync(string playerId)
        {
            Account? cached = _accountCache.Values.FirstOrDefault(account =>
                string.Equals(account.Gdkey, playerId, StringComparison.Ordinal) ||
                string.Equals(account.CharacterId, playerId, StringComparison.Ordinal) ||
                string.Equals(account.UserId, playerId, StringComparison.Ordinal));
            if (cached != null)
            {
                return cached;
            }

            Account? account;
            if (UsePostgres)
            {
                account = await PostgresStore.FindAccountByAnyIdAsync(playerId);
            }
            else
            {
                var gdkeyResponse = await SupabaseClient!
                    .From<Account>()
                    .Where(item => item.Gdkey == playerId)
                    .Get();
                account = gdkeyResponse.Models.FirstOrDefault();

                if (account == null)
                {
                    var characterResponse = await SupabaseClient!
                        .From<Account>()
                        .Where(item => item.CharacterId == playerId)
                        .Get();
                    account = characterResponse.Models.FirstOrDefault();
                }

                if (account == null)
                {
                    var userResponse = await SupabaseClient!
                        .From<Account>()
                        .Where(item => item.UserId == playerId)
                        .Get();
                    account = userResponse.Models.FirstOrDefault();
                }
            }

            if (!string.IsNullOrWhiteSpace(account?.Gdkey))
            {
                _accountCache[account.Gdkey] = account;
            }
            return account;
        }
    }
}
