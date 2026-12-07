using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.PlayerProfiles;

public sealed record ProfileMember(long Id, string Name, int Rank, int Tribe, int Level, int SoultimateLevel, long ResourceId);
public sealed record PlayerProfileSnapshot(string UserId, string Name, string Title, string Nickname, string FriendCode,
    int IconId, string Icon, int PlateId, string Plate, int EffectId, string Effect, string NicknameFrame,
    long WatchId, IReadOnlyList<ProfileMember?> Team, int TitleId = 0)
{
    public string DisplayName => string.Join(" ", new[] { Title, Name }.Where(s => !string.IsNullOrEmpty(s)));
    public string TeamHeading => Name + " Team";
}

public sealed class ProfileCatalogue(Func<string, string> table, IReadOnlyDictionary<string, string>? english = null)
{
    private readonly object gate = new();
    private readonly Dictionary<string, (string Source, Dictionary<long, string[]> Rows)> index = new();
    public string[]? Find(string name, long id)
    {
        var source = table("ywp_mst_" + name);
        lock (gate)
        {
            if (!index.TryGetValue(name, out var cached) || !ReferenceEquals(source, cached.Source))
            {
                var rows = new Dictionary<long, string[]>();
                foreach (var row in source.Split('*').Select(s => s.Split('|')))
                    if (row.Length > 1 && long.TryParse(row[0], out var key)) rows.TryAdd(key, row);
                index[name] = cached = (source, rows);
            }
            return cached.Rows.GetValueOrDefault(id);
        }
    }
    public string Text(string name, long id)
    {
        var row = Find(name, id); var value = row?.ElementAtOrDefault(1) ?? "";
        return english?.GetValueOrDefault(name + ":" + id + ":" + value) ?? value;
    }
    public string Image(string name, long id, int column = 2) => Find(name, id)?.ElementAtOrDefault(column) ?? "";
}

public static class PlayerProfileProjection
{
    // Public user ID only. Never interpret a secret GDKey, device ID, or friend
    // code as an alternative lookup key for this endpoint.
    public static bool ValidUserId(string? id) => id is { Length: > 0 and <= 128 }
        && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    public static PlayerProfileSnapshot? Build(string target, IReadOnlyDictionary<string, object?> tables,
        ProfileCatalogue catalogue, IReadOnlyDictionary<long, long>? skins = null)
    {
        if (!ValidUserId(target) || !tables.TryGetValue("ywp_user_data", out var raw) || raw == null) return null;
        // Clone the public-data source before projection; never change a cache
        // entry or return its other fields in a response.
        var token = raw is JToken t ? t.DeepClone() : JToken.FromObject(raw);
        if (token.Type == JTokenType.String) token = JToken.Parse(token.Value<string>()!);
        var user = token.ToObject<YwpUserData>();
        if (user == null || user.UserID != target) return null;
        string Rows(string key) => tables.TryGetValue(key, out var value) ? value?.ToString() ?? "" : "";
        var decks = new TableParser<YwpUserYoukaiDeck>(Rows("ywp_user_youkai_deck")).Items;
        var owned = new TableParser<YwpUserYoukai>(Rows("ywp_user_youkai")).Items.GroupBy(y => y.YoukaiId).ToDictionary(g => g.Key, g => g.First());
        var moves = new TableParser<YwpUserYoukaiSkill>(Rows("ywp_user_youkai_skill")).Items.GroupBy(y => y.YoukaiId).ToDictionary(g => g.Key, g => g.First());
        // DeckPresets stores the active preset first. Restore native on-screen
        // order: far left, middle left, middle, middle right, far right. Do not
        // read a score-attack season/team snapshot anywhere in this projection.
        var deck = decks.FirstOrDefault(d => d.Unk2 != 0) ?? decks.FirstOrDefault();
        long[] ids = deck == null ? [0, 0, 0, 0, 0] : [deck.FarLeftYoukaiId, deck.MiddleLeftYoukaiId,
            deck.MiddleYoukaiId, deck.MiddleRightYoukaiId, deck.FarRightYoukaiId];
        var team = ids.Select(id =>
        {
            if (id <= 0 || !owned.TryGetValue(id, out var unit)) return null;
            var master = catalogue.Find("youkai", id);
            int Number(int col) => int.TryParse(master?.ElementAtOrDefault(col), out var value) ? value : 0;
            return new ProfileMember(id, master?.ElementAtOrDefault(1) ?? "Yo-kai", Number(3), Number(4),
                unit.Level, moves.GetValueOrDefault(id)?.Level ?? 1, skins?.GetValueOrDefault(id) is > 0 ? skins[id] : id);
        }).ToArray();
        var codename = user.CodeNameID == 0 ? 1 : user.CodeNameID;
        return new(target, user.PlayerName ?? "", catalogue.Text("player_title", user.CharacterTitleID),
            catalogue.Text("player_codename", codename), user.CharacterID ?? "", user.IconID,
            catalogue.Image("player_icon", user.IconID == 0 ? 1 : user.IconID), user.PlateID,
            catalogue.Image("player_plate", user.PlateID), user.EffectID,
            catalogue.Image("player_effect", user.EffectID), catalogue.Image("player_codename", codename),
            deck?.WatchId ?? user.EquipWatchID, team, user.CharacterTitleID);
    }
}
