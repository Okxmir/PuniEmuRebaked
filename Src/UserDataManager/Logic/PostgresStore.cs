using Newtonsoft.Json;
using Npgsql;
using NpgsqlTypes;
using Puniemu.Src.UserDataManager.DataClasses;
using GlobalGlobule = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleCatalog;
using GlobuleEvent = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleEvent;
using GlobuleProgress = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleProgress;

namespace Puniemu.Src.UserDataManager.Logic
{
    internal static class PostgresStore
    {
        private static NpgsqlDataSource? _dataSource;

        private static NpgsqlDataSource DataSource => _dataSource ??
            throw new InvalidOperationException("PostgreSQL has not been initialized.");

        private static readonly GlobalGlobule.Mission[] CommunityGoals =
            GlobalGlobule.Missions.Where(mission => mission.Global).ToArray();
        private static readonly string[] CommunityMetrics = CommunityGoals.Select(mission => mission.Metric).ToArray();
        private static readonly long[] CommunityTargets = CommunityGoals.Select(mission => mission.Target).ToArray();

        public static async Task InitializeGlobalGlobuleAsync()
        {
            const string sql = """
                WITH history AS (
                    SELECT COALESCE(SUM((ywp_user_tables -> @table -> 'counts' ->> 'score')::bigint), 0) AS score,
                           COALESCE(MAX(claimed.step), 0) AS finished
                    FROM public.account
                    LEFT JOIN LATERAL (
                        SELECT MAX((claim[1])::int) AS step
                        FROM regexp_matches(ywp_user_tables ->> 'ywp_user_mission', @claimPattern, 'g') AS claim
                    ) AS claimed ON true
                    WHERE NOT EXISTS (SELECT 1 FROM public.global_globule_community)
                )
                INSERT INTO public.global_globule_community AS state (singleton, step, progress)
                SELECT true,
                       CASE WHEN finished > 0 THEN finished + 1 WHEN score >= @firstTarget THEN 2 ELSE 1 END,
                       CASE WHEN finished = 0 AND score < @firstTarget THEN score::bigint ELSE 0 END
                FROM history
                ON CONFLICT (singleton) DO UPDATE SET step = state.step + 1, progress = 0
                WHERE state.step <= cardinality(@targets) AND state.progress >= (@targets)[state.step]
                """;
            await using var command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("table", GlobuleProgress.Table);
            command.Parameters.AddWithValue("firstTarget", CommunityTargets[0]);
            command.Parameters.AddWithValue("targets", CommunityTargets);
            // The packed mission row is seq|missionId|appear|target|progress|status|new|unk.
            // Status 1 is an already collected reward, and proves all earlier steps finished.
            command.Parameters.AddWithValue("claimPattern", @"(?:^|\*)[^*|]*\|99100([1-8])(?:\|[^*|]*){3}\|1(?=\||\*|$)");
            await command.ExecuteNonQueryAsync();
        }

        public static async Task<IReadOnlyDictionary<string, long>> GetGlobalGlobuleTotalsAsync()
        {
            await using var command = DataSource.CreateCommand(
                "SELECT step, progress FROM public.global_globule_community WHERE singleton");
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
                throw new InvalidOperationException("Global Globule community progress is not initialized.");
            int step = reader.GetInt32(0);
            long progress = reader.GetInt64(1);
            var totals = new Dictionary<string, long>(StringComparer.Ordinal);
            for (int i = 0; i < CommunityGoals.Length && i < step; i++)
                totals.Add(CommunityMetrics[i], i + 1 < step ? CommunityTargets[i] : progress);
            return totals;
        }

        public static async Task InitializeAsync(string connectionString)
        {
            _dataSource = NpgsqlDataSource.Create(connectionString);
            await using NpgsqlCommand command = DataSource.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync();
        }

        public static async ValueTask DisposeAsync()
        {
            if (_dataSource != null)
            {
                await _dataSource.DisposeAsync();
                _dataSource = null;
            }
        }

        public static Task<Account?> GetAccountByGdkeyAsync(string gdkey) =>
            GetSingleAccountAsync("gdkey = @value", gdkey);

        public static Task<Account?> GetAccountByCharacterIdAsync(string characterId) =>
            GetSingleAccountAsync("character_id = @value", characterId);

        public static Task<Account?> GetAccountByUserIdAsync(string userId) =>
            GetSingleAccountAsync("user_id = @value", userId);

        public static Task<Account?> FindAccountByAnyIdAsync(string value) =>
            GetSingleAccountAsync(
                "gdkey = @value OR character_id = @value OR user_id = @value",
                value);

        private static async Task<Account?> GetSingleAccountAsync(
            string predicate,
            string value)
        {
            string sql = $"""
                SELECT gdkey, character_id, udkey, user_id, ywp_user_tables,
                       last_lgn_time, start_date, opening_tutorial_flag
                FROM public.account
                WHERE {predicate}
                LIMIT 1
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("value", value);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadAccount(reader) : null;
        }

        public static async Task<List<Account>> GetAllAccountsAsync()
        {
            const string sql = """
                SELECT gdkey, character_id, udkey, user_id, ywp_user_tables,
                       last_lgn_time, start_date, opening_tutorial_flag
                FROM public.account
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            List<Account> accounts = [];
            while (await reader.ReadAsync())
            {
                accounts.Add(ReadAccount(reader));
            }
            return accounts;
        }

        public static async Task<List<Account>> GetRankingAccountsAsync()
        {
            const string sql = """
                SELECT gdkey, character_id, '' AS udkey, user_id,
                       jsonb_build_object(
                           'ywp_user_data', ywp_user_tables::jsonb -> 'ywp_user_data',
                           'ywp_user_score_attack_season', ywp_user_tables::jsonb -> 'ywp_user_score_attack_season',
                           'ywp_user_self_rank', ywp_user_tables::jsonb -> 'ywp_user_self_rank'),
                       NULL::text AS last_lgn_time, 0::bigint AS start_date, false AS opening_tutorial_flag
                FROM public.account
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            List<Account> accounts = [];
            while (await reader.ReadAsync()) accounts.Add(ReadAccount(reader));
            return accounts;
        }

        public static async Task<List<Account>> GetChristmasScrambleAccountsAsync()
        {
            // Read the two fields needed for standings, not every player's
            // inventory, battle logs, device identifier and other account data.
            const string sql = """
                SELECT gdkey, character_id, '' AS udkey, user_id,
                       jsonb_build_object(
                           'ywp_user_data', ywp_user_tables::jsonb -> 'ywp_user_data',
                           @eventKey, ywp_user_tables::jsonb -> @eventKey),
                       NULL::text AS last_lgn_time, 0::bigint AS start_date, false AS opening_tutorial_flag
                FROM public.account
                WHERE ywp_user_tables::jsonb ? @eventKey
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("eventKey", Server.GameServer.Logic.Scramble.ScrambleSave.StorageTable);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            List<Account> accounts = [];
            while (await reader.ReadAsync()) accounts.Add(ReadAccount(reader));
            return accounts;
        }

        public static async Task InsertAccountAsync(Account account)
        {
            const string sql = """
                INSERT INTO public.account
                    (gdkey, character_id, udkey, user_id, ywp_user_tables,
                     last_lgn_time, start_date, opening_tutorial_flag)
                VALUES
                    (@gdkey, @character_id, @udkey, @user_id, @ywp_user_tables,
                     @last_lgn_time, @start_date, @opening_tutorial_flag)
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            AddAccountParameters(command, account);
            await command.ExecuteNonQueryAsync();
        }

        private const string SaveAccountFields = """
            UPDATE public.account
            SET character_id = @character_id, udkey = @udkey, user_id = @user_id,
                ywp_user_tables = @ywp_user_tables, last_lgn_time = @last_lgn_time,
                start_date = @start_date, opening_tutorial_flag = @opening_tutorial_flag
            """;

        public static async Task UpdateAccountAsync(Account account)
        {
            const string sql = SaveAccountFields + " WHERE gdkey = @gdkey";
            if (GlobuleEvent.Enabled)
            {
                await UpdateAccountWithGlobalGlobuleAsync(account);
                return;
            }
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            AddAccountParameters(command, account);
            int affected = await command.ExecuteNonQueryAsync();
            if (affected != 1)
            {
                throw new InvalidOperationException(
                    $"Account {account.Gdkey} was not found during update.");
            }
        }

        private static async Task UpdateAccountWithGlobalGlobuleAsync(Account account)
        {
            // A save and its contribution commit together. Frozen retries have
            // zero delta, and the singleton update serializes competing battles.
            const string sql = $"""
                WITH previous AS MATERIALIZED (
                    SELECT ywp_user_tables FROM public.account WHERE gdkey = @gdkey FOR UPDATE
                ), saved AS (
                    {SaveAccountFields}
                    FROM previous
                    WHERE account.gdkey = @gdkey
                    RETURNING previous.ywp_user_tables AS old_tables, account.ywp_user_tables AS new_tables
                ), changes AS MATERIALIZED (
                    SELECT ARRAY(
                        SELECT GREATEST(0, CASE WHEN metric = @bossMetric THEN
                            COALESCE(((regexp_match(new_tables ->> 'ywp_user_stage', @bossClearPattern))[1])::bigint, 0) -
                            COALESCE(((regexp_match(old_tables ->> 'ywp_user_stage', @bossClearPattern))[1])::bigint, 0)
                        ELSE
                            COALESCE((new_tables -> @table -> 'counts' ->> metric)::bigint, 0) -
                            COALESCE((old_tables -> @table -> 'counts' ->> metric)::bigint, 0)
                        END)
                        FROM unnest(@metrics) WITH ORDINALITY AS goal(metric, position)
                        ORDER BY position
                    ) AS amounts
                    FROM saved
                ), advance AS (
                    UPDATE public.global_globule_community AS state
                    SET step = CASE WHEN state.progress + changes.amounts[state.step] >= (@targets)[state.step]
                                    THEN state.step + 1 ELSE state.step END,
                        progress = CASE WHEN state.progress + changes.amounts[state.step] >= (@targets)[state.step]
                                        THEN 0 ELSE state.progress + changes.amounts[state.step] END
                    FROM changes
                    WHERE state.singleton AND state.step <= cardinality(@targets)
                      AND EXISTS (SELECT 1 FROM unnest(changes.amounts) AS amount WHERE amount > 0)
                    RETURNING state.step
                )
                SELECT count(*) FROM saved
                """;
            await using var command = DataSource.CreateCommand(sql);
            AddAccountParameters(command, account);
            command.Parameters.AddWithValue("table", GlobuleProgress.Table);
            command.Parameters.AddWithValue("bossMetric", GlobalGlobule.BossClearsMetric);
            command.Parameters.AddWithValue("bossClearPattern",
                $@"(?:^|\*){GlobalGlobule.BossStage}(?:\|[^|*]*){{5}}\|([0-9]{{1,10}})(?:\||\*|$)");
            command.Parameters.AddWithValue("metrics", CommunityMetrics);
            command.Parameters.AddWithValue("targets", CommunityTargets);
            if ((long)(await command.ExecuteScalarAsync())! != 1)
                throw new InvalidOperationException("The account was not found during update.");
        }

        public static async Task DeleteAccountAsync(string gdkey)
        {
            await using NpgsqlCommand command = DataSource.CreateCommand(
                "DELETE FROM public.account WHERE gdkey = @gdkey");
            command.Parameters.AddWithValue("gdkey", gdkey);
            await command.ExecuteNonQueryAsync();
        }

        public static async Task<Device?> GetDeviceAsync(string udkey)
        {
            const string sql = "SELECT udkey, gdkeys FROM public.device WHERE udkey = @udkey LIMIT 1";
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("udkey", udkey);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadDevice(reader) : null;
        }

        public static async Task<bool> DeviceExistsAsync(string udkey)
        {
            await using NpgsqlCommand command = DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM public.device WHERE udkey = @udkey)");
            command.Parameters.AddWithValue("udkey", udkey);
            return (bool)(await command.ExecuteScalarAsync() ?? false);
        }

        public static async Task InsertDeviceAsync(Device device)
        {
            const string sql = "INSERT INTO public.device (udkey, gdkeys) VALUES (@udkey, @gdkeys)";
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            AddDeviceParameters(command, device);
            await command.ExecuteNonQueryAsync();
        }

        public static async Task UpdateDeviceAsync(Device device)
        {
            const string sql = "UPDATE public.device SET gdkeys = @gdkeys WHERE udkey = @udkey";
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            AddDeviceParameters(command, device);
            int affected = await command.ExecuteNonQueryAsync();
            if (affected != 1)
            {
                throw new InvalidOperationException(
                    $"Device {device.UdKey} was not found during update.");
            }
        }

        public static async Task<Mail?> GetMailAsync(string email)
        {
            const string sql = "SELECT mail, \"currentUdkey\" FROM public.mail WHERE mail = @mail LIMIT 1";
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("mail", email);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return null;
            }
            return new Mail
            {
                MailAddress = reader.GetString(0),
                CurrentUdkey = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)
            };
        }

        public static async Task UpsertMailAsync(Mail mail)
        {
            const string sql = """
                INSERT INTO public.mail (mail, "currentUdkey")
                VALUES (@mail, @current_udkey)
                ON CONFLICT (mail) DO UPDATE
                SET "currentUdkey" = EXCLUDED."currentUdkey"
                """;
            await using NpgsqlCommand command = DataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("mail", mail.MailAddress!);
            command.Parameters.AddWithValue(
                "current_udkey",
                (object?)mail.CurrentUdkey ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        private static void AddAccountParameters(
            NpgsqlCommand command,
            Account account)
        {
            command.Parameters.AddWithValue("gdkey", account.Gdkey!);
            command.Parameters.AddWithValue(
                "character_id", (object?)account.CharacterId ?? DBNull.Value);
            command.Parameters.AddWithValue("udkey", account.Udkey);
            command.Parameters.AddWithValue(
                "user_id", (object?)account.UserId ?? DBNull.Value);
            command.Parameters.Add(
                new NpgsqlParameter("ywp_user_tables", NpgsqlDbType.Jsonb)
                {
                    Value = account.YwpUserTables == null
                        ? DBNull.Value
                        : JsonConvert.SerializeObject(account.YwpUserTables)
                });
            command.Parameters.AddWithValue(
                "last_lgn_time", (object?)account.LastLoginTime ?? DBNull.Value);
            command.Parameters.AddWithValue("start_date", account.StartDate);
            command.Parameters.AddWithValue(
                "opening_tutorial_flag", account.OpeningTutorialFlag);
        }

        private static void AddDeviceParameters(
            NpgsqlCommand command,
            Device device)
        {
            command.Parameters.AddWithValue("udkey", device.UdKey!);
            command.Parameters.Add(
                new NpgsqlParameter(
                    "gdkeys",
                    NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = device.Gdkeys == null
                        ? DBNull.Value
                        : device.Gdkeys.ToArray()
                });
        }

        private static Account ReadAccount(NpgsqlDataReader reader)
        {
            Dictionary<string, object?> tables = [];
            if (!reader.IsDBNull(4))
            {
                string json = reader.GetString(4);
                tables = JsonConvert.DeserializeObject<Dictionary<string, object?>>(json)
                    ?? [];
            }

            return new Account
            {
                Gdkey = reader.GetString(0),
                CharacterId = reader.IsDBNull(1) ? null : reader.GetString(1),
                Udkey = reader.GetString(2),
                UserId = reader.IsDBNull(3) ? null : reader.GetString(3),
                YwpUserTables = tables,
                LastLoginTime = reader.IsDBNull(5) ? null : reader.GetString(5),
                StartDate = reader.IsDBNull(6) ? 0 : reader.GetInt64(6),
                OpeningTutorialFlag = !reader.IsDBNull(7) && reader.GetBoolean(7)
            };
        }

        private static Device ReadDevice(NpgsqlDataReader reader) => new()
        {
            UdKey = reader.GetString(0),
            Gdkeys = reader.IsDBNull(1)
                ? []
                : reader.GetFieldValue<string[]>(1).ToList()
        };
    }
}
