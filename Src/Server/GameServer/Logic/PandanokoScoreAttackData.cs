using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using static Puniemu.Src.Server.GameServer.Logic.LibertynyanScoreAttackData;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>The three-wave Pandanoko rotation, starting in ISO week 2026-49.</summary>
public static class PandanokoScoreAttackData
{
    internal const int FirstWeek = 202649;
    private const int MasterVersion = 2055000669;
    private const int BossId = 2211010;
    private const int RankingBonusYMoney = 12000;
    // The shipped boss effect adds a fixed amount per second. It has no
    // on-attack multiplier; +90 over the first 5 seconds is close to +50% of 177.
    private const int BossAttackPerSecond = 18;
    internal static string PreviousGlobalRewards { get; private set; } = "[]";

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var rotations = JArray.Parse(cache["ywp_mst_score_attack"]);
        var active = rotations.OfType<JObject>().Single(r => r.Value<int>("scoreAttackId") == ScoreAttackId);
        active["description"] = "Pandanoko Score Attack";
        active["limitTime"] = 60;
        active["defaultTimeLimit"] = 60;
        // Native tribe numbers: Brave 1, Tough 3, Heartful 5, Shady 6.
        // 0 allows the tribe, 1 forbids it.
        active["deckForbidFlags"] = "01010011111";
        active["viewRewardNo"] = "1002";
        active["viewRewardDesc"] = "×3";
        cache["ywp_mst_score_attack"] = rotations.ToString(Formatting.None);

        var bosses = JArray.Parse(cache["ywp_mst_big_boss"]);
        var boss = bosses.OfType<JObject>().Single(b => b.Value<int>("bigBossId") == 1);
        boss["youkaiId"] = BossId;
        boss["bigBossDesc"] = "Pandanoko";
        boss["hpEnableFlg"] = 0;
        cache["ywp_mst_big_boss"] = bosses.ToString(Formatting.None);

        var effects = JArray.Parse(cache["ywp_mst_big_boss_effect"]);
        var effect = effects.OfType<JObject>().Single(e => e.Value<int>("bigBossEffectId") == 1);
        effect["effectType"] = 1;
        effect["perSecondParam"] = BossAttackPerSecond;
        effect["perEffectParam"] = 0;
        cache["ywp_mst_big_boss_effect"] = effects.ToString(Formatting.None);

        PatchEnemies(cache);
        PatchGlobalRewards(cache, active.Value<int>("rewardSetId"));
        PublishMasterVersions(cache, MasterVersion, rotation: 31, boss: 23, effect: 12, prizes: 33, enemies: 2055000668);
    }

    private static void PatchEnemies(ConcurrentDictionary<string, string> cache)
    {
        const string name = "ywp_mst_youkai_enemy_param";
        var root = JObject.Parse(cache[name]);
        var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        var template = rows.Single(row => row.StartsWith("530100301|", StringComparison.Ordinal)).Split('|');
        rows.RemoveAll(row => long.TryParse(row.Split('|')[0], out long id) && id is > 530100000 and < 530200000);
        int[][] enemies =
        [
            [530100101, 2212000, 915, 183, 9], // Bloominoko
            [530100201, 2723000, 337, 105, 3], // Robonoko
            [530100202, 2211000, 371, 131, 4], // Noko
            [530100203, 2484000, 428, 108, 3], // Starry Noko
            [530100301, BossId, 9_999_999, 177, 5], // Pandanoko, endless boss
        ];
        foreach (var enemy in enemies)
        {
            var fields = (string[])template.Clone();
            for (int i = 0; i < enemy.Length; i++) fields[i] = enemy[i].ToString(CultureInfo.InvariantCulture);
            rows.Add(string.Join('|', fields));
        }
        root["tableData"] = string.Join('*', rows);
        cache[name] = root.ToString(Formatting.None);
    }

    private static void PatchGlobalRewards(ConcurrentDictionary<string, string> cache, int rewardSetId)
    {
        const string name = "ywp_mst_score_attack_reward";
        var root = JObject.Parse(cache[name]);
        var rewards = (JArray)root["data"]!;
        var previous = rewards.OfType<JObject>().Where(r => r.Value<int>("rewardSetType") == 1 &&
            r.Value<int>("rewardSetId") == rewardSetId).ToArray();
        PreviousGlobalRewards = new JArray(previous).ToString(Formatting.None);
        var template = previous.First();
        foreach (var row in previous) row.Remove();

        Prize Money(int baseAmount = 0) => new(0, (int)RewardType.YMoney, baseAmount + RankingBonusYMoney, "Y-Money");
        Prize BlueG(int count) => new(24016, (int)RewardType.Item, count, "Light Blue Coin G");
        Prize Books(int count) => new(20703, (int)RewardType.Item, count, "Soul Secrets");
        Prize blue = new(24008, (int)RewardType.Item, 1, "Light-Blue Coin");
        Prize croissant = new(90051, (int)RewardType.Item, 1, "Croissant Coin");
        RankBand[] bands =
        [
            new(1, 1, [Money(18000), BlueG(3), Books(5), croissant]),
            new(2, 5, [Money(18000), BlueG(3), Books(5)]),
            new(6, 10, [Money(12000), BlueG(2), Books(4)]),
            new(11, 20, [Money(6000), BlueG(2), Books(4)]),
            new(21, 50, [Money(6000), BlueG(1), Books(2)]),
            new(51, 100, [Money(), BlueG(1), Books(2)]),
            new(101, 200, [Money(), blue, Books(2)]),
            new(201, 500, [Money(), blue])
        ];
        root["data"] = new JArray(BuildRewardRows(template, bands).Cast<JToken>().Concat(rewards));
        cache[name] = root.ToString(Formatting.None);
    }
}
