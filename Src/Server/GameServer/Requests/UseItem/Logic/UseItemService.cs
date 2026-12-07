using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Logic.Scramble;
using Puniemu.Src.Server.GameServer.Requests.UseItem.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Requests.UseItem.Logic
{
    public class UseItemService
    {
        public TableParser<YwpUserItem> UserItem;

        public TableParser<YwpUserYoukai> UserYoukai;

        public TableParser<YwpUserYoukaiSkill> UserYoukaiSkill;

        public TableParser<YwpUserYoukaiBonusEffect> UserBonusEffect;
        private YwpMstItem _itemInfo;

        private int _itemId;

        private long _youkaiId;
        public UseItemService(int itemId, long youkaiId, TableParser<YwpUserItem> userItem, TableParser<YwpUserYoukai> userYoukai, 
            TableParser<YwpUserYoukaiSkill> userYoukaiSkill, TableParser<YwpMstItem> ywpMstItem, TableParser<YwpUserYoukaiBonusEffect> userBonusEffect)
        {
            _youkaiId = youkaiId;
            _itemId = itemId;
            UserItem = userItem;
            UserYoukai = userYoukai;
            UserYoukaiSkill = userYoukaiSkill;
            _itemInfo = ywpMstItem.Items.Where(x => x.ItemID == itemId).First();
            UserBonusEffect = userBonusEffect;
        }

        private int OwnedCount => UserItem.Items.FirstOrDefault(x => x.ItemId == _itemId)?.Count ?? 0;

        private void SpendItem(int count = 1)
        {
            var itemInfo = UserItem.Items.Where(x => x.ItemId == _itemId).FirstOrDefault();
            if(itemInfo == null || count < 1 || itemInfo.Count < count)
            {
                throw new KeyNotFoundException("Not enough of item");
            }
            itemInfo!.Count -= count;
        }

        public async Task<UserYoukaiResultListRes> UseExporb(string gdkey, int count = 1)
        {
            var mstYokai = new TableParser<YwpMstYoukai>(DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson("ywp_mst_youkai"));

            var yokaiToGive = UserYoukai.Items.Where(x => x.YoukaiId == _youkaiId).First();
            YwpMstYoukai mstYokaiEntry = mstYokai.Items.Where(x => x.YoukaiId == _youkaiId).First();
            if (yokaiToGive.IsLockedLevel != 0 || yokaiToGive.Level >= mstYokaiEntry.MaxLevel)
                throw new InvalidOperationException("This Yo-kai has reached its level limit.");
            var levels = new TableParser<YwpMstYoukaiLevel>(DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson("ywp_mst_youkai_level"));
            var locks = new TableParser<YwpMstYoukaiLevelOpen>(DataManager.Logic.DataManager.GameDataManager.GetTableStringFromJson("ywp_mst_youkai_level_open"));
            int cap = locks.Items.Where(x => x.RarityType == mstYokaiEntry.YoukaiRarity && x.Level > yokaiToGive.Level)
                .Select(x => x.Level).Append(mstYokaiEntry.MaxLevel).Min();
            var capBand = levels.Items.FirstOrDefault(x => x.LevelTtype == mstYokaiEntry.LevelType && x.Level == cap);
            // Wib Wob's level table ends at 49: level 50 starts just after
            // the final band's MaxExp, without its own table row.
            long capExp = capBand != null ? capBand.BaseExp
                : cap == mstYokaiEntry.MaxLevel
                    ? (long)levels.Items.First(x => x.LevelTtype == mstYokaiEntry.LevelType && x.Level == cap - 1).MaxExp + 1
                    : throw new InvalidOperationException("Missing level limit data.");
            int currentBase = levels.Items.First(x => x.LevelTtype == mstYokaiEntry.LevelType && x.Level == yokaiToGive.Level).BaseExp;
            int expToAdd = ItemQuantityPolicy.ExperienceGain(count, OwnedCount, _itemInfo.ItemParam,
                capExp - Math.Max(yokaiToGive.Exp, currentBase));
            var result = new UserYoukaiResultListRes(yokaiToGive, mstYokaiEntry);
            await MoneyExpManager.GiveYoukaiExp(result, yokaiToGive, _youkaiId, expToAdd, mstYokaiEntry, gdkey);
            SpendItem(count);

            return result;
        }

        public UseItemSkillResult UseSoultBooster(int count = 1)
        {
            var skillItem = UserYoukaiSkill.Items.First(x => x.YoukaiId == _youkaiId);
            var currentLevel = skillItem.Level;
            if (currentLevel >= 7)
            {
                throw new InvalidOperationException("S-Move is at max level.");
            }
            var soulGain = _itemId == ScrambleChristmasItems.HolySoulSecret
                ? YoukaiManager.GuaranteedSoulLevelGain(currentLevel, skillItem.Points, count, OwnedCount)
                : ItemQuantityPolicy.ExperienceGain(count, OwnedCount, _itemInfo.ItemParam,
                    YoukaiManager.MaxSoulPoints - (long)skillItem.Points);

            var skillUpdateRes = YoukaiManager.AddExpToSkill(UserYoukaiSkill, _youkaiId, soulGain);

            skillItem.Points = skillUpdateRes.After.Exp;
            skillItem.Level = skillUpdateRes.After.Level;
            skillItem.PercentageDenominator = skillUpdateRes.After.ExpBar.Denominator;
            skillItem.PercentageNumerator = skillUpdateRes.After.ExpBar.Numerator;
            skillItem.Percentage = skillUpdateRes.After.ExpBar.Percentage;

            UseItemSkillResult res = new();
            res.IsMaxLevel = skillUpdateRes.isMaxLevel || skillUpdateRes.After.Level >= 7;
            res.Before = skillUpdateRes.Before;
            res.After = skillUpdateRes.After;
            res.YoukaiID = _youkaiId;
            SpendItem(count);
            return res;
        }

        public void UseBonusEffectBooster(int count = 1)
        {
            GlobalGlobuleCombat.Reconcile(UserYoukai, UserBonusEffect);
            var bonusItem = UserBonusEffect.Items.FirstOrDefault(x => x.YoukaiID  == _youkaiId);
            if(bonusItem == null)
            {
                throw new InvalidOperationException("Yo-kai does not have bonus effect.");
            }
            int globuleMax = GlobalGlobuleCombat.MaxLevel(_youkaiId);
            int maximum = globuleMax == 0 ? 5 : globuleMax;
            if(bonusItem.BonusEffectLevel >= maximum)
            {
                throw new InvalidOperationException("Yo-kai is at max bonus effect level.");
            }
            ItemQuantityPolicy.ExperienceGain(count, OwnedCount, 1, maximum - bonusItem.BonusEffectLevel);
            SpendItem(count);
            bonusItem.BonusEffectLevel += count;
        }

    }
}
