using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic;

// Private account snapshot, never included in the gameStart response. The APK
// receives only its existing fixed item identity and native pattern/win table.
public sealed class GroundItemDropBattle
{
    public const string TableName = "server_ground_item_drops_v1";
    public int Version { get; set; } = 1;
    public int StageId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long[] Team { get; set; } = [];
    public int[] BonusPercent { get; set; } = [];
    public Dictionary<long, GroundItemDropReward> Enemies { get; set; } = new();
}

public sealed class GroundItemDropReward
{
    public int ItemId { get; set; }
    public int ItemType { get; set; }
    public int Count { get; set; }
    public HashSet<string> WinningPatterns { get; set; } = new();
}

public static class GroundItemDropManager
{
    internal readonly record struct Reward(int Type, int Id, int Count);
    internal sealed record Source(double RatePercent, IReadOnlyDictionary<Reward, double> Options);
    internal sealed record Pattern(string Key, double Multiplier);

    public static GroundItemDropBattle? CreateBattle(int stageId, long[] team,
        TableParser<YwpUserYoukaiSkill> skills)
    {
        int[] bonuses = team.Take(5).Select(id => ItemDropManager.GetBonusPercentPerUse(id, skills)).ToArray();
        if (team.Length != 5 || !bonuses.Any(value => value > 0))
            return null;
        return new GroundItemDropBattle { StageId = stageId, Team = team.ToArray(), BonusPercent = bonuses };
    }

    internal static Pattern[] GetPatterns(GroundItemDropBattle battle)
    {
        var patterns = new List<Pattern>();
        char[] key = ['0', '0', '0', '0', '0'];
        void Append(int slot)
        {
            if (slot == 5)
            {
                int remaining = 3, bonus = 0;
                for (int index = 0; index < 5; index++)
                {
                    int count = Math.Min(key[index] - '0', remaining);
                    if (battle.BonusPercent[index] <= 0)
                        continue;
                    bonus += count * battle.BonusPercent[index];
                    remaining -= count;
                }
                patterns.Add(new Pattern(new string(key), 1d + bonus / 100d));
                return;
            }
            int maximum = MstSkillManager.GetSkillObj(battle.Team[slot])?.SoultType == SoultType.ItemDropBooster ? 3 : 0;
            for (int count = 0; count <= maximum; count++)
            {
                key[slot] = (char)('0' + count);
                Append(slot + 1);
            }
            key[slot] = '0';
        }
        Append(0);
        return patterns.ToArray();
    }

    internal static List<Source> GetSources(StageData stage, long enemyId, long youkaiId,
        int modelZeroItem, bool mericanChip)
    {
        var matching = (stage.ItemDrops ?? []).Where(drop =>
            (drop.EnemyId == 0 || drop.EnemyId == enemyId) &&
            (drop.YoukaiId == 0 || drop.YoukaiId == youkaiId) &&
            drop.ItemId > 0 && drop.ItemCount > 0 && drop.RatePercent > 0d).ToArray();
        var sources = matching.Where(drop => drop.DropPoolId == 0).Select(drop => new Source(
            drop.RatePercent, new Dictionary<Reward, double> { [new(drop.ItemType, drop.ItemId, drop.ItemCount)] = 1d })).ToList();
        foreach (var pool in matching.Where(drop => drop.DropPoolId > 0).GroupBy(drop => drop.DropPoolId).OrderBy(group => group.Key))
        {
            double weight = pool.Where(drop => drop.DropWeight > 0d).Sum(drop => drop.DropWeight);
            if (weight <= 0d)
                continue;
            sources.Add(new Source(pool.First().RatePercent, pool.Where(drop => drop.DropWeight > 0d)
                .GroupBy(drop => new Reward(drop.ItemType, drop.ItemId, drop.ItemCount))
                .ToDictionary(group => group.Key, group => group.Sum(drop => drop.DropWeight) / weight)));
        }
        if (modelZeroItem > 0)
            sources.Add(new Source(10d, new Dictionary<Reward, double> { [new(1, modelZeroItem, 1)] = 1d }));
        if (mericanChip)
            sources.Add(new Source(10d, new Dictionary<Reward, double> { [new(1, 39005, 1)] = 1d }));
        return sources;
    }

    internal static double MissedChance(double percent, double multiplier)
    {
        double rate = Math.Clamp(percent / 100d, 0d, 1d);
        return rate <= 0d || rate >= 1d || multiplier <= 1d ? 0d
            : (Math.Min(rate * multiplier, 1d) - rate) / (1d - rate);
    }

    private static Dictionary<Reward, double> RollDistribution(IEnumerable<Source> sources,
        double multiplier, bool retry, out double missed)
    {
        var result = new Dictionary<Reward, double>();
        double remaining = 1d;
        foreach (var source in sources)
        {
            double chance = retry ? MissedChance(source.RatePercent, multiplier)
                : Math.Clamp(source.RatePercent / 100d, 0d, 1d);
            foreach (var (reward, weight) in source.Options)
                result[reward] = result.GetValueOrDefault(reward) + remaining * chance * weight;
            remaining *= 1d - chance;
        }
        missed = remaining;
        return result;
    }

    internal static Dictionary<Reward, double> GetDistribution(IReadOnlyList<Source> sources,
        IReadOnlyDictionary<int, double> foods, HashSet<int> foodIds, bool canDropFood, double multiplier)
    {
        var baseSources = sources.ToList();
        if (canDropFood && foods.Count > 0)
            baseSources.Add(new Source(RegularItemDropManager.BaseFoodDropRatePercent,
                foods.ToDictionary(pair => new Reward(1, pair.Key, 1), pair => pair.Value)));
        var initial = RollDistribution(baseSources, 1d, false, out double initialMiss);
        if (multiplier <= 1d)
            return initial;

        // Exact distribution of the former GameStart + conditional GameEnd
        // rolls, including food replacement and weighted stage/crafting pools.
        // Moving the draw earlier changes neither the marginal rates nor counts.
        var fixedDrops = initial.Where(pair => !foodIds.Contains(pair.Key.Id))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var baseFoods = initial.Where(pair => foodIds.Contains(pair.Key.Id)).ToArray();
        double recoverable = initialMiss + baseFoods.Sum(pair => pair.Value);
        var retries = RollDistribution(sources, multiplier, true, out double retryMiss);
        void Add(Reward reward, double probability) =>
            fixedDrops[reward] = fixedDrops.GetValueOrDefault(reward) + probability;
        foreach (var (reward, probability) in retries)
            Add(reward, recoverable * probability);
        foreach (var (reward, probability) in baseFoods)
            Add(new Reward(1, reward.Id, 1), probability * retryMiss);
        if (canDropFood)
            foreach (var (id, probability) in foods)
                Add(new Reward(1, id, 1), initialMiss * retryMiss *
                    MissedChance(RegularItemDropManager.BaseFoodDropRatePercent, multiplier) * probability);
        return fixedDrops;
    }

    public static bool TryPrepare(GroundItemDropBattle? battle, EnemyYoukai enemy, StageData stage,
        long youkaiId, int modelZeroItem, bool mericanChip, bool canDropFood,
        TableParser<YwpMstItem> itemMaster)
    {
        if (battle == null)
            return false;
        var patterns = GetPatterns(battle);
        var foods = RegularItemDropManager.GetFoodProbabilities(itemMaster);
        var foodIds = itemMaster.Items.Where(item => item.ItemType == ItemType.Food).Select(item => item.ItemID).ToHashSet();
        var sources = GetSources(stage, enemy.EnemyID, youkaiId, modelZeroItem, mericanChip);
        var distributions = patterns.Select(pattern => pattern.Multiplier).Distinct().ToDictionary(
            multiplier => multiplier, multiplier => GetDistribution(sources, foods, foodIds, canDropFood, multiplier));
        var envelope = new Dictionary<Reward, double>();
        foreach (var distribution in distributions.Values)
            foreach (var (reward, probability) in distribution)
                envelope[reward] = Math.Max(envelope.GetValueOrDefault(reward), probability);

        // A native enemy has only one item identity. Sample an envelope of all
        // supported boosts, then accept that candidate at its exact probability
        // for each native usage key. All currently configured drops fit. Never
        // silently distort rates if a future configuration cannot fit this wire.
        if (envelope.Values.Sum() > 1d + 1e-12)
        {
            Console.WriteLine($"Ground item plan unsupported for stage {battle.StageId}, enemy {enemy.EnemyID}; preserving legacy rolls.");
            return false;
        }
        double selection = Random.Shared.NextDouble();
        var stored = new GroundItemDropReward();
        foreach (var (reward, maximum) in envelope)
        {
            selection -= maximum;
            if (selection >= 0d)
                continue;
            stored.ItemId = reward.Id;
            stored.ItemType = reward.Type;
            stored.Count = reward.Count;
            double acceptance = Random.Shared.NextDouble();
            foreach (var pattern in patterns)
                if (acceptance < distributions[pattern.Multiplier].GetValueOrDefault(reward) / maximum)
                    stored.WinningPatterns.Add(pattern.Key);
            break;
        }
        battle.Enemies[enemy.EnemyID] = stored;
        enemy.DropItemID = stored.ItemId;
        enemy.DropItemType = stored.ItemType;
        enemy.DropItemCount = stored.Count;
        enemy.LotItemInfoList = stored.ItemId <= 0
            ? ItemDropManager.SerializeGroundDropLot([])
            : ItemDropManager.SerializeGroundDropLot(patterns.Select(pattern => (pattern.Key, stored.WinningPatterns.Contains(pattern.Key))));
        return true;
    }

    public static bool TryResolve(GroundItemDropBattle? battle, int stageId, string requestId,
        EnemyYoukai enemy, string key, IEnumerable<UserYoukaiResultListReq> uses)
    {
        if (battle?.Version != 1 || battle.StageId != stageId || battle.RequestId != requestId ||
            battle.Team.Length != 5 || battle.BonusPercent.Length != 5 ||
            !battle.Enemies.TryGetValue(enemy.EnemyID, out var stored))
            return false; // Old/in-flight snapshots keep the legacy resolution.

        enemy.DropItemID = enemy.DropItemCount = enemy.DropItemType = 0;
        key = string.IsNullOrEmpty(key) ? "00000" : key;
        if (key.Length != 5 || key.Any(count => count is < '0' or > '9'))
            return true; // Malformed client input cannot grant an unannounced item.
        var reported = uses.GroupBy(use => use.YoukaiId).ToDictionary(group => group.Key,
            group => group.Max(use => Math.Max(0, use.SkillUseNum)));
        for (int slot = 0; slot < 5; slot++)
        {
            int count = key[slot] - '0';
            if (count > reported.GetValueOrDefault(battle.Team[slot]) ||
                (count > 0 && MstSkillManager.GetSkillObj(battle.Team[slot])?.SoultType != SoultType.ItemDropBooster))
                return true;
        }
        // Extra reported uses do not increase the existing three-use bonus.
        // Retain the payout cap instead of losing an already won reward if a
        // legacy client reports a count beyond the native 0..3 lottery table.
        string cappedKey = new(key.Select(count => (char)Math.Min(count, '3')).ToArray());
        if (stored.WinningPatterns.Contains(cappedKey))
        {
            enemy.DropItemID = stored.ItemId;
            enemy.DropItemType = stored.ItemType;
            enemy.DropItemCount = stored.Count;
        }
        return true;
    }
}
