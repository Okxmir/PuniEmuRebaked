using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace Puniemu.Src.UserDataManager.DataClasses;

// Read-only shape for ranking queries. Never insert/update this as a player save.
[Table("account")]
public class RankingAccountProjection : BaseModel
{
    public const string Columns = "gdkey,character_id,user_id,profile:ywp_user_tables->ywp_user_data,season:ywp_user_tables->ywp_user_score_attack_season,self_rank:ywp_user_tables->ywp_user_self_rank";
    [Column("gdkey")] public string? Gdkey { get; set; }
    [Column("character_id")] public string? CharacterId { get; set; }
    [Column("user_id")] public string? UserId { get; set; }
    [Column("profile")] public object? Profile { get; set; }
    [Column("season")] public object? Season { get; set; }
    [Column("self_rank")] public object? SelfRank { get; set; }

    public Account ToRankingAccount() => new()
    {
        Gdkey = Gdkey, CharacterId = CharacterId, UserId = UserId, Udkey = string.Empty,
        YwpUserTables = new()
        {
            ["ywp_user_data"] = Profile,
            ["ywp_user_score_attack_season"] = Season,
            ["ywp_user_self_rank"] = SelfRank
        }
    };
}
