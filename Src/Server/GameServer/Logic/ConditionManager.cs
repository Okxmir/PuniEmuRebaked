using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.BuyHitodama.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.InitGacha.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Buffers;
using System.IO;
using System.Numerics;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Transactions;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public class ConditionManager
    {
        private static TableParser<YwpMstYoukai> GetMasterYoukaiTable()
        {
            return new TableParser<YwpMstYoukai>(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai"]
            );
        }

        private static bool IsOnlyYoukaiKind(GameEndRequest deserialized, long kind)
        {
            if (deserialized.UserYoukaiResultList == null ||
                deserialized.UserYoukaiResultList.Count == 0)
            {
                return false;
            }

            var masterYoukai = GetMasterYoukaiTable();
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var youkai = masterYoukai.Items.FirstOrDefault(x => x.YoukaiId == result.YoukaiId);
                if (youkai == null || youkai.YoukaiKind != kind)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasMinimumDamageWithKind(GameEndRequest deserialized, long damage, long kind)
        {
            if (deserialized.UserYoukaiResultList == null)
            {
                return false;
            }

            var masterYoukai = GetMasterYoukaiTable();
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var youkai = masterYoukai.Items.FirstOrDefault(x => x.YoukaiId == result.YoukaiId);
                bool hasEnoughDamage =
                    deserialized.StageId == 1015022 && damage == 2500 && kind == 7
                        ? result.DamageMax > damage
                        : result.DamageMax >= damage;

                if (youkai?.YoukaiKind == kind && hasEnoughDamage)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasMinimumRemainingHp(GameEndRequest deserialized, long minimumPercent, bool strictlyGreater = false)
        {
            long recoveredHp = deserialized.UserYoukaiResultList?.Sum(x => (long)x.RecoveryActual) ?? 0;
            long estimatedMaximumHp =
                (long)deserialized.ResultYoukaiHP +
                deserialized.RecivedDamageTotal -
                recoveredHp;

            if (estimatedMaximumHp <= 0 || deserialized.ResultYoukaiHP < 0)
            {
                return false;
            }

            return strictlyGreater
                ? (long)deserialized.ResultYoukaiHP * 100 > estimatedMaximumHp * minimumPercent
                : (long)deserialized.ResultYoukaiHP * 100 >= estimatedMaximumHp * minimumPercent;
        }

        private static bool HasLessThanRemainingHp(GameEndRequest deserialized, long maximumPercent)
        {
            long recoveredHp = deserialized.UserYoukaiResultList?.Sum(x => (long)x.RecoveryActual) ?? 0;
            long estimatedMaximumHp = (long)deserialized.ResultYoukaiHP +
                                      deserialized.RecivedDamageTotal - recoveredHp;
            return estimatedMaximumHp > 0 && deserialized.ResultYoukaiHP >= 0 &&
                   (long)deserialized.ResultYoukaiHP * 100 < estimatedMaximumHp * maximumPercent;
        }

        private static bool IsOnlyMaxYoukaiRank(GameEndRequest deserialized, long maximumRank)
        {
            if (deserialized.UserYoukaiResultList == null ||
                deserialized.UserYoukaiResultList.Count == 0)
            {
                return false;
            }

            var masterYoukai = GetMasterYoukaiTable();
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var youkai = masterYoukai.Items.FirstOrDefault(x => x.YoukaiId == result.YoukaiId);
                int rank = (int)(youkai?.YoukaiRarity ?? RarityType.RarityNone);
                if (rank < (int)RarityType.RarityE || rank > maximumRank)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasOneYoukaiOfEveryRankFromEToA(GameEndRequest deserialized)
        {
            // This custom unlock requires the five team slots to be exactly
            // one E, one D, one C, one B and one A. Merely using five Yo-kai
            // whose rank is A or lower is not enough.
            if (deserialized.UserYoukaiResultList == null ||
                deserialized.UserYoukaiResultList.Count != 5)
            {
                return false;
            }

            var masterYoukai = GetMasterYoukaiTable();
            var teamRanks = new HashSet<int>();
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var youkai = masterYoukai.Items.FirstOrDefault(
                    x => x.YoukaiId == result.YoukaiId);
                if (youkai == null)
                {
                    return false;
                }

                int rank = (int)youkai.YoukaiRarity;
                if (rank < (int)RarityType.RarityE ||
                    rank > (int)RarityType.RarityA ||
                    !teamRanks.Add(rank))
                {
                    return false;
                }
            }

            return teamRanks.SetEquals(new[]
            {
                (int)RarityType.RarityE,
                (int)RarityType.RarityD,
                (int)RarityType.RarityC,
                (int)RarityType.RarityB,
                (int)RarityType.RarityA,
            });
        }

        /// <summary>
        /// Dianyan S requires exactly five Wicked/Perfide Yo-kai whose ranks
        /// are S, S, A, A and D. Order and duplicate Yo-kai identities do not
        /// matter; the complete rank multiset and tribe do.
        /// </summary>
        public static bool MeetsDianyanTeamCondition(GameEndRequest deserialized)
        {
            if (deserialized.UserYoukaiResultList == null ||
                deserialized.UserYoukaiResultList.Count != 5)
            {
                return false;
            }

            const int wickedYoukaiKind = 10;
            var expectedRanks = new[]
            {
                (int)RarityType.RarityS,
                (int)RarityType.RarityS,
                (int)RarityType.RarityA,
                (int)RarityType.RarityA,
                (int)RarityType.RarityD,
            };

            var masterYoukai = GetMasterYoukaiTable();
            var actualRanks = new List<int>(5);
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var youkai = masterYoukai.Items.FirstOrDefault(
                    x => x.YoukaiId == result.YoukaiId);
                if (youkai == null || youkai.YoukaiKind != wickedYoukaiKind)
                {
                    return false;
                }

                actualRanks.Add((int)youkai.YoukaiRarity);
            }

            actualRanks.Sort();
            Array.Sort(expectedRanks);
            return actualRanks.SequenceEqual(expectedRanks);
        }

        private static bool HasMinimumStunnerSoultimateUses(
            GameEndRequest deserialized,
            long minimumUses)
        {
            if (minimumUses <= 0)
            {
                return true;
            }

            if (deserialized.UserYoukaiResultList == null)
            {
                return false;
            }

            long stunnerUseTotal = 0;
            foreach (var result in deserialized.UserYoukaiResultList)
            {
                var skill = MstSkillManager.GetSkillObj(result.YoukaiId);
                if (skill?.SoultType == SoultType.Stunner)
                {
                    stunnerUseTotal += Math.Max(0, result.SkillUseNum);
                }
            }

            return stunnerUseTotal >= minimumUses;
        }

        private static bool IsFinishWithSoult(List<EnemyYoukaiResultList> enemies, long youkaiId = -1)
        {
            //Find enemy that died last
            int biggest = 0;
            for (int i = 0; i < enemies.Count; i++)
            {
                var item = enemies[i];
                if (item.DeadEndOrder > biggest) biggest = item.DeadEndOrder;
            }
            //Check if ended with soult and if it was specific to teh youkai
            var lastItem = enemies.FirstOrDefault(x => x.DeadEndOrder == biggest);
            // No ordinary enemy result means no evidence of a Soultimate finish.
            if (lastItem == null) return false;
            if(youkaiId == -1 && lastItem.DeadEndType != 0)
            {
                return true;
            }
            else if(lastItem.DeadEndType == youkaiId)
            {
                return true;
            }
            else return false;
        }
        public static bool ComputeStageCondition(ConditionType type, GameEndRequest deserialized, YwpUserStage stageItem, long param1, long param2, long param3, int continueCount = 0)
        {
            if (type == ConditionType.MinScore && deserialized.Score >= param1)
            {
                return true;
            }
            else if (type == ConditionType.UsedYoukai)
            {
                foreach (UserYoukaiResultListReq item in deserialized.UserYoukaiResultList!)
                {
                    if (item.YoukaiId == param1)
                    {
                        return true;
                    }
                }
            }
            else if (type == ConditionType.MaxClearTime && deserialized.ClearTimeSec <= param1)
            {
                return true;
            }
            else if (type == ConditionType.MaxPuniErase && deserialized.EraseNumTotal <= param1)
            {
                return true;
            }
            else if (type == ConditionType.FinishWithSpecificYoukaiSoult) 
            {
                return IsFinishWithSoult(deserialized.EnemyYoukaiResultList, youkaiId: param1);
            }
            else if (type == ConditionType.FinishWithSoult) 
            {
                // Youkai ID specified as -1 to say that the soult check is generic and not specific
                return IsFinishWithSoult(deserialized.EnemyYoukaiResultList, youkaiId: -1);
            }
            else if (type == ConditionType.ClearStageNTimes)
            {
                var timestoClear = param1;
                // Conditions are evaluated before GameEndHandler records the
                // current victory, so include this clear in the comparison.
                if(stageItem.NumClear + 1 >= timestoClear)
                {
                    return true;
                }
            }
            else if (type == ConditionType.MinLinkSize && deserialized.LinkSizeMax >= param1)
            {
                return true;
            }
            else if (type == ConditionType.MinSize && deserialized.EraseSizeMax >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MinCombo && deserialized.ComboMax >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MinBonusBalls && deserialized.BonusBlockNum >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MinFeverCount && deserialized.FeverTimeNum >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MaxMilisecondClearTime && deserialized.ClearTimeSec * 1000 >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MinSuccess && false) //idk
            {
                return true;
            }
            else if (type == ConditionType.CompleteStage) 
            {
                // Keep the native condition type, with a server-verified paid
                // continue counter for Zombie Night's only hidden route.
                if (deserialized.StageId / 1000 == TerrorEventData.ZombieNightMapId &&
                    param1 == 1 && param2 == 1)
                    return continueCount == 1;
                return true;
            }
            else if (type == ConditionType.ClearKindOnly)
            {
                return IsOnlyYoukaiKind(deserialized, param1);
            }
            else if (type == ConditionType.ClearWithoutContinue)
            {
                bool requiresLowHp = deserialized.StageId == 3009010 && param1 == 30 && param2 == 1;
                return continueCount == 0 &&
                       (!requiresLowHp || HasLessThanRemainingHp(deserialized, param1));
            }
            else if (type == ConditionType.ClearWithoutHPRefill)
            {
                // recoveryActual is the HP effectively restored by each of the
                // five equipped Yo-kai during this battle.
                return deserialized.UserYoukaiResultList != null
                    && deserialized.UserYoukaiResultList.Count > 0
                    && deserialized.UserYoukaiResultList.All(
                        youkai => youkai.RecoveryActual == 0);
            }
            else if (type == ConditionType.MinSMove) 
            {
                int totalSMove = 0;
                foreach(var kai in deserialized.UserYoukaiResultList ?? new List<UserYoukaiResultListReq>())
                {
                    totalSMove += kai.SkillUseNum;
                }

                return totalSMove >= param1;
            }
            else if (type == ConditionType.MinPuniErase && deserialized.EraseNumTotal >= param1) 
            {
                return true;
            }
            else if (type == ConditionType.MinHpRate)
            {
                return HasMinimumRemainingHp(deserialized, param1,
                    deserialized.StageId == 3004010 && param2 == 1);
            }
            else if (type == ConditionType.MaxEnnemyAttackCount && deserialized.ResultRecivedAttackNum <= param1) //idk
            {
                return true;
            }
            else if (type == ConditionType.MinDamageScoreWithKind)
            {
                return HasMinimumDamageWithKind(deserialized, param1, param2);
            }
            else if (type == ConditionType.ClearRankOnly)
            {
                var team = deserialized.UserYoukaiResultList;
                if (team == null || team.Count != 5) return false;
                var master = GetMasterYoukaiTable();
                return team.All(result => master.Items.Any(y => y.YoukaiId == result.YoukaiId &&
                    (int)y.YoukaiRarity == param1));
            }
            else if (type == ConditionType.ClearMaxRank)
            {
                // Param2=1 is the custom Blossom Heights ladder condition:
                // exactly one Yo-kai of every rank E, D, C, B and A, plus
                // Param3 uses of a Stunner-type Soultimate in the same fight.
                if (param2 == 1)
                {
                    return HasOneYoukaiOfEveryRankFromEToA(deserialized) &&
                           HasMinimumStunnerSoultimateUses(deserialized, param3);
                }

                // Param2=2 is only a client-visible marker for the persistent
                // Dianyan S challenge. GameEndHandler validates the full team,
                // paid continues and the qualified clear atomically.
                if (param2 == 2)
                {
                    return false;
                }

                return IsOnlyMaxYoukaiRank(deserialized, param1);
            }
            else if (type == ConditionType.MinSpecificYoukaiErase && false) //idk
            {
                return true;
            }
            else if (type == ConditionType.MinSpecificYoukaiLink && false) //idk
            {
             
            }
            else if (type == ConditionType.UseSpecificYoukaiSoult) 
            {
                foreach(var kai in deserialized.UserYoukaiResultList)
                {
                    if (kai.YoukaiId == param1 && kai.SkillUseNum > 0) return true;
                }
                return false;
            }
            else if (type == ConditionType.MinSpecificYoukaiSize && false) //idk
            {
                return true;
            }
            else if (type == ConditionType.ClearWithOnlyFemalePuni && false) //idk
            {
                return true;
            }
            return false;
        }
    }
}
