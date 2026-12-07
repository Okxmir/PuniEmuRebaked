using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// The active, native three-boss Score Attack. Its rising attack uses the
/// client's supported fixed attack-per-second effect, not a made-up per-hit field.
/// </summary>
public static class OniScoreAttackData
{
    public const int ScoreAttackId = 1001;
    public const int GargarosId = 2360000;
    public const int OgralusId = 2361000;
    public const int OrcanosId = 2362000;
    public const int BossHp = 9_999_999;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var rotations = JArray.Parse(cache["ywp_mst_score_attack"]);
        var active = rotations.OfType<JObject>().Single(r => r.Value<int>("scoreAttackId") == ScoreAttackId);
        active["description"] = "Oni Score Attack";
        active["bigBossId"] = 1;
        active["bigBossId2"] = 2;
        active["bigBossId3"] = 3;
        active["deckBonusType"] = 0;
        active["deckBonusEffectParam"] = 0;
        active["deckBonusValue"] = "";
        active["deckForbidFlags"] = "";
        active["effectiveBreedTypes"] = "";
        active["effectiveBreedDesc"] = "";
        active["viewRewardNo"] = "1001";
        active["viewRewardDesc"] = "×3";
        cache["ywp_mst_score_attack"] = rotations.ToString(Formatting.None);

        var bosses = JArray.Parse(cache["ywp_mst_big_boss"]);
        var bossTemplate = bosses.OfType<JObject>().Single(b => b.Value<int>("bigBossId") == 1);
        var effects = JArray.Parse(cache["ywp_mst_big_boss_effect"]);
        var effectTemplate = effects.OfType<JObject>().First(e => e.Value<int>("bigBossEffectId") == bossTemplate.Value<int>("bigBossEffectId"));
        var definitions = new[] {
            (Id:1, Youkai:GargarosId, Name:"Gargaros", PerSecond:4),
            (Id:2, Youkai:OgralusId, Name:"Ogralus", PerSecond:6),
            (Id:3, Youkai:OrcanosId, Name:"Orcanos", PerSecond:10)
        };
        foreach (var definition in definitions)
        {
            var boss = (JObject)bossTemplate.DeepClone();
            boss["bigBossId"] = definition.Id;
            boss["youkaiId"] = definition.Youkai;
            boss["bigBossDesc"] = definition.Name;
            boss["bigBossEffectId"] = definition.Id;
            // As in the existing endless Score Attack: no finite HP bar.
            boss["hpEnableFlg"] = 0;
            foreach (var old in bosses.OfType<JObject>().Where(b => b.Value<int>("bigBossId") == definition.Id).ToArray()) old.Remove();
            bosses.Add(boss);

            var effect = (JObject)effectTemplate.DeepClone();
            effect["bigBossEffectId"] = definition.Id;
            effect["effectType"] = 1;
            effect["perSecondParam"] = definition.PerSecond;
            effect["perEffectParam"] = 0;
            foreach (var old in effects.OfType<JObject>().Where(e => e.Value<int>("bigBossEffectId") == definition.Id).ToArray()) old.Remove();
            effects.Add(effect);
        }
        cache["ywp_mst_big_boss"] = bosses.ToString(Formatting.None);
        cache["ywp_mst_big_boss_effect"] = effects.ToString(Formatting.None);

        PatchEnemies(cache);
        PatchGlobalRewards(cache);
    }

    private static void PatchEnemies(ConcurrentDictionary<string, string> cache)
    {
        const string name = "ywp_mst_youkai_enemy_param";
        var root = JObject.Parse(cache[name]);
        var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        var template = rows.Single(row => row.StartsWith("530100301|", StringComparison.Ordinal)).Split('|');
        rows.RemoveAll(row => long.TryParse(row.Split('|')[0], out long id) && id is > 530100000 and < 530100400);
        var enemies = new[] {
            (Id:530100101, Youkai:2186000, Hp:489, Atk:63, Seconds:3),
            (Id:530100102, Youkai:2186010, Hp:328, Atk:84, Seconds:5),
            (Id:530100201, Youkai:2207000, Hp:337, Atk:84, Seconds:3),
            (Id:530100202, Youkai:2207020, Hp:571, Atk:121, Seconds:4),
            (Id:530100203, Youkai:2207010, Hp:328, Atk:98, Seconds:3),
            (Id:530100301, Youkai:GargarosId, Hp:BossHp, Atk:101, Seconds:5),
            (Id:530100302, Youkai:OgralusId, Hp:BossHp, Atk:120, Seconds:6),
            (Id:530100303, Youkai:OrcanosId, Hp:BossHp, Atk:140, Seconds:7)
        };
        foreach (var enemy in enemies)
        {
            var fields = (string[])template.Clone();
            int[] values = [enemy.Id, enemy.Youkai, enemy.Hp, enemy.Atk, enemy.Seconds];
            for (int i = 0; i < values.Length; i++) fields[i] = values[i].ToString(CultureInfo.InvariantCulture);
            rows.Add(string.Join('|', fields));
        }
        root["tableData"] = string.Join('*', rows);
        cache[name] = root.ToString(Formatting.None);
    }

    private static void PatchGlobalRewards(ConcurrentDictionary<string, string> cache)
    {
        const string name = "ywp_mst_score_attack_reward";
        var root = JObject.Parse(cache[name]);
        var rewards = (JArray)root["data"]!;
        var template = (JObject)rewards.OfType<JObject>().First(r => r.Value<int>("rewardSetType") == 1 && r.Value<int>("rewardSetId") == 68).DeepClone();
        foreach (var old in rewards.OfType<JObject>().Where(r => r.Value<int>("rewardSetType") == 1 && r.Value<int>("rewardSetId") == 68).ToArray()) old.Remove();
        int rewardNo = 1001;
        var generated = new List<JObject>();
        var bands = new[] {
            (From:1, To:1, Gargaros:3, Coins:4, Books:3, Croissant:1),
            (From:2, To:5, Gargaros:3, Coins:4, Books:3, Croissant:0),
            (From:6, To:10, Gargaros:2, Coins:3, Books:2, Croissant:0),
            (From:11, To:20, Gargaros:1, Coins:3, Books:2, Croissant:0),
            (From:21, To:50, Gargaros:1, Coins:2, Books:1, Croissant:0),
            (From:51, To:100, Gargaros:0, Coins:2, Books:1, Croissant:0),
            (From:101, To:200, Gargaros:0, Coins:1, Books:1, Croissant:0),
            (From:201, To:500, Gargaros:0, Coins:1, Books:0, Croissant:0)
        };
        for (int index = 0; index < bands.Length; index++)
        {
            var band = bands[index];
            var prizes = new[] {
                (Id:GargarosId, Type:2, Count:band.Gargaros, Name:"Gargaros"),
                (Id:90054, Type:1, Count:band.Coins, Name:"Demonic Coin"),
                (Id:20703, Type:1, Count:band.Books, Name:"Soul Secrets"),
                (Id:90051, Type:1, Count:band.Croissant, Name:"Croissant Coin")
            };
            foreach (var prize in prizes.Where(p => p.Count > 0))
            {
                var reward = (JObject)template.DeepClone();
                reward["rewardNo"] = rewardNo++;
                reward["rewardCondition1"] = band.To;
                reward["rewardCondition2"] = band.From;
                reward["rewardCondition3"] = 0;
                reward["dispOrder"] = index + 1;
                reward["rewardType"] = prize.Type;
                reward["rewardId"] = prize.Id;
                reward["rewardCnt"] = prize.Count;
                reward["rewardName"] = prize.Name + (prize.Count > 1 ? $" x{prize.Count}" : "");
                reward["presentBoxDesc"] = "Score Attack All Rankings\n" + (band.From == band.To ? $"Rank {band.From}" : $"Ranks {band.From}-{band.To}");
                generated.Add(reward);
            }
        }
        // Preserve score milestones and friend-ranking prizes byte for byte.
        root["data"] = new JArray(generated.Cast<JToken>().Concat(rewards));
        cache[name] = root.ToString(Formatting.None);
    }
}
