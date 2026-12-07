using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class ItemDropManager
    {
        private const int MaximumBoostUsesPerBattle = 3;
        private static readonly ConcurrentDictionary<(int Mask, bool Replaceable), GroundDropLot[]> GroundLots = new();

        public static int MapChipItem(long stageId, int bossFlag)
        {
            if (bossFlag != 0 || !DataManager.Logic.DataManager.IsWibWob)
                return 0;

            return (stageId / 1000) switch
            {
                1013 => 39006, // U Chip
                1016 => 39014, // Dream Chip
                _ => 0,
            };
        }

        public static void PrepareMapChip(int itemId, double roll, IReadOnlyList<EnemyYoukai> enemies,
            GroundItemDropBattle? groundBattle)
        {
            if (itemId == 0 || roll >= 0.05d || enemies.Count == 0)
                return;

            // A native enemy can announce a single item. Prefer an unused slot.
            var enemy = enemies.FirstOrDefault(candidate => candidate.DropItemID == 0) ?? enemies[0];
            groundBattle?.Enemies.Remove(enemy.EnemyID);
            enemy.DropItemID = itemId;
            enemy.DropItemCount = 1;
            enemy.DropItemType = 1;
        }

        public static JToken CreateGroundDropLot(EnemyYoukai enemy, IEnumerable<long> team,
            bool canBeReplacedByBoost = false)
        {
            // Announce the already rolled reward. The server snapshot remains
            // authoritative; these records only enable the native ground icon.
            if (enemy.DropItemType != 1 || enemy.DropItemID <= 0 || enemy.DropItemCount <= 0)
                return SerializeGroundDropLot([]);

            int mask = 0;
            int slot = 0;
            foreach (long id in team.Take(5))
            {
                if (MstSkillManager.GetSkillObj(id)?.SoultType == SoultType.ItemDropBooster)
                    mask |= 1 << slot;
                slot++;
            }
            GroundDropLot[] entries = GroundLots.GetOrAdd((mask, canBeReplacedByBoost), key =>
            {
                var rows = new List<GroundDropLot>();
                char[] pattern = ['0', '0', '0', '0', '0'];
                void Append(int index)
                {
                    if (index == pattern.Length)
                    {
                        // GameEnd may replace a food fallback when an S-Move
                        // recovers a missed material drop. Its final identity
                        // is not known by this protocol before the battle ends.
                        // Do not show a food icon that could become another item.
                        bool replacedOutcomeUnknown = key.Replaceable && pattern.Any(c => c != '0');
                        rows.Add(new GroundDropLot(new string(pattern), replacedOutcomeUnknown ? "0" : "1"));
                        return;
                    }
                    // A fixed material/coin remains won after item-drop S-Moves.
                    int maximum = (key.Mask & (1 << index)) == 0 ? 0 : 3;
                    for (int uses = 0; uses <= maximum; uses++)
                    {
                        pattern[index] = (char)('0' + uses);
                        Append(index + 1);
                    }
                    pattern[index] = '0';
                }
                Append(0);
                return rows.ToArray();
            });
            return SerializeGroundDropLot(entries.Select(row => (row.LotPattern, row.LotResult == "1")));
        }

        public static JToken SerializeGroundDropLot(IEnumerable<(string Pattern, bool Won)> rows)
        {
            var entries = rows.Select(row => new { lotPattern = row.Pattern, lotResult = row.Won ? "1" : "0" }).ToArray();
            // The supplied ARM64 APK calls PicoJSONAnalyze::set(string*) for
            // lotItemInfoList, then EnemyYoukaiData::convertLotInfo. Sending an
            // array here silently leaves its item lottery empty. Its separate
            // friendship-array adapter must not determine this field's format.
            return DataManager.Logic.DataManager.IsWibWob && DataManager.Logic.DataManager.LegacyWibWobItemDropArrays
                ? JArray.FromObject(entries)
                : new JValue(string.Join('*', entries.Select(row => row.lotPattern + "|" + row.lotResult)));
        }

        private sealed record GroundDropLot(
            [property: JsonProperty("lotPattern")] string LotPattern,
            [property: JsonProperty("lotResult")] string LotResult);

        public static double GetSoultimateDropRateMultiplier(
            IEnumerable<(long YoukaiId, int UseCount)> skillUses,
            TableParser<YwpUserYoukaiSkill> userYoukaiSkillTable)
        {
            double totalBonusPercent = 0d;
            int remainingUses = MaximumBoostUsesPerBattle;

            foreach (var (youkaiId, requestedUseCount) in skillUses)
            {
                if (remainingUses <= 0)
                    break;

                if (requestedUseCount <= 0)
                    continue;

                int percentPerUse = GetBonusPercentPerUse(youkaiId, userYoukaiSkillTable);
                if (percentPerUse == 0)
                    continue;

                int useCount = Math.Clamp(
                    requestedUseCount,
                    0,
                    remainingUses);
                totalBonusPercent += (double)percentPerUse * useCount;
                remainingUses -= useCount;
            }

            return 1d + (totalBonusPercent / 100d);
        }

        public static int GetBonusPercentPerUse(long youkaiId,
            TableParser<YwpUserYoukaiSkill> userYoukaiSkillTable)
        {
            if (MstSkillManager.GetSkillObj(youkaiId)?.SoultType != SoultType.ItemDropBooster)
                return 0;
            var owned = userYoukaiSkillTable.Items.FirstOrDefault(x => x.YoukaiId == youkaiId);
            if (owned == null)
                return 0;
            var level = MstSkillManager.GetSkillLevelObj(youkaiId, Math.Clamp(owned.Level, 1, 7));
            // Preserve the existing percentage interpretation of the skill master.
            var match = Regex.Match(level?.DisplayName ?? string.Empty, @"\d+");
            return match.Success && int.TryParse(match.Value, out int percent) ? percent : 0;
        }

        public static bool TryWinBoostedMissedRoll(
            double baseRatePercent,
            double dropRateMultiplier)
        {
            double baseRate = Math.Clamp(baseRatePercent, 0d, 100d);
            if (baseRate <= 0d || baseRate >= 100d || dropRateMultiplier <= 1d)
                return false;

            double boostedRate = Math.Min(baseRate * dropRateMultiplier, 100d);
            if (boostedRate <= baseRate)
                return false;

            // GameStart already performed the base roll. This conditional
            // second roll supplies only the missing probability, so a 5% base
            // rate boosted by 40% becomes exactly 7%, rather than 11.65%.
            double conditionalRate =
                ((boostedRate - baseRate) / (100d - baseRate)) * 100d;
            return Random.Shared.NextDouble() * 100d < conditionalRate;
        }
    }
}
