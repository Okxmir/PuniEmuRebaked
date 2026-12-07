using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.TableParser.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class DameDedtimePassive
{
    // Upgrade existing inventories when the newly declared passive is first
    // downloaded. Repeated logins must preserve Skill Secret Book progress.
    public static bool Reconcile(TableParser<YwpUserYoukai> owned,
        TableParser<YwpUserYoukaiBonusEffect> bonuses)
    {
        bool changed = bonuses.Items.RemoveAll(x => x.YoukaiID == 2299100) > 0;
        if (!owned.Items.Any(x => x.YoukaiId == 2299110)) return changed;
        var passive = bonuses.Items.FirstOrDefault(x => x.YoukaiID == 2299110);
        if (passive == null)
        {
            bonuses.Items.Add(new YwpUserYoukaiBonusEffect
            {
                YoukaiID = 2299110,
                BonusEffectLevel = 1
            });
            return true;
        }
        if (passive.BonusEffectLevel < 1)
        {
            passive.BonusEffectLevel = 1;
            return true;
        }
        return changed;
    }
}
