using System.Text.Json;
using System.Text.RegularExpressions;

namespace Puniemu.Src.Server.SkinShop;

public sealed record SkinDefinition(string Id, string Name, string Description, string Rarity,
    long[] YoukaiIds, long ResourceId, string Preview, string Portrait, bool Enabled = true);
public sealed record SkinOffer(string Id, string SkinId, long Price, bool Visible = true,
    DateTimeOffset? StartsAt = null, DateTimeOffset? EndsAt = null, int Order = 0);
public sealed record SkinCatalogData(int SchemaVersion, long Revision, SkinDefinition[] Skins, SkinOffer[] Offers);

// One atomic file replacement publishes all three logical masters together.
// Invalid edits retain the last valid snapshot, never a half-written catalog.
public sealed class SkinCatalog(string path, ILogger logger)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object gate = new();
    private SkinCatalogData current = new(1, 0, [], []);
    private DateTime loadedAt;
    private DateTime attemptedAt;
    public SkinCatalogData Read()
    {
        lock (gate)
        {
            if (!File.Exists(path)) return current;
            var modified = File.GetLastWriteTimeUtc(path);
            if (modified == loadedAt || modified == attemptedAt) return current;
            attemptedAt = modified;
            try
            {
                var next = JsonSerializer.Deserialize<SkinCatalogData>(File.ReadAllText(path), Json)
                    ?? throw new InvalidDataException("Empty skin catalog");
                Validate(next);
                if (next.Revision < current.Revision) throw new InvalidDataException("Catalog revision cannot go backwards");
                foreach (var old in current.Skins)
                {
                    var replacement = next.Skins.SingleOrDefault(s => s.Id == old.Id);
                    if (replacement == null) throw new InvalidDataException("Disable a skin instead of deleting its ID: " + old.Id);
                    if (replacement.ResourceId != old.ResourceId || !replacement.YoukaiIds.Order().SequenceEqual(old.YoukaiIds.Order()))
                        throw new InvalidDataException("A purchased skin's identity is immutable: " + old.Id);
                }
                current = next;
                loadedAt = modified;
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or ArgumentException)
            { logger.LogError("Skin catalog rejected: {Reason}", ex.Message); }
            return current;
        }
    }
    public static bool OnSale(SkinOffer offer, DateTimeOffset now) => offer.Visible
        && (!offer.StartsAt.HasValue || now >= offer.StartsAt) && (!offer.EndsAt.HasValue || now < offer.EndsAt);
    public static void Validate(SkinCatalogData data)
    {
        bool Id(string s) => s != null && Regex.IsMatch(s, "^[a-z0-9][a-z0-9_-]{0,63}$");
        bool Asset(string s) => s != null && Regex.IsMatch(s, @"^/eal/4\.0\.7/[0-9]+/skins/[a-z0-9_/-]+\.(json|png)$") && !s.Contains("..");
        if (data.SchemaVersion != 1 || data.Revision < 1 || data.Skins == null || data.Offers == null)
            throw new InvalidDataException("Unsupported skin catalog");
        if (data.Skins.Length > 5000 || data.Offers.Length > 5000) throw new InvalidDataException("Catalog too large");
        if (data.Skins.Any(s => s == null) || data.Offers.Any(s => s == null)) throw new InvalidDataException("Null catalog row");
        if (data.Skins.Select(s => s.Id).Distinct().Count() != data.Skins.Length || data.Offers.Select(s => s.Id).Distinct().Count() != data.Offers.Length)
            throw new InvalidDataException("Duplicate IDs");
        if (data.Skins.Select(s => s.ResourceId).Distinct().Count() != data.Skins.Length)
            throw new InvalidDataException("Each cosmetic must have its own resource ID");
        foreach (var skin in data.Skins)
            if (!Id(skin.Id) || string.IsNullOrWhiteSpace(skin.Name) || skin.Name.Length > 80 || skin.Description == null || skin.Description.Length > 500
                || skin.YoukaiIds == null || skin.YoukaiIds.Length == 0 || skin.YoukaiIds.Length > 100
                || skin.YoukaiIds.Any(x => x <= 0 || x > 99999999) || skin.YoukaiIds.Distinct().Count() != skin.YoukaiIds.Length
                || skin.ResourceId < 9900000 || skin.ResourceId > 9999999
                || !Asset(skin.Preview) || (skin.Portrait != "" && !Asset(skin.Portrait)) || !new[] { "common", "rare", "epic", "legendary", "halloween-exclusive" }.Contains(skin.Rarity))
                throw new InvalidDataException("Invalid skin: " + skin.Id);
        foreach (var offer in data.Offers)
            if (!Id(offer.Id) || !data.Skins.Any(s => s.Id == offer.SkinId) || offer.Price < 0 || offer.Price > 1000000000
                || (offer.StartsAt.HasValue && offer.EndsAt.HasValue && offer.StartsAt >= offer.EndsAt))
                throw new InvalidDataException("Invalid offer: " + offer.Id);
    }
}
