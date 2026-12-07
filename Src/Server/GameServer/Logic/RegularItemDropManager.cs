using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Handles the ordinary food reward that a regular enemy can leave behind.
    /// Stage-specific fusion materials and event rewards are rolled separately
    /// and always have priority over this fallback pool.
    /// </summary>
    public static class RegularItemDropManager
    {
        public const double BaseFoodDropRatePercent = 10d;

        // The second numeric field after the food category in ywp_mst_item is
        // its quality (1 to 4). Common food must remain much more frequent than
        // the strongest friendship food.
        private static readonly IReadOnlyDictionary<int, double> QualityWeights =
            new Dictionary<int, double>
            {
                [1] = 55d,
                [2] = 30d,
                [3] = 12d,
                [4] = 3d,
            };

        public static bool IsFoodItem(
            TableParser<YwpMstItem> itemMaster,
            int itemId)
        {
            return itemMaster.Items.Any(item =>
                item.ItemID == itemId && item.ItemType == ItemType.Food);
        }

        internal static IReadOnlyDictionary<int, double> GetFoodProbabilities(
            TableParser<YwpMstItem> itemMaster)
        {
            var groups = itemMaster.Items
                .Where(item => item.ItemType == ItemType.Food && QualityWeights.ContainsKey(item.Unk0))
                .GroupBy(item => item.Unk0).ToArray();
            double total = groups.Sum(group => QualityWeights[group.Key]);
            return groups.SelectMany(group => group.Select(item =>
                (item.ItemID, Probability: QualityWeights[group.Key] / total / group.Count())))
                .ToDictionary(item => item.ItemID, item => item.Probability);
        }

        public static bool TryRollBaseFoodDrop(
            TableParser<YwpMstItem> itemMaster,
            out int itemId)
        {
            itemId = 0;
            if (Random.Shared.NextDouble() * 100d >= BaseFoodDropRatePercent)
                return false;

            return TrySelectFood(itemMaster, out itemId);
        }

        public static bool TryRollBoostedMissedFoodDrop(
            TableParser<YwpMstItem> itemMaster,
            double dropRateMultiplier,
            out int itemId)
        {
            itemId = 0;
            if (!ItemDropManager.TryWinBoostedMissedRoll(
                    BaseFoodDropRatePercent,
                    dropRateMultiplier))
            {
                return false;
            }

            return TrySelectFood(itemMaster, out itemId);
        }

        private static bool TrySelectFood(
            TableParser<YwpMstItem> itemMaster,
            out int itemId)
        {
            itemId = 0;
            var foodsByQuality = itemMaster.Items
                .Where(item =>
                    item.ItemType == ItemType.Food &&
                    QualityWeights.ContainsKey(item.Unk0))
                .GroupBy(item => item.Unk0)
                .ToDictionary(group => group.Key, group => group.ToList());

            var availableQualities = QualityWeights
                .Where(entry => foodsByQuality.TryGetValue(entry.Key, out var foods) &&
                    foods.Count > 0)
                .ToList();
            if (availableQualities.Count == 0)
                return false;

            double selection = Random.Shared.NextDouble() *
                availableQualities.Sum(entry => entry.Value);
            int selectedQuality = availableQualities[^1].Key;
            foreach (var quality in availableQualities)
            {
                selection -= quality.Value;
                if (selection < 0d)
                {
                    selectedQuality = quality.Key;
                    break;
                }
            }

            var selectedFoods = foodsByQuality[selectedQuality];
            itemId = selectedFoods[Random.Shared.Next(selectedFoods.Count)].ItemID;
            return true;
        }
    }
}
