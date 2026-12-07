using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public static class WatchEffectManager
    {
        private const int HpEffectType = 10;
        private const int AttackEffectType = 11;
        private const int FixedPointBase = 100000;

        private static readonly Lazy<IReadOnlyList<WatchEffectDefinition>> Effects =
            new(LoadEffects, LazyThreadSafetyMode.ExecutionAndPublication);

        private static readonly Lazy<IReadOnlyDictionary<long, HashSet<int>>> GroupsByYoukai =
            new(LoadGroupsByYoukai, LazyThreadSafetyMode.ExecutionAndPublication);

        public static WatchStatBonus GetBonus(
            int watchId,
            long youkaiId,
            int hp,
            int attack)
        {
            if (watchId <= 0)
            {
                return default;
            }

            if (!GroupsByYoukai.Value.TryGetValue(youkaiId, out HashSet<int>? matchingGroups))
            {
                return default;
            }

            int hpBonus = 0;
            int attackBonus = 0;
            foreach (WatchEffectDefinition effect in Effects.Value.Where(effect =>
                         effect.WatchId == watchId &&
                         matchingGroups.Contains(effect.YoukaiGroupId)))
            {
                if (effect.EffectType == HpEffectType)
                {
                    hpBonus += CalculateIncrease(hp, effect.EffectParam);
                }
                else if (effect.EffectType == AttackEffectType)
                {
                    attackBonus += CalculateIncrease(attack, effect.EffectParam);
                }
            }

            return new WatchStatBonus(hpBonus, attackBonus);
        }

        private static IReadOnlyList<WatchEffectDefinition> LoadEffects()
        {
            JObject root = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_watch_effect"]);
            return root["data"]?.ToObject<List<WatchEffectDefinition>>() ?? [];
        }

        private static IReadOnlyDictionary<long, HashSet<int>> LoadGroupsByYoukai()
        {
            JObject root = JObject.Parse(
                DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache["ywp_mst_youkai_group"]);
            List<YoukaiGroupMember> members = root["data"]?
                .ToObject<List<YoukaiGroupMember>>() ?? [];

            return members
                .GroupBy(member => member.YoukaiId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(member => member.YoukaiGroupId).ToHashSet());
        }

        private static int CalculateIncrease(int value, int fixedPointMultiplier)
        {
            int increase = Math.Max(0, fixedPointMultiplier - FixedPointBase);
            return (int)((long)Math.Max(0, value) * increase / FixedPointBase);
        }

        private sealed class WatchEffectDefinition
        {
            [JsonProperty("effectParam")]
            public int EffectParam { get; set; }

            [JsonProperty("effectType")]
            public int EffectType { get; set; }

            [JsonProperty("watchId")]
            public int WatchId { get; set; }

            [JsonProperty("youkaiGroupId")]
            public int YoukaiGroupId { get; set; }
        }

        private sealed class YoukaiGroupMember
        {
            [JsonProperty("youkaiGroupId")]
            public int YoukaiGroupId { get; set; }

            [JsonProperty("youkaiId")]
            public long YoukaiId { get; set; }
        }
    }

    public readonly record struct WatchStatBonus(int Hp, int Attack);
}
