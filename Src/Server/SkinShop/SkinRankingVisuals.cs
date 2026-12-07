using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Npgsql;

namespace Puniemu.Src.Server.SkinShop;

public sealed record PublicEquippedSkin(string UserId, long YoukaiId, string SkinId);
public interface ISkinRankingStore
{
    Task<IReadOnlyList<PublicEquippedSkin>> ReadRankingAsync(string[] publicUserIds);
}

// Public rankings expose appearances only. No wallet or account secret is sent.
public sealed class SkinRankingVisuals(ISkinRankingStore? store, SkinCatalog catalog, ILogger logger)
{
    private static readonly string[] Tables = ["ywp_user_all_rank", "ywp_user_friend_rank",
        "ywp_user_league_rank", "ywp_user_friend_star_rank", "ywp_user_friend_dictionary_rank"];

    public async Task AddToResponseAsync(Dictionary<string, object?> response)
    {
        var arrays = new Dictionary<string, JArray>();
        foreach (var key in Tables)
        {
            if (!response.TryGetValue(key, out var value) || value == null) continue;
            var token = value is JToken existing ? existing.DeepClone() : JToken.FromObject(value);
            if (token is not JArray array) continue;
            foreach (var row in array.OfType<JObject>()) row["wwrbSkinResourceId"] = 0;
            arrays[key] = array;
        }
        if (arrays.Count == 0) return;

        var rows = arrays.Values.SelectMany(a => a.OfType<JObject>()).ToArray();
        var users = rows.Select(r => r.Value<string>("userId"))
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 128)
            .Select(s => s!).Distinct(StringComparer.Ordinal).ToArray();
        var visuals = new Dictionary<(string, long), int>();
        try
        {
            if (store != null)
            {
                var definitions = catalog.Read().Skins.Where(s => s.Enabled)
                    .ToDictionary(s => s.Id, StringComparer.Ordinal);
                foreach (var chunk in users.Chunk(256))
                {
                    var allowed = chunk.ToHashSet(StringComparer.Ordinal);
                    foreach (var equipped in await store.ReadRankingAsync(chunk))
                        if (allowed.Contains(equipped.UserId)
                            && definitions.TryGetValue(equipped.SkinId, out var skin)
                            && skin.YoukaiIds.Contains(equipped.YoukaiId))
                            visuals[(equipped.UserId, equipped.YoukaiId)] = checked((int)skin.ResourceId);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or NpgsqlException or HttpRequestException
                                   or TaskCanceledException or System.Text.Json.JsonException)
        {
            visuals.Clear();
            logger.LogWarning("Ranking appearance sync unavailable ({Type})", ex.GetType().Name);
        }
        foreach (var row in rows)
            if (row.Value<string>("userId") is { } user && row.Value<long?>("youkaiId") is { } youkai
                && visuals.TryGetValue((user, youkai), out var resource))
                row["wwrbSkinResourceId"] = resource;
        foreach (var (key, array) in arrays) response[key] = array;
    }
}
