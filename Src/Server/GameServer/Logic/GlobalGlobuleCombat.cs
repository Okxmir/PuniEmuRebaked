using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Catalog = Puniemu.Src.Server.GameServer.Logic.GlobalGlobuleCatalog;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class GlobalGlobuleCombat
{
    public static IReadOnlyList<(int Id, int Maximum, string Description)> Passives { get; } =
    [
        (Catalog.Punikoma, 2, "Raises Mega Puninyan's attack when they are on the same team."),
        (Catalog.Punijiro, 2, "Raises Mega Puninyan's HP when they are on the same team."),
        (Catalog.Puninyan, 2, "Stuns all enemies at battle start when Mega Puninyan is on the same team."),
        (Catalog.Punifuyu, 2, "Charges Mega Puninyan's Soultimate at battle start when they are on the same team."),
        (Catalog.MegaPuninyan, 5, "Raises the other Globules' stats and boosts the final score per Globule."),
    ];

    public static int MaxLevel(long id) => Passives.FirstOrDefault(passive => passive.Id == id).Maximum;

    public static bool Reconcile(TableParser<YwpUserYoukai> owned, TableParser<YwpUserYoukaiBonusEffect> bonuses)
    {
        if (!GlobalGlobuleEvent.Enabled) return false;
        bool changed = false;
        foreach (var passive in Passives)
        {
            if (!owned.Items.Any(member => member.YoukaiId == passive.Id)) continue;
            var rows = bonuses.Items.Where(bonus => bonus.YoukaiID == passive.Id).ToArray();
            if (rows.Length == 0)
            {
                bonuses.Items.Add(new() { YoukaiID = passive.Id, BonusEffectLevel = 1 });
                changed = true;
                continue;
            }
            // Old gifts/imported saves can contain level zero or duplicate rows.
            // Native opening skills read the first row and skip a level of zero;
            // keep the highest earned level, then send one valid row to every client.
            int level = Math.Clamp(rows.Max(row => row.BonusEffectLevel), 1, passive.Maximum);
            var survivor = rows[0];
            if (survivor.BonusEffectLevel != level)
            {
                survivor.BonusEffectLevel = level;
                changed = true;
            }
            foreach (var duplicate in rows.Skip(1))
            {
                survivor.BonusEff2ActivatedFlg = Math.Max(survivor.BonusEff2ActivatedFlg, duplicate.BonusEff2ActivatedFlg);
                survivor.BonusEff3ActivatedFlg = Math.Max(survivor.BonusEff3ActivatedFlg, duplicate.BonusEff3ActivatedFlg);
                bonuses.Items.Remove(duplicate);
                changed = true;
            }
        }
        return changed;
    }

    public static async Task<TableParser<YwpUserYoukaiBonusEffect>> ReconcileAsync(string gdkey)
    {
        var bonuses = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager
            .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai_bonus_effect"));
        if (GlobalGlobuleEvent.Enabled)
        {
            var owned = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager
                .GetYwpUserAsync<string>(gdkey, "ywp_user_youkai"));
            if (Reconcile(owned, bonuses))
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(gdkey,
                    "ywp_user_youkai_bonus_effect", bonuses.ToString());
        }
        return bonuses;
    }

    public static int Level(TableParser<YwpUserYoukaiBonusEffect> bonuses, int id) =>
        Math.Clamp(bonuses.Items.Where(bonus => bonus.YoukaiID == id)
            .Select(bonus => bonus.BonusEffectLevel).DefaultIfEmpty(1).Max(), 1, MaxLevel(id));

    public static string Description(int id, int level) => id switch
    {
        Catalog.Punikoma => $"Mega Puninyan Attack +{SupportPercent(level)}%",
        Catalog.Punijiro => $"Mega Puninyan HP +{SupportPercent(level)}%",
        Catalog.Puninyan => $"Stun all enemies for {(level == 1 ? 2 : 5)} seconds at battle start with Mega Puninyan.",
        Catalog.Punifuyu => $"Mega Puninyan's starting Soultimate charge +{(level == 1 ? 2 : 6)}.",
        _ => $"Other Globules' stats +{StatPercent(level)}%. Score +{level}% per Globule.",
    };

    public static void ApplyStats(IReadOnlyList<UserYoukaiItem> team, TableParser<YwpUserYoukaiBonusEffect> bonuses)
    {
        var deka = team.FirstOrDefault(member => member.YoukaiId == Catalog.MegaPuninyan);
        if (deka == null) return;
        if (team.Any(member => member.YoukaiId == Catalog.Punikoma))
            deka.AttackPower = Increase(deka.AttackPower, SupportPercent(Level(bonuses, Catalog.Punikoma)));
        if (team.Any(member => member.YoukaiId == Catalog.Punijiro))
            deka.Hp = Increase(deka.Hp, SupportPercent(Level(bonuses, Catalog.Punijiro)));
        int percent = StatPercent(Level(bonuses, Catalog.MegaPuninyan));
        foreach (var member in team.Where(member => member.YoukaiId != Catalog.MegaPuninyan && Catalog.IsGlobule(member.YoukaiId)))
        {
            member.Hp = Increase(member.Hp, percent);
            member.AttackPower = Increase(member.AttackPower, percent);
        }
    }

    public static int ApplyScore(int score, IReadOnlyCollection<long> team, TableParser<YwpUserYoukaiBonusEffect> bonuses)
        => (int)Math.Min(int.MaxValue, ApplyScore((long)score, team, bonuses));

    public static long ApplyScore(long score, IReadOnlyCollection<long> team, TableParser<YwpUserYoukaiBonusEffect> bonuses)
    {
        if (!team.Contains(Catalog.MegaPuninyan) || score <= 0) return score;
        int percent = team.Distinct().Count(Catalog.IsGlobule) * Level(bonuses, Catalog.MegaPuninyan);
        return (long)Math.Min(long.MaxValue, decimal.Floor((decimal)score * (100 + percent) / 100));
    }

    private static int SupportPercent(int level) => level == 1 ? 20 : 50;
    private static int StatPercent(int level) => 5 + 5 * level;
    private static int Increase(int value, int percent) => (int)Math.Min(int.MaxValue, (long)value * (100 + percent) / 100);
}
