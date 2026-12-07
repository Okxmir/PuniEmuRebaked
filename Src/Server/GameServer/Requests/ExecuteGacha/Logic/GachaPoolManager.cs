using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;

namespace Puniemu.Src.Server.GameServer.Requests.ExecuteGacha.Logic
{
    /// Controls what happens when a rolled yokai is already at max level (fully unlocked/maxed).
    public enum GachaMaxedYokaiMode
    {
        /// Convert the maxed Yo-kai into rank-based Y-Money.
        ConvertToYMoney,
        
        //maxable crank
        RerollUntilValid
    }

    public static class GachaPoolManager
    {
        private const long FlenguId = 2166010;

        public static readonly Dictionary<string, double> OniFeverWeights = new()
        {
            ["7"] = 2,
            ["6"] = 28,
            ["5"] = 69,
            ["iOniItems"] = 1
        };

        //GachaId, rates
        public static Dictionary<int, GachaPoolItem> Gachas = new();

        private static bool _isLoaded = false;

        //gachaid, weightSum
        private static ConcurrentDictionary<int, double> _weightSumCache = new();

        internal static (GachaPoolItem Pool, Dictionary<string, double>? FeverWeights) ResolvePool(
            GachaPoolItem pool) => (pool, pool.GachaId == OniDrawPolicy.GachaId ? OniFeverWeights : null);

        public static void EnsureLoaded()
        {
            if (_isLoaded)
                return;

            var gachaTxt =
                DataManager.Logic.DataManager.GameDataManager.GamedataCache["gacha_pool"];

            Gachas =
                JsonConvert.DeserializeObject<Dictionary<int, GachaPoolItem>>(gachaTxt)
                ?? throw new InvalidDataException("Bad gacha_pool.json");

            // Correct two malformed IDs inherited from the original coin-pool
            // table. Keeping the correction here makes the displayed contents
            // and the Yo-kai actually awarded by a pull agree with one another.
            NormalizeLegacyPoolYoukaiIds();

            // Standard 3,000 Y-Money Bingo-kai (gacha 1001).
            // Keep this override beside the runtime loader so both the real crank and
            // the Crank-a-kai Contents web page always consume the exact same pool.
            if (!Gachas.TryGetValue(1001, out var standardBingoKai))
                throw new InvalidDataException("Missing standard Bingo-kai pool 1001.");

            standardBingoKai.Yokais["5"] = new List<long>
            {
                2113020, // Siro
                2130010, // Mircle (Nuiroir)
                2190020, // Bruff (Frerrosse)
                2152800, // Jibanyan A
                2159800, // Komasan A
                2180000, // Mama Aura (Tata Aura)
                2208000, // Timidevil (Timidemon)
                2151020, // Skreek (Volatriste)
                2170010, // Sir Berus (Cerbebert)
                2194010, // Cuttincheez (Mephito)
                2196000, // Insomni (Insomnelle)
                2220010  // Slitheref (Vipairflay)
            };

            standardBingoKai.Yokais["4"] = new List<long>
            {
                2114000, // Beetler
                2131020, // Alloo
                2136010, // Goruma
                2145000, // Rhinoggin
                2153000, // Thornyan
                2154000, // Baddinyan
                2207020, // Contrarioni
                2220000, // Copperled (Vipetesec)
                2220020, // Cynake (Viperale)
                2217010  // Shrook
            };

            // Keep Libertynyan S out of the standard pool; Komajiro S remains available.
            if (!standardBingoKai.Yokais.TryGetValue("6", out var standardRankS))
            {
                standardRankS = new List<long>();
                standardBingoKai.Yokais["6"] = standardRankS;
            }

            standardRankS.RemoveAll(id => id == 9000134); // Libertynyan S
            if (!standardRankS.Contains(2159910))
                standardRankS.Add(2159910); // Komajiro S
            if (!standardRankS.Contains(FlenguId))
                standardRankS.Add(FlenguId); // Flengu, at the standard rank S weight

            // Neither Libertynyan nor Libertynyan S may retain a rate-up in the
            // standard pool after being removed from its reward lists.
            standardBingoKai.RateUp?.Remove(9000057);
            standardBingoKai.RateUp?.Remove(9000134);

            // Colored G Coins dropped by Blingos. The original server data only
            // contained Pink Coin G (8012), even though the client master exposes
            // all eight G Coin gachas (8009-8016). Define every colored G Coin
            // here so they share the same S/A/B/C rank distribution.
            Gachas[8009] = CreateColoredGCoinPool(8009,
                rankS: [2115000, 2115010, 2590000],
                rankA: [2113020, 2117000, 2240000],
                rankB: [2102010, 2113010, 2114000],
                rankC: [2102000, 2237000]);

            Gachas[8010] = CreateColoredGCoinPool(8010,
                rankS: [2129010, 2134000, 2134010, 2253010, FlenguId],
                rankA: [2124000, 2124010, 2250000],
                rankB: [2119000, 2119010, 2126000],
                rankC: [2125010, 2131000, 2131010]);

            Gachas[8011] = CreateColoredGCoinPool(8011,
                rankS: [2155010, 2491000],
                rankA: [2155000, 2190020],
                rankB: [2136000, 2144010, 2190000, 2260000],
                rankC: [2144000, 2164010, 2256000]);

            Gachas[8012] = CreateColoredGCoinPool(8012,
                rankS: [2133000, 2152900, 2159900, 2163010],
                rankA: [2152800, 2159800, 2274000],
                rankB: [2132000, 2153000, 2154000],
                rankC: [2127010]);

            Gachas[8013] = CreateColoredGCoinPool(8013,
                rankS: [2173010, 2180010],
                rankA: [2173000, 2180000, 2287000],
                rankB: [2167010, 2284000],
                rankC: [2177000, 2282000]);

            Gachas[8014] = CreateColoredGCoinPool(8014,
                rankS: [2209000, 2209010, 2262010],
                rankA: [2198010, 2208000],
                rankB: [2183010, 2198000, 2206010, 2207020],
                rankC: [2183000, 2295000]);

            Gachas[8015] = CreateColoredGCoinPool(8015,
                rankS: [2193000, 2193010, 2196010],
                rankA: [2151020, 2170010, 2196000],
                rankB: [2170000, 2192000],
                rankC: [2188010, 2194000, 2305000]);

            Gachas[8016] = CreateColoredGCoinPool(8016,
                rankS: [2221000, 2221010, 2327000],
                rankA: [2216010, 2219010, 2220010],
                rankB: [2216000, 2218010, 2220000],
                rankC: [2161000, 2219000]);

            // Special and Five-Star Coins keep their existing rank weights.
            foreach (int gachaId in new[] { 2001, 3001 })
            {
                var rankS = Gachas[gachaId].Yokais["6"];
                if (!rankS.Contains(FlenguId))
                    rankS.Add(FlenguId);
            }

            _isLoaded = true;
        }

        private static void NormalizeLegacyPoolYoukaiIds()
        {
            foreach (var pool in Gachas.Values)
            {
                if (pool?.Yokais is not { Count: > 0 })
                    continue;

                foreach (var candidates in pool.Yokais.Values)
                {
                    for (var index = 0; index < candidates.Count; index++)
                    {
                        candidates[index] = candidates[index] switch
                        {
                            2190010 => 2190020, // Bruff
                            4152900 => 2152900, // Jibanyan S
                            _ => candidates[index]
                        };
                    }
                }
            }
        }

        private static GachaPoolItem CreateColoredGCoinPool(
            int gachaId,
            List<long> rankS,
            List<long> rankA,
            List<long> rankB,
            List<long> rankC)
        {
            return new GachaPoolItem
            {
                GachaId = gachaId,
                ConvertItem = new Dictionary<string, ItemWonPopup>
                {
                    ["3"] = new ItemWonPopup { ItemId = 29002, Count = 1 },
                    ["4"] = new ItemWonPopup { ItemId = 29002, Count = 1 },
                    ["5"] = new ItemWonPopup { ItemId = 29003, Count = 1 },
                    ["6"] = new ItemWonPopup { ItemId = 20703, Count = 1 }
                },
                Weights = new Dictionary<string, double>
                {
                    ["6"] = 10.0, // Rank S
                    ["5"] = 30.0, // Rank A
                    ["4"] = 30.0, // Rank B
                    ["3"] = 30.0  // Rank C
                },
                Yokais = new Dictionary<string, List<long>>
                {
                    ["6"] = rankS,
                    ["5"] = rankA,
                    ["4"] = rankB,
                    ["3"] = rankC
                },
                Items = new Dictionary<string, List<long>>()
            };
        }



        public static async Task<GachaPrize> RegisterYokaiAndGetPrize(long yokaiId, CapsuleColor capsule, RarityType rank,
            TableParser<YwpUserYoukai> userYokaiTable, TableParser<YwpUserYoukaiSkill> userSkillTable, TableParser<YwpUserDictionary> dictionaryListTable,
            TableParser<YwpUserItem> userItem, int gachaId, TableParser<YwpUserYoukaiBonusEffect> userBonus, string gdkey,
            TableParser<YwpUserMission>? batchMissions = null)
        {
            var prizeType = PrizeType.Yokai;
            var getType = YokaiWonPopup.CheckGetType(yokaiId, userYokaiTable, userSkillTable);
            YokaiWonPopup? yokai = null;
            ConvertItemInfo? convertItemInfo = null;
            int? convertedYMoney = null;
            if (getType != YokaiGetType.MaxLevel)
            {
                yokai = new YokaiWonPopup(yokaiId, userYokaiTable, userSkillTable);
            }
            else
            {
                convertItemInfo = new()
                {
                    OGPrizeType = PrizeType.Yokai,
                    OGPrizeID = yokaiId,
                    SkillMaxYoukaiID = yokaiId
                };

                convertedYMoney = YokaiWonPopup.GetMaxSoultimateExchangeYMoney(rank);
                prizeType = PrizeType.ConvertItem;
            }

            //Register yokai if not registered
            await YoukaiManager.AddYoukai(userYokaiTable, yokaiId, userSkillTable, userBonus, gdkey,
                batchMissions, manualMissionSave: batchMissions != null);

            DictionaryManager.EditDictionary(ref dictionaryListTable, yokaiId, true, true);

            return new GachaPrize
            {
                Item = null,
                CapsuleColor = capsule,
                PrizeType = prizeType,
                Icon = null,
                YMoney = convertedYMoney,
                Youkai = yokai,
                RarityType = rank,
                ConvertItemInfo = convertItemInfo

            };
        }

        //Registers an item prize (extracted so both the normal path and the reroll path can share it).
        private static YwpUserItem RegisterItemAndGetPrize(TableParser<YwpUserItem> userItemTable, long resultItem, out ItemWonPopup itemWon)
        {
            // Items appended earlier in this batch are absent from the parser's
            // original identifier index. Search the current inventory instead.
            var idx = userItemTable.Items.FindIndex(item => item.ItemId == resultItem);
            if (idx == -1)
            {
                userItemTable.Items.Add(new YwpUserItem
                {
                    ItemId = resultItem,
                    Count = 1,
                });
            }
            else
            {
                userItemTable.Items[idx].Count += 1;
            }

            itemWon = new ItemWonPopup
            {
                Count = 1,
                ItemId = resultItem,
                IsLimitOver = 0
            };

            return userItemTable.Items[idx == -1 ? userItemTable.Items.Count - 1 : idx];
        }

        //returns null if gacha id doesnt exist, else return yokai id and rarity (Rank)
        //
        //mode controls what happens if the rolled pool comes up maxed:
        //  - ConvertToYMoney: converts the maxed yokai into rank-based Y-Money.
        //  - RerollUntilValid:
        //      1. If the rolled yokai is maxed, first tries the other non-maxed yokai in that
        //         same weighted bucket (exact, single pass, no retry probability).
        //      2. If that whole bucket is maxed out, rerolls the *pool selection itself* among
        //         the remaining pools (other yokai rarities, item pools) — so a maxed-out rarity
        //         tier doesn't just dead-end into a convert-item, it can land on a completely
        //         different reward type. Each exhausted pool is excluded so this always makes
        //         forward progress and terminates in at most (pool count) iterations.
        //      3. Only if literally every yokai across every pool is maxed (so no yokai reward
        //         is obtainable at all) does it fall back to yielding a plain item.
        public static async Task<GachaPrize>? CrankReward(int gachaId, TableParser<YwpUserYoukai> userYokaiTable, TableParser<YwpUserYoukaiSkill> userSkillTable,
            TableParser<YwpUserDictionary> dictionaryListTable, TableParser<YwpUserItem> userItemTable, TableParser<YwpUserYoukaiBonusEffect> userBonus, string gdkey,
            GachaMaxedYokaiMode mode, Dictionary<string, double>? weightOverride = null,
            TableParser<YwpUserMission>? batchMissions = null, GachaPoolItem? poolOverride = null)
        {
            EnsureLoaded();
            //Currently items still have a placeholder capsule
            //Yokai have them by rank
            var placeHolderCapsule = CapsuleColor.Gray;

            if (!Gachas.TryGetValue(gachaId, out GachaPoolItem? gacha))
            {
                return null;
            }

            bool useWeightCache = weightOverride == null && (poolOverride == null || ReferenceEquals(gacha, poolOverride));
            gacha = poolOverride ?? gacha;

            HashSet<string>? excludedPools = null;
            long lastMaxedYokai = -1;
            RarityType lastMaxedRank = default;

            while (true)
            {
                var pool = RollPool(weightOverride ?? gacha.Weights, gachaId, excludedPools, useWeightCache);

                if (pool == null)
                {
                    return GetFallbackYMoneyPrize(lastMaxedYokai, lastMaxedRank, placeHolderCapsule);
                }

                //Roll item
                if (pool.StartsWith("i"))
                {
                    var itemsToRoll = gacha.Items[pool];
                    var roll = Random.Shared.Next(itemsToRoll.Count);
                    var resultItem = itemsToRoll[roll];

                    RegisterItemAndGetPrize(userItemTable, resultItem, out var itemWon);

                    return new GachaPrize
                    {
                        Youkai = null,
                        Icon = null,
                        YMoney = null,
                        CapsuleColor = placeHolderCapsule,
                        PrizeType = PrizeType.Item,
                        RarityType = RarityType.RarityB,
                        Item = itemWon,
                        ConvertItemInfo = null
                    };
                }
                //Roll yokai
                else
                {
                    int value = int.Parse(pool);

                    if (!Enum.IsDefined(typeof(RarityType), value))
                    {
                        throw new InvalidDataException("Invalid rarity for yokai pool in gachaPool");
                    }

                    var rank = (RarityType)value;
                    var yokaisToRoll = gacha.Yokais[pool];
                    var resultYokai = PickYokai(yokaisToRoll, gacha.RateUp);

                    if (mode == GachaMaxedYokaiMode.RerollUntilValid)
                    {
                        var getType = YokaiWonPopup.CheckGetType(resultYokai, userYokaiTable, userSkillTable);
                        if (getType == YokaiGetType.MaxLevel)
                        {
                            var candidates = new List<long>(yokaisToRoll.Count);
                            foreach (var candidate in yokaisToRoll)
                            {
                                if (candidate == resultYokai)
                                    continue; // already know this one is maxed

                                if (YokaiWonPopup.CheckGetType(candidate, userYokaiTable, userSkillTable) != YokaiGetType.MaxLevel)
                                    candidates.Add(candidate);
                            }

                            if (candidates.Count > 0)
                            {
                                resultYokai = PickYokai(candidates, gacha.RateUp);
                            }
                            else
                            {
                                //Whole bucket is maxed — this pool is a dead end. Exclude it and
                                //reroll pool selection among what's left (other rarities, items).
                                lastMaxedYokai = resultYokai;
                                lastMaxedRank = rank;

                                excludedPools ??= new HashSet<string>();
                                excludedPools.Add(pool);
                                continue;
                            }
                        }
                    }

                    return await RegisterYokaiAndGetPrize(resultYokai, GachaService.CAPSULE_CLRS[rank], rank, userYokaiTable, userSkillTable, dictionaryListTable, userItemTable, gachaId, userBonus, gdkey, batchMissions);
                }
            }
        }

        //Used only when RerollUntilValid has excluded every pool (every yokai in every
        //rarity bucket is already maxxxed) and there were no item pools to land on along the way.
        //The player still receives rank-based Y-Money instead of an empty reward.
        private static GachaPrize GetFallbackYMoneyPrize(
            long lastMaxedYokai, RarityType lastMaxedRank, CapsuleColor placeHolderCapsule)
        {
            return new GachaPrize
            {
                Youkai = null,
                Icon = null,
                YMoney = YokaiWonPopup.GetMaxSoultimateExchangeYMoney(lastMaxedRank),
                CapsuleColor = placeHolderCapsule,
                PrizeType = PrizeType.ConvertItem,
                RarityType = lastMaxedRank,
                Item = null,
                ConvertItemInfo = new ConvertItemInfo
                {
                    OGPrizeType = PrizeType.Yokai,
                    OGPrizeID = lastMaxedYokai,
                    SkillMaxYoukaiID = lastMaxedYokai
                }
            };
        }

        //Picks one yokai from a bucket. If the gacha defines rateUp weights, the pick is
        //weighted (a yokai's weight is its rateUp value, or 1.0 if it isn't listed); otherwise
        //every yokai in the bucket is equally likely (legacy uniform behavior).
        private static long PickYokai(List<long> yokais, Dictionary<long, double>? rateUp)
        {
            if (rateUp == null || rateUp.Count == 0)
                return yokais[Random.Shared.Next(yokais.Count)];

            double totalWeight = 0;
            foreach (var yokai in yokais)
                totalWeight += rateUp.TryGetValue(yokai, out var w) ? w : 1.0;

            //No positive weight in this bucket (e.g. every member explicitly set to 0) -> fall back to uniform.
            if (totalWeight <= 0)
                return yokais[Random.Shared.Next(yokais.Count)];

            double roll = Random.Shared.NextDouble() * totalWeight;
            double cumulative = 0;
            foreach (var yokai in yokais)
            {
                cumulative += rateUp.TryGetValue(yokai, out var w) ? w : 1.0;
                if (roll <= cumulative)
                    return yokai;
            }

            return yokais[yokais.Count - 1]; //floating-point safety net
        }

        private static string? RollPool(Dictionary<string, double> weights, int gachaId, ISet<string>? excludedPools = null, bool useWeightCache = true)
        {
            if (excludedPools == null || excludedPools.Count == 0)
            {
                double totalWeight;
                if (useWeightCache && _weightSumCache.TryGetValue(gachaId, out double sum)) totalWeight = sum;
                else
                {
                    totalWeight = weights.Values.Sum();
                    if (useWeightCache)
                        _weightSumCache[gachaId] = totalWeight;
                }

                double roll = Random.Shared.NextDouble() * totalWeight;
                double cumulative = 0;

                foreach (var entry in weights)
                {
                    cumulative += entry.Value;

                    if (roll <= cumulative)
                    {
                        return entry.Key;
                    }
                }

                throw new InvalidOperationException("Invalid weights for pool roll.");
            }
            else
            {
                double totalWeight = 0.0;
                foreach (var entry in weights)
                {
                    if (!excludedPools.Contains(entry.Key))
                        totalWeight += entry.Value;
                }

                if (totalWeight <= 0)
                    return null; // every pool has been excluded — nothing left to roll

                double roll = Random.Shared.NextDouble() * totalWeight;
                double cumulative = 0;
                string? last = null;

                foreach (var entry in weights)
                {
                    if (excludedPools.Contains(entry.Key))
                        continue;

                    last = entry.Key;
                    cumulative += entry.Value;

                    if (roll <= cumulative)
                    {
                        return entry.Key;
                    }
                }

                return last;
            }
        }

    }
}
