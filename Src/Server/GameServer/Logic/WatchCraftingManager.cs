using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses.Watch;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class WatchCraftingManager
    {
        private static readonly int[] AdditionalCraftableWatchIds =
        [
            10301, // Yo-kai Watch Model U / U1
            10501  // Yo-kai Watch Dream Model (the 'Merican model)
        ];

        public static bool NormalizeUserWatches(List<YwpUserWatch> userWatch)
        {
            bool changed = false;

            foreach (var duplicateGroup in userWatch
                         .GroupBy(watch => watch.WatchID)
                         .Where(group => group.Count() > 1)
                         .ToList())
            {
                List<YwpUserWatch> duplicates = duplicateGroup.ToList();
                YwpUserWatch retained = duplicates[0];

                // Preserve the most advanced state found across duplicate
                // rows. An already opened watch must remain read, otherwise
                // an invisible duplicate keeps the menu notification active.
                retained.ReadFlag = duplicates.Max(watch => watch.ReadFlag);
                retained.EquipFlag = duplicates.Max(watch => watch.EquipFlag);
                retained.WatchStatus = duplicates.Min(watch => watch.WatchStatus);

                foreach (YwpUserWatch duplicate in duplicates.Skip(1))
                {
                    userWatch.Remove(duplicate);
                }

                changed = true;
            }

            return changed;
        }

        public static bool EnsureAdditionalCraftableWatches(List<YwpUserWatch> userWatch)
        {
            bool changed = false;

            foreach (int watchId in AdditionalCraftableWatchIds)
            {
                if (userWatch.Any(watch => watch.WatchID == watchId))
                {
                    continue;
                }

                // The client only displays watches present in ywp_user_watch.
                // Add a locked entry so existing saves can see and craft it.
                userWatch.Add(new YwpUserWatch
                {
                    WatchID = watchId,
                    WatchStatus = (int)WatchStatus.Locked,
                    EquipFlag = 0,
                    ReadFlag = 0
                });
                changed = true;
            }

            return changed;
        }

        public static IReadOnlyList<WatchManufactRequirement> GetRequirements(int watchId)
        {
            var root = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_watch_manufact"]);

            return root["data"]?.ToObject<List<WatchManufactRequirement>>()?
                       .Where(requirement => requirement.WatchId == watchId)
                       .OrderBy(requirement => requirement.Index)
                       .ToList() ?? [];
        }

        public static YwpMstWatch? GetWatch(int watchId)
        {
            var root = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_watch"]);

            return root["data"]?.ToObject<List<YwpMstWatch>>()?
                .FirstOrDefault(watch => watch.WatchId == watchId);
        }

        public static bool HasAllItems(
            TableParser<YwpUserItem> userItems,
            IReadOnlyList<WatchManufactRequirement> requirements)
        {
            if (requirements.Count == 0)
            {
                return false;
            }

            Dictionary<long, int> counts = userItems.Items
                .GroupBy(item => item.ItemId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(item => Math.Max(0, item.Count)));

            return requirements.All(requirement =>
                counts.GetValueOrDefault(requirement.ItemId) >= requirement.ItemCount);
        }

        public static bool RefreshCraftStatuses(
            List<YwpUserWatch> userWatch,
            TableParser<YwpUserItem> userItems)
        {
            bool changed = false;

            foreach (YwpUserWatch watch in userWatch)
            {
                if (watch.WatchStatus == (int)WatchStatus.Unlocked)
                {
                    continue;
                }

                IReadOnlyList<WatchManufactRequirement> requirements =
                    GetRequirements(watch.WatchID);
                if (requirements.Count == 0)
                {
                    continue;
                }

                int expectedStatus = HasAllItems(userItems, requirements)
                    ? (int)WatchStatus.LockedWithAllTheItems
                    : (int)WatchStatus.Locked;

                if (watch.WatchStatus != expectedStatus)
                {
                    watch.WatchStatus = expectedStatus;
                    changed = true;
                }
            }

            return changed;
        }
    }

    public sealed class WatchManufactRequirement
    {
        [JsonProperty("idx")]
        public int Index { get; set; }

        [JsonProperty("itemCnt")]
        public int ItemCount { get; set; }

        [JsonProperty("itemId")]
        public long ItemId { get; set; }

        [JsonProperty("watchId")]
        public int WatchId { get; set; }
    }
}
