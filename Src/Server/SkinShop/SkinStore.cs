using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using Config = Puniemu.Src.DataManager.Logic.DataManager;

namespace Puniemu.Src.Server.SkinShop;

public interface ISkinStore
{
    Task<JsonObject> Execute(string account, string operation, JsonObject args, CancellationToken cancellation = default);
}

// The database function serializes each wallet and commits charge + ownership + ledger together.
public sealed class SkinStore : ISkinStore, ISkinRankingStore
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };
    public async Task<IReadOnlyList<PublicEquippedSkin>> ReadRankingAsync(string[] publicUserIds)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(publicUserIds);
        string json;
        if (Config.IsPostgresDatabase)
        {
            await using var connection = new NpgsqlConnection(Config.PostgresConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT public.wwrb_skin_ranking(@users)", connection);
            command.Parameters.AddWithValue("users", NpgsqlDbType.Jsonb, payload);
            json = (string)(await command.ExecuteScalarAsync() ?? "[]");
        }
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Config.SupabaseURL?.TrimEnd('/') + "/rest/v1/rpc/wwrb_skin_ranking");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Config.SupabaseKey);
            request.Headers.Add("apikey", Config.SupabaseKey);
            request.Content = new StringContent("{\"p_user_ids\":" + payload + "}", Encoding.UTF8, "application/json");
            using var response = await Client.SendAsync(request);
            if (!response.IsSuccessStatusCode) throw new IOException("Ranking appearances unavailable");
            json = await response.Content.ReadAsStringAsync();
        }
        return System.Text.Json.JsonSerializer.Deserialize<PublicEquippedSkin[]>(json, SkinCatalog.Json) ?? [];
    }

    public async Task<JsonObject> Execute(string account, string operation, JsonObject args, CancellationToken cancellation = default)
    {
        string json;
        if (Config.IsPostgresDatabase)
        {
            await using var connection = new NpgsqlConnection(Config.PostgresConnectionString);
            await connection.OpenAsync(cancellation);
            await using var command = new NpgsqlCommand("SELECT public.wwrb_skin_action(@a,@o,@j)", connection);
            command.Parameters.AddWithValue("a", account);
            command.Parameters.AddWithValue("o", operation);
            command.Parameters.AddWithValue("j", NpgsqlDbType.Jsonb, args.ToJsonString());
            json = (string)(await command.ExecuteScalarAsync(cancellation) ?? throw new IOException("Empty skin state"));
        }
        else
        {
            var payload = new JsonObject { ["p_account"] = account, ["p_operation"] = operation, ["p_args"] = args.DeepClone() };
            using var request = new HttpRequestMessage(HttpMethod.Post, Config.SupabaseURL?.TrimEnd('/') + "/rest/v1/rpc/wwrb_skin_action");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Config.SupabaseKey);
            request.Headers.Add("apikey", Config.SupabaseKey);
            request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await Client.SendAsync(request, cancellation);
            json = await response.Content.ReadAsStringAsync(cancellation);
            if (!response.IsSuccessStatusCode)
            {
                var message = JsonNode.Parse(json)?["message"]?.GetValue<string>();
                if (message is "insufficient_credits" or "skin_not_owned" or "request_id_conflict") throw new SkinRequestException(message);
                throw new IOException("Skin storage unavailable");
            }
        }
        return JsonNode.Parse(json)?.AsObject() ?? throw new IOException("Invalid skin state");
    }
}
public sealed class SkinRequestException(string code) : Exception(code);
