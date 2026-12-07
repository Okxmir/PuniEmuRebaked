using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Resolves the server-only data used to start and finish a stage.
    /// Most stages have an explicit entry in stage_data.  The original
    /// Mystery Way masters are complete, but predate that custom file, so
    /// their enemy list is rebuilt from the original enemy parameter table.
    /// </summary>
    public static class StageDataResolver
    {
        private static readonly HashSet<int> MysteryWayMapIds = [4001, 4002, 4003];

        // Official one-time clear rewards from the Mystery Way stage list.
        // ItemType: 1 = item, 3 = Y-money, 4 = spirit.
        private static readonly IReadOnlyDictionary<long, FirstRewardEntry> MysteryWayFirstRewards =
            new Dictionary<long, FirstRewardEntry>
            {
                [4001001] = Money(300),
                [4001002] = Item(10404), // VoltXtreme
                [4001003] = Spirit(),
                [4001004] = Money(300),
                [4001005] = Item(20502), // Medium Exporb
                [4001006] = Spirit(),
                [4001007] = Money(300),
                [4001011] = Item(24006), // Hidden 1: Blue Coin
                [4001008] = Item(11804), // Snow Pea Snacks
                [4001009] = Item(20503), // Large Exporb
                [4001010] = Item(25009), // Mystery Coin

                [4002001] = Money(300),
                [4002002] = Item(10104), // Blehgel
                [4002003] = Spirit(),
                [4002004] = Money(300),
                [4002005] = Item(20503), // Large Exporb
                [4002006] = Spirit(),
                [4002007] = Money(300),
                [4002008] = Item(10304), // Amazing Milk
                [4002009] = Spirit(),
                [4002014] = Item(24002), // Hidden 2: Yellow Coin
                [4002010] = Money(300),
                [4002011] = Spirit(),
                [4002012] = Item(20504), // Mega Exporb
                [4002013] = Item(25007), // Five-Star Coin

                [4003001] = Money(300),
                [4003002] = Item(11404), // Belly Buster Curry
                [4003003] = Spirit(),
                [4003004] = Money(300),
                [4003005] = Item(20503), // Large Exporb
                [4003006] = Spirit(),
                [4003007] = Money(300),
                [4003008] = Item(11701), // Zarusoba Noodles
                [4003016] = Item(24001), // Hidden 3: Red Coin
                [4003009] = Spirit(),
                [4003010] = Money(300),
                [4003011] = Item(10804), // Fatty Tuna Sushi
                [4003012] = Spirit(),
                [4003013] = Money(300),
                [4003014] = Item(20505), // Holy Exporb
                [4003015] = Item(20703)  // Soul Secrets
            };

        private static readonly IReadOnlyDictionary<long, List<StageItemDropEntry>> MysteryWayItemDrops =
            new Dictionary<long, List<StageItemDropEntry>>
            {
                // Whapir is the stage 8 rare encounter.
                [4001008] = [Drop(20913, 5d, 2127010)], // Ageless Powder

                // Fusion items listed on the three hidden stages.
                [4001011] = [Drop(20903, 5d, 2183000)], // General's Soul from Payn
                [4002014] = [Drop(20905, 5d, 2250000)], // GHz Orb from Master Oden
                [4003016] = [Drop(20914, 5d, 2117000)], // Shard of Evil from Zerberker

                // Blingos: every coin rate is boosted by x1.5 for the event.
                // The single pooled roll therefore rises from 5/10/15% to
                // 7.5/15/22.5%, while preserving the relative rarity of each
                // individual coin and still awarding at most one coin.
                [4001010] = GoldyBonesDrops(7.5d),
                [4002013] = GoldyBonesDrops(15d),
                [4003015] = GoldyBonesDrops(22.5d)
            };

        private static StageItemDropEntry Drop(int itemId, double ratePercent, long youkaiId) => new()
        {
            ItemId = itemId,
            ItemType = 1,
            ItemCount = 1,
            RatePercent = ratePercent,
            YoukaiId = youkaiId
        };

        private static StageItemDropEntry PooledDrop(
            int itemId,
            double ratePercent,
            int poolId,
            double weight) => new()
        {
            ItemId = itemId,
            ItemType = 1,
            ItemCount = 1,
            RatePercent = ratePercent,
            YoukaiId = 1301010, // Goldy Bones
            DropPoolId = poolId,
            DropWeight = weight
        };

        private static List<StageItemDropEntry> GoldyBonesDrops(double coinRatePercent)
        {
            // Pool 1 is rolled first. Common tribe coins are more likely than
            // the premium coins, while the overall coin chance is controlled
            // by the boss stage (7.5%, 15%, then 22.5%).
            var drops = new List<StageItemDropEntry>
            {
                PooledDrop(24001, coinRatePercent, 1, 10), // Red Coin
                PooledDrop(24002, coinRatePercent, 1, 10), // Yellow Coin
                PooledDrop(24003, coinRatePercent, 1, 10), // Orange Coin
                PooledDrop(24004, coinRatePercent, 1, 10), // Pink Coin
                PooledDrop(24005, coinRatePercent, 1, 10), // Green Coin
                PooledDrop(24006, coinRatePercent, 1, 10), // Blue Coin
                PooledDrop(24007, coinRatePercent, 1, 10), // Purple Coin
                PooledDrop(24008, coinRatePercent, 1, 10), // Light-Blue Coin
                PooledDrop(25010, coinRatePercent, 1, 7),  // 1-Star Coin
                PooledDrop(25009, coinRatePercent, 1, 5),  // Mystery Coin
                PooledDrop(25037, coinRatePercent, 1, 4),  // Cheerful Coin
                PooledDrop(25007, coinRatePercent, 1, 2),  // Five-Star Coin
                PooledDrop(25008, coinRatePercent, 1, 1),  // Special Coin
                PooledDrop(24009, coinRatePercent, 1, 3),  // Red Coin G
                PooledDrop(24010, coinRatePercent, 1, 3),  // Yellow Coin G
                PooledDrop(24011, coinRatePercent, 1, 3),  // Orange Coin G
                PooledDrop(24012, coinRatePercent, 1, 3),  // Pink Coin G
                PooledDrop(24013, coinRatePercent, 1, 3),  // Green Coin G
                PooledDrop(24014, coinRatePercent, 1, 3),  // Blue Coin G
                PooledDrop(24015, coinRatePercent, 1, 3),  // Purple Coin G
                PooledDrop(24016, coinRatePercent, 1, 3),  // Light-Blue Coin G

                // If no coin drops, Goldy Bones still has a separate 15%
                // chance to leave one of the three rice balls from the wiki.
                PooledDrop(10001, 15d, 2, 1), // Plum Rice Ball
                PooledDrop(10003, 15d, 2, 1), // Roe Rice Ball
                PooledDrop(10004, 15d, 2, 1)  // Shrimp Rice Ball
            };

            return drops;
        }

        private static FirstRewardEntry Item(long itemId) => new()
        {
            ItemId = itemId,
            ItemType = 1,
            ItemCount = 1
        };

        private static FirstRewardEntry Money(int amount) => new()
        {
            ItemId = 0,
            ItemType = 3,
            ItemCount = amount
        };

        private static FirstRewardEntry Spirit() => new()
        {
            ItemId = 0,
            ItemType = 4,
            ItemCount = 1
        };

        public static bool IsMysteryWayStage(long stageId) =>
            MysteryWayMapIds.Contains((int)(stageId / 1000));

        public static StageData? Resolve(long stageId)
        {
            var configured = JsonConvert.DeserializeObject<Dictionary<string, StageData>>(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["stage_data"]);

            if (configured != null && configured.TryGetValue(stageId.ToString(), out var levelData))
                return levelData;

            if (!IsMysteryWayStage(stageId))
                return null;

            var stageRoot = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_stage"]);
            var stage = (stageRoot["data"] as JArray)?
                .FirstOrDefault(x => x.Value<long>("stageId") == stageId);
            if (stage == null)
                return null;

            long enemySetId = stage.Value<long>("enemySetId");
            var enemyParamRoot = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["ywp_mst_youkai_enemy_param"]);
            var enemyParams = new Puniemu.Src.TableParser.Logic.TableParser(
                enemyParamRoot.Value<string>("tableData") ?? "");

            // The archived enemy-set rows retained only one slot for these
            // maps, but the original parameter rows still contain the complete
            // official compositions. Every parameter whose ID is the stage's
            // enemy-set ID plus a slot suffix belongs to that stage.
            var enemies = enemyParams.Table
                .Where(row =>
                    row.Length > 0 &&
                    long.TryParse(row[0], out long enemyParamId) &&
                    enemyParamId / 10 == enemySetId)
                .Select(row => long.Parse(row[0]))
                .OrderBy(enemyId => enemyId)
                .Select(enemyId => new EnemyStageEntry
                {
                    EnemyId = enemyId,
                    DefaultBefriends = 0
                })
                .ToList();

            if (enemies.Count == 0)
                return null;

            var firstRewards = MysteryWayFirstRewards.TryGetValue(stageId, out var firstReward)
                ? new List<FirstRewardEntry>
                {
                    new()
                    {
                        ItemId = firstReward.ItemId,
                        ItemType = firstReward.ItemType,
                        ItemCount = firstReward.ItemCount
                    }
                }
                : [];

            var itemDrops = MysteryWayItemDrops.TryGetValue(stageId, out var configuredDrops)
                ? configuredDrops.Select(drop => new StageItemDropEntry
                {
                    ItemId = drop.ItemId,
                    ItemType = drop.ItemType,
                    ItemCount = drop.ItemCount,
                    RatePercent = drop.RatePercent,
                    EnemyId = drop.EnemyId,
                    YoukaiId = drop.YoukaiId,
                    DropPoolId = drop.DropPoolId,
                    DropWeight = drop.DropWeight
                }).ToList()
                : [];

            return new StageData
            {
                Enemy = enemies,
                FirstReward = firstRewards,
                ItemDrops = itemDrops,
                Menufunc = [],
                TutorialEdit = new TutorialEntryRespRes
                {
                    TutorialReq = null,
                    TutorialResp = null
                },
                AltUnlock = [-1],
                LockedStage = []
            };
        }
    }
}
