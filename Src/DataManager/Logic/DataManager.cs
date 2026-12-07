using System.Data.Common;

namespace Puniemu.Src.DataManager.Logic
{
    public static class DataManager
    {
        public static GameDataManager GameDataManager = new GameDataManager();

        public static string? SupabaseKey { get; private set; }

        public static string? SupabaseURL { get; private set; }

        public static string DatabaseProvider { get; private set; } = "Supabase";

        public static string? PostgresConnectionString { get; private set; }

        public static bool IsPostgresDatabase =>
            string.Equals(DatabaseProvider, "Postgres", StringComparison.OrdinalIgnoreCase);

        // If false, the data download will be downloaded from a different server rather than the Supabase storage. Supabase storage method isnt implemented yet
        public static bool IsDataDownloadFromSupabase { get; private set; }

        //0 if the data is retrieved from Supabase
        public static string? DataDownloadURL { get; private set; }

        public static string? GameVersion { get; private set; }

        public static string EmailForAuthMessages { get; private set; }

        public static string AppPasswordForAuthMessages { get; private set; }
        //Can be displayed in text boxes
        public static string? ServerName { get; private set; }

        //Specifies if the current run is meant for WibWob or Puni
        public static bool IsWibWob { get; set; }

        // Current ARM64 Wib Wob reads item lotteries as packed strings, even
        // when other Wib Wob fields use object arrays. Only old 32-bit clients
        // require the optional legacy item-array format.
        public static bool LegacyWibWobItemDropArrays { get; set; }

        public static bool DevInstanceMode { get; private set; }
        public static string? GameServerBaseUrl { get; private set; }

        //is the data download built in?
        public static void StaticInit(IConfiguration config)
        {
            DatabaseProvider = config["DatabaseProvider"]?.Trim() ?? "Supabase";
            PostgresConnectionString = config.GetConnectionString("Puniemu");
            if (!string.Equals(DatabaseProvider, "Supabase", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(DatabaseProvider, "Postgres", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "DatabaseProvider must be either 'Supabase' or 'Postgres'.");
            }

            if (IsPostgresDatabase && string.IsNullOrWhiteSpace(PostgresConnectionString))
            {
                throw new InvalidDataException(
                    "ConnectionStrings:Puniemu is required when DatabaseProvider is Postgres.");
            }

            SupabaseKey = config["SupabaseKey"];
            SupabaseURL = config["SupabaseURL"];
            GameVersion = config["GameVersion"];
            ServerName = config["ServerName"];
            EmailForAuthMessages = config["EmailForAuthMessages"];
            AppPasswordForAuthMessages = config["AppPasswordForAuthMessages"];
            if (bool.TryParse(config["IsWibWob"], out bool isWib))
            {
                IsWibWob = isWib;
            }
            else throw new InvalidDataException("Please specify 'IsWibWob' as true or false in appsettings.");
            LegacyWibWobItemDropArrays = bool.TryParse(
                config["LegacyWibWobItemDropArrays"], out bool legacyItemArrays) && legacyItemArrays;
            DevInstanceMode = bool.TryParse(config["DevInstanceMode"], out bool devInstance) && devInstance;
            GameServerBaseUrl = null;
            if (!string.IsNullOrWhiteSpace(config["GameServerBaseUrl"]))
            {
                if (!Uri.TryCreate(config["GameServerBaseUrl"], UriKind.Absolute, out var publicUrl) ||
                    publicUrl.Scheme is not ("https" or "http") || publicUrl.UserInfo.Length != 0 ||
                    publicUrl.AbsolutePath != "/" || publicUrl.Query.Length != 0 || publicUrl.Fragment.Length != 0)
                    throw new InvalidDataException("GameServerBaseUrl must be an HTTP(S) origin without credentials, path or query.");
                GameServerBaseUrl = publicUrl.GetLeftPart(UriPartial.Authority);
            }
            //now check if the data download link is 0. if it is, it means we will draw the data download files from supabase storage
            if (int.TryParse(config["DataDownloadURL"], out int result) && result == 0)
            {
                IsDataDownloadFromSupabase = true;
            }
            else DataDownloadURL = config["DataDownloadURL"];
            if (DevInstanceMode)
            {
                // Refuse before database initialization if a copied production
                // configuration would connect this dev instance to player data.
                if (!IsPostgresDatabase || string.IsNullOrWhiteSpace(PostgresConnectionString))
                    throw new InvalidDataException("DevInstanceMode requires the dedicated PostgreSQL database puniemu_dev.");
                var devDatabase = new Npgsql.NpgsqlConnectionStringBuilder(PostgresConnectionString);
                if (devDatabase.Database != "puniemu_dev" || devDatabase.Username != "puniemu_dev" ||
                    devDatabase.Host is not ("127.0.0.1" or "localhost" or "::1") ||
                    string.IsNullOrWhiteSpace(devDatabase.Password) || devDatabase.Password == "CHANGE_ME")
                    throw new InvalidDataException("The dev database must be local, named puniemu_dev, with user puniemu_dev and its own password.");
                if (GameServerBaseUrl != "https://api.wibwop.shop" ||
                    DataDownloadURL != "https://api.wibwop.shop/eal/")
                    throw new InvalidDataException("This dev instance requires https://api.wibwop.shop and its /eal/ download URL.");
                if (!string.Equals(config["Urls"], "http://127.0.0.1:5081", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("This dev instance must listen separately on http://127.0.0.1:5081.");
            }
            if (IsWibWob)
                Server.GameServer.Logic.WibWobLevelTablePublication.Apply(GameDataManager.GamedataCache);
        }
    }
}
