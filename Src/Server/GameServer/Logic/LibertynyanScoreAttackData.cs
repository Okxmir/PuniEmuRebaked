using System.Collections.Concurrent;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>The 420-second, 51-wave Libertynyan S rotation and its ranking rewards.</summary>
public static class LibertynyanScoreAttackData
{
    public const int ScoreAttackId = 1001;
    internal const int FirstWeek = 202648;
    internal const int PreviousFirstWeek = 202647;
    internal static string PreviousGlobalRewards { get; private set; } = "[]";
    internal static string OlderGlobalRewards { get; private set; } = "[]";
    private const int BossId = 9000134;
    private const int BossHp = 9_999_999;
    // The user selected constant 1 ATK for the current client.
    private const int BossAttackPerSecond = 0;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        var rotations = JArray.Parse(cache["ywp_mst_score_attack"]);
        var active = rotations.OfType<JObject>().Single(r => r.Value<int>("scoreAttackId") == ScoreAttackId);
        active["description"] = "Libertynyan S Score Attack";
        active["limitTime"] = 420;
        active["defaultTimeLimit"] = 420;
        active["bigBossId"] = 1;
        active["bigBossId2"] = 0;
        active["bigBossId3"] = 0;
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
        var boss = bosses.OfType<JObject>().Single(b => b.Value<int>("bigBossId") == 1);
        boss["youkaiId"] = BossId;
        boss["bigBossDesc"] = "Libertynyan S";
        boss["bigBossEffectId"] = 1;
        // Retain the endless Score Attack boss convention when HP is unspecified.
        boss["hpEnableFlg"] = 0;
        cache["ywp_mst_big_boss"] = bosses.ToString(Formatting.None);

        var effects = JArray.Parse(cache["ywp_mst_big_boss_effect"]);
        var effect = effects.OfType<JObject>().Single(e => e.Value<int>("bigBossEffectId") == 1);
        effect["effectType"] = 1;
        effect["perSecondParam"] = BossAttackPerSecond;
        effect["perEffectParam"] = 0;
        cache["ywp_mst_big_boss_effect"] = effects.ToString(Formatting.None);

        PatchEnemies(cache);
        PatchGlobalRewards(cache);
        PublishMasterVersions(cache, 2055000655, rotation: 30, boss: 22, effect: 11, prizes: 31, enemies: 2055000621);
    }

    private static void PatchEnemies(ConcurrentDictionary<string, string> cache)
    {
        const string name = "ywp_mst_youkai_enemy_param";
        var root = JObject.Parse(cache[name]);
        var rows = root.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
        var template = rows.Single(row => row.StartsWith("530100301|", StringComparison.Ordinal)).Split('|');
        rows.RemoveAll(row => long.TryParse(row.Split('|')[0], out long id) && id is > 530100000 and < 530200000);
        var enemies = new[] {
            (Id:530100101, Youkai:2174000, Hp:305, Atk:63, Seconds:3), // Wave 1: Wiglin
            (Id:530100201, Youkai:2277000, Hp:337, Atk:105, Seconds:3), // Wave 2: Pallysol
            (Id:530100202, Youkai:2187000, Hp:371, Atk:131, Seconds:4), // Wave 2: Peckpocket
            (Id:530100203, Youkai:2174010, Hp:428, Atk:108, Seconds:3), // Wave 2: Steppa
            (Id:530100301, Youkai:2151000, Hp:905, Atk:63, Seconds:3), // Wave 3: Buhu
            (Id:530100401, Youkai:2199000, Hp:337, Atk:105, Seconds:3), // Wave 4: Droplette
            (Id:530100402, Youkai:2182000, Hp:371, Atk:131, Seconds:4), // Wave 4: Ake
            (Id:530100403, Youkai:2199010, Hp:428, Atk:108, Seconds:3), // Wave 4: Slush
            (Id:530100501, Youkai:2000001, Hp:705, Atk:63, Seconds:3), // Wave 5: Sigh Durr
            (Id:530100502, Youkai:2101000, Hp:765, Atk:100, Seconds:5), // Wave 5: Pandle
            (Id:530100601, Youkai:2199020, Hp:5000, Atk:30, Seconds:9), // Wave 6: Gush
            (Id:530100701, Youkai:2519000, Hp:637, Atk:95, Seconds:3), // Wave 7: Zip Unlock
            (Id:530100702, Youkai:2187000, Hp:771, Atk:121, Seconds:4), // Wave 7: Peckpocket
            (Id:530100703, Youkai:2174010, Hp:1028, Atk:98, Seconds:3), // Wave 7: Steppa
            (Id:530100801, Youkai:2231000, Hp:14312, Atk:255, Seconds:7), // Wave 8: Lie-in
            (Id:530100901, Youkai:2281000, Hp:1400, Atk:15, Seconds:7), // Wave 9: Gnomey
            (Id:530100902, Youkai:2280000, Hp:1510, Atk:15, Seconds:5), // Wave 9: Predictabull
            (Id:530100903, Youkai:2560000, Hp:1300, Atk:15, Seconds:6), // Wave 9: Cue-tee
            (Id:530101001, Youkai:2506000, Hp:456, Atk:106, Seconds:3), // Wave 10: Minimoto
            (Id:530101002, Youkai:2172000, Hp:1617, Atk:15, Seconds:5), // Wave 10: Enerfly
            (Id:530101101, Youkai:9000087, Hp:412, Atk:121, Seconds:4), // Wave 11: Molar Petite
            (Id:530101102, Youkai:2272000, Hp:664, Atk:110, Seconds:5), // Wave 11: Jumbelina
            (Id:530101201, Youkai:2159000, Hp:510, Atk:50, Seconds:4), // Wave 12: Komasan
            (Id:530101202, Youkai:2159010, Hp:510, Atk:50, Seconds:4), // Wave 12: Komajiro
            (Id:530101301, Youkai:2143000, Hp:541, Atk:89, Seconds:5), // Wave 13: Armsman
            (Id:530101302, Youkai:2201000, Hp:612, Atk:102, Seconds:6), // Wave 13: Dismarelda
            (Id:530101303, Youkai:2111000, Hp:560, Atk:74, Seconds:4), // Wave 13: Helmsman
            (Id:530101401, Youkai:2635000, Hp:5000, Atk:10, Seconds:9), // Wave 14: T-Wrecks
            (Id:530101501, Youkai:2541000, Hp:1028, Atk:34, Seconds:6), // Wave 15: Speedemountain
            (Id:530101502, Youkai:2268000, Hp:1057, Atk:23, Seconds:5), // Wave 15: Boyclops
            (Id:530101503, Youkai:2540000, Hp:1093, Atk:41, Seconds:7), // Wave 15: Oh Bah Gah!
            (Id:530101601, Youkai:2152000, Hp:5695, Atk:75, Seconds:3), // Wave 16: Jibanyan
            (Id:530101602, Youkai:2152000, Hp:6362, Atk:25, Seconds:1), // Wave 16: Jibanyan
            (Id:530101603, Youkai:2152000, Hp:5314, Atk:50, Seconds:2), // Wave 16: Jibanyan
            (Id:530101701, Youkai:2206000, Hp:4684, Atk:19, Seconds:8), // Wave 17: Tengloom
            (Id:530101801, Youkai:2205010, Hp:456, Atk:79, Seconds:3), // Wave 18: Chippa
            (Id:530101802, Youkai:2131000, Hp:491, Atk:82, Seconds:5), // Wave 18: Illoo
            (Id:530101901, Youkai:2113000, Hp:412, Atk:121, Seconds:4), // Wave 19: Blazion
            (Id:530101902, Youkai:2508000, Hp:546, Atk:110, Seconds:5), // Wave 19: BBQvil
            (Id:530101903, Youkai:2343000, Hp:512, Atk:121, Seconds:4), // Wave 19: Buchinyan
            (Id:530102001, Youkai:2581000, Hp:484, Atk:59, Seconds:5), // Wave 20: Got It Maid
            (Id:530102002, Youkai:2203010, Hp:305, Atk:43, Seconds:6), // Wave 20: Trickabat
            (Id:530102101, Youkai:2150000, Hp:6241, Atk:2, Seconds:1), // Wave 21: Cadable
            (Id:530102201, Youkai:2600000, Hp:584, Atk:79, Seconds:4), // Wave 22: Crook-A-Doodle
            (Id:530102202, Youkai:2194000, Hp:305, Atk:63, Seconds:3), // Wave 22: Cheeksqueek
            (Id:530102301, Youkai:2177000, Hp:1028, Atk:34, Seconds:6), // Wave 23: Happierre
            (Id:530102302, Youkai:2580000, Hp:1057, Atk:23, Seconds:5), // Wave 23: Lazy Sundae
            (Id:530102303, Youkai:2322000, Hp:1093, Atk:41, Seconds:7), // Wave 23: Lady Longnek
            (Id:530102401, Youkai:2001000, Hp:21312, Atk:395, Seconds:6), // Wave 24: Whisper
            (Id:530102501, Youkai:2453000, Hp:456, Atk:99, Seconds:3), // Wave 25: Chimpanyan
            (Id:530102502, Youkai:2144010, Hp:891, Atk:42, Seconds:4), // Wave 25: Lava Lord
            (Id:530102601, Youkai:2319010, Hp:2628, Atk:30, Seconds:6), // Wave 26: Styx Mk.VI
            (Id:530102701, Youkai:2298010, Hp:2491, Atk:50, Seconds:7), // Wave 27: Eyedra
            (Id:530102801, Youkai:2309010, Hp:3484, Atk:42, Seconds:5), // Wave 28: Hoggles
            (Id:530102901, Youkai:2200000, Hp:1028, Atk:34, Seconds:6), // Wave 29: Drizzle
            (Id:530102902, Youkai:9000203, Hp:584, Atk:79, Seconds:4), // Wave 29: Onimaro (Three eyes)
            (Id:530102903, Youkai:2724000, Hp:305, Atk:63, Seconds:3), // Wave 29: Robodraggie
            (Id:530103001, Youkai:2218010, Hp:584, Atk:79, Seconds:4), // Wave 30: Almi
            (Id:530103002, Youkai:2198000, Hp:305, Atk:63, Seconds:3), // Wave 30: Blandon
            (Id:530103101, Youkai:2354000, Hp:1032, Atk:30, Seconds:6), // Wave 31: Moximous N
            (Id:530103201, Youkai:2597000, Hp:25443, Atk:410, Seconds:7), // Wave 32: Usapyon
            (Id:530103301, Youkai:2287000, Hp:2400, Atk:15, Seconds:7), // Wave 33: High Gnomey
            (Id:530103302, Youkai:2173000, Hp:2510, Atk:15, Seconds:5), // Wave 33: Betterfly
            (Id:530103401, Youkai:2208000, Hp:7684, Atk:5, Seconds:4), // Wave 34: Timidevil
            (Id:530103501, Youkai:2159000, Hp:545, Atk:60, Seconds:5), // Wave 35: Komasan
            (Id:530103502, Youkai:2159010, Hp:545, Atk:60, Seconds:5), // Wave 35: Komajiro
            (Id:530103601, Youkai:2708000, Hp:3484, Atk:42, Seconds:5), // Wave 36: Josper
            (Id:530103701, Youkai:2567000, Hp:1028, Atk:74, Seconds:6), // Wave 37: Punching Baguette
            (Id:530103702, Youkai:2152810, Hp:1584, Atk:79, Seconds:4), // Wave 37: Frenchnyan
            (Id:530103801, Youkai:2196000, Hp:584, Atk:34, Seconds:4), // Wave 38: Insomni
            (Id:530103802, Youkai:2212000, Hp:305, Atk:63, Seconds:3), // Wave 38: Bloominoko
            (Id:530103803, Youkai:2342000, Hp:341, Atk:53, Seconds:3), // Wave 38: Darknyan
            (Id:530103901, Youkai:2252000, Hp:337, Atk:105, Seconds:3), // Wave 39: Miradox
            (Id:530103902, Youkai:2113020, Hp:371, Atk:131, Seconds:4), // Wave 39: Siro
            (Id:530103903, Youkai:2124010, Hp:428, Atk:108, Seconds:3), // Wave 39: Casanono
            (Id:530104001, Youkai:9000057, Hp:27443, Atk:5000, Seconds:40), // Wave 40: Libertynyan A
            (Id:530104101, Youkai:2287000, Hp:2498, Atk:15, Seconds:7), // Wave 41: High Gnomey
            (Id:530104102, Youkai:2173000, Hp:2510, Atk:15, Seconds:5), // Wave 41: Betterfly
            (Id:530104201, Youkai:2193000, Hp:3515, Atk:10, Seconds:5), // Wave 42: Everfore
            (Id:530104202, Youkai:2193010, Hp:3140, Atk:5, Seconds:7), // Wave 42: Eterna
            (Id:530104301, Youkai:2290010, Hp:4545, Atk:10, Seconds:7), // Wave 43: Unikirin
            (Id:530104401, Youkai:2329000, Hp:584, Atk:34, Seconds:4), // Wave 44: Spoilerina
            (Id:530104402, Youkai:2222000, Hp:305, Atk:63, Seconds:3), // Wave 44: Shogunyan
            (Id:530104403, Youkai:2330000, Hp:341, Atk:53, Seconds:3), // Wave 44: Poofessor
            (Id:530104501, Youkai:2331000, Hp:548, Atk:34, Seconds:4), // Wave 45: Slurpent
            (Id:530104502, Youkai:2226000, Hp:1, Atk:400, Seconds:7), // Wave 45: Gilgaros
            (Id:530104503, Youkai:2225000, Hp:1042, Atk:102, Seconds:7), // Wave 45: Elder Bloom
            (Id:530104601, Youkai:2223000, Hp:584, Atk:34, Seconds:4), // Wave 46: Komashura
            (Id:530104602, Youkai:2224000, Hp:2305, Atk:13, Seconds:6), // Wave 46: Dandoodle
            (Id:530104701, Youkai:2339000, Hp:184, Atk:79, Seconds:4), // Wave 47: Unkeen
            (Id:530104702, Youkai:2214010, Hp:305, Atk:63, Seconds:3), // Wave 47: Azure Dragon
            (Id:530104703, Youkai:2178000, Hp:239, Atk:84, Seconds:5), // Wave 47: Reversa
            (Id:530104801, Youkai:2473000, Hp:45443, Atk:100, Seconds:2), // Wave 48: Lord Enma
            (Id:530104901, Youkai:1431000, Hp:184, Atk:79, Seconds:4), // Wave 49: Rubeus J
            (Id:530104902, Youkai:1501000, Hp:305, Atk:63, Seconds:3), // Wave 49: Whismellowman
            (Id:530105001, Youkai:9000152, Hp:337, Atk:105, Seconds:3), // Wave 50: Oranyan M
            (Id:530105002, Youkai:9000156, Hp:371, Atk:131, Seconds:4), // Wave 50: Melonyan M
            (Id:530105003, Youkai:9000157, Hp:428, Atk:108, Seconds:3), // Wave 50: Grapenyan M
            (Id:530105101, Youkai:BossId, Hp:BossHp, Atk:1, Seconds:5) // Wave 51: Libertynyan S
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
        // Rollover can run on a player's first login well after the rotation changes.
        OlderGlobalRewards = new JArray(BuildRewardRows(template, OrcanosBands())).ToString(Formatting.None);
        PreviousGlobalRewards = new JArray(BuildRewardRows(template, ZazelBands())).ToString(Formatting.None);
        root["data"] = new JArray(BuildRewardRows(template, LibertynyanBands()).Cast<JToken>().Concat(rewards));
        cache[name] = root.ToString(Formatting.None);
    }

    internal readonly record struct Prize(int Id, int Type, int Count, string Name);
    internal readonly record struct RankBand(int From, int To, Prize[] Prizes);

    private static RankBand[] LibertynyanBands()
    {
        Prize Libertynyan(int count) => new(BossId, 2, count, "Libertynyan S");
        Prize SkillSecrets(int count) => new(28001, 1, count, "Skill Secret");
        Prize green = new(24013, 1, 1, "Green Coin G");
        return [
            new(1, 1, [Libertynyan(3), SkillSecrets(3), Books(3), Croissant]),
            new(2, 5, [Libertynyan(3), SkillSecrets(3), Books(3)]),
            new(6, 10, [Libertynyan(2), SkillSecrets(2), Books(2)]),
            new(11, 20, [Libertynyan(1), SkillSecrets(2), Books(2)]),
            new(21, 50, [Libertynyan(1), SkillSecrets(1), Books(1)]),
            new(51, 100, [SkillSecrets(1), Books(1)]),
            new(101, 200, [green, Books(1)]),
            new(201, 500, [green])
        ];
    }

    private static RankBand[] ZazelBands()
    {
        Prize Zazel(int count) => new(2487000, 2, count, "Zazel");
        Prize BlueG(int count) => new(24014, 1, count, "Blue Coin G");
        Prize blue = new(24006, 1, 1, "Blue Coin");
        return [
            new(1, 2, [Zazel(3), BlueG(3), Books(3)]),
            new(3, 3, [Zazel(3), BlueG(3), Books(3), Croissant]),
            new(4, 5, [Zazel(3), BlueG(3), Books(3)]),
            new(6, 10, [Zazel(2), BlueG(2), Books(2)]),
            new(11, 20, [Zazel(1), BlueG(2), Books(2)]),
            new(21, 50, [Zazel(1), BlueG(1), Books(1)]),
            new(51, 100, [BlueG(1), Books(1)]),
            new(101, 200, [blue, Books(1)]),
            new(201, 500, [blue])
        ];
    }

    private static RankBand[] OrcanosBands()
    {
        Prize Orcanos(int count) => new(9000154, 2, count, "Orcanos M");
        Prize Pumpkin(int count) => new(90055, 1, count, "Pumpkin Coin");
        Prize demonic = new(90054, 1, 1, "Demonic Coin");
        Prize spooky = new(90053, 1, 1, "Spooky Coin");
        return [
            new(1, 1, [Orcanos(3), Pumpkin(3), Books(3), Croissant]),
            new(2, 5, [Orcanos(3), Pumpkin(3), Books(3)]),
            new(6, 10, [Orcanos(2), Pumpkin(2), Books(2)]),
            new(11, 20, [Orcanos(1), Pumpkin(2), Books(2)]),
            new(21, 50, [Orcanos(1), Pumpkin(1), Books(1)]),
            new(51, 100, [Pumpkin(1), demonic, Books(1)]),
            new(101, 200, [Pumpkin(1), Books(1)]),
            new(201, 300, [demonic, spooky]),
            new(301, 500, [spooky])
        ];
    }

    private static Prize Books(int count) => new(20703, 1, count, "Soul Secrets");
    private static readonly Prize Croissant = new(90051, 1, 1, "Croissant Coin");

    internal static IEnumerable<JObject> BuildRewardRows(JObject template, RankBand[] bands)
    {
        int rewardNo = 1001;
        for (int index = 0; index < bands.Length; index++)
        {
            var band = bands[index];
            foreach (var prize in band.Prizes)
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
                reward["rewardName"] = prize.Type == (int)DataClasses.RewardType.YMoney
                    ? $"{prize.Count}y"
                    : prize.Name + (prize.Count > 1 ? $" x{prize.Count}" : "");
                reward["presentBoxDesc"] = "Score Attack All Rankings\n" + (band.From == band.To ? $"Rank {band.From}" : $"Ranks {band.From}-{band.To}");
                yield return reward;
            }
        }
    }

    internal static void PublishMasterVersions(ConcurrentDictionary<string, string> cache, int masterVersion,
        int rotation, int boss, int effect, int prizes, int enemies)
    {
        var revisions = new Dictionary<string, int>
        {
            ["ywp_mst_score_attack"] = rotation,
            ["ywp_mst_big_boss"] = boss,
            ["ywp_mst_big_boss_effect"] = effect,
            ["ywp_mst_score_attack_reward"] = prizes,
            ["ywp_mst_youkai_enemy_param"] = enemies
        };
        foreach (var name in new[] { "ywp_mst_score_attack_reward", "ywp_mst_youkai_enemy_param" })
        {
            var table = JObject.Parse(cache[name]);
            int version = Math.Max(table.Value<int>("version"), revisions[name]);
            table["version"] = version.ToString(CultureInfo.InvariantCulture);
            cache[name] = table.ToString(Formatting.None);
            revisions[name] = version;
        }
        foreach (var name in new[] { "ywp_mst_version_master", "ywp_mst_version_master_unchecked" })
        {
            var index = JObject.Parse(cache[name]);
            var rows = index.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries);
            index["tableData"] = string.Join('*', rows.Select(row =>
            {
                var fields = row.Split('|');
                return revisions.TryGetValue(fields[0], out int revision) && fields.Length == 2
                    ? $"{fields[0]}|{Math.Max(int.Parse(fields[1], CultureInfo.InvariantCulture), revision)}"
                    : row;
            }));
            index["version"] = Math.Max(index.Value<int>("version"), masterVersion)
                .ToString(CultureInfo.InvariantCulture);
            cache[name] = index.ToString(Formatting.None);
        }
        cache["mstVersionMaster"] = Math.Max(int.Parse(cache["mstVersionMaster"], CultureInfo.InvariantCulture), masterVersion)
            .ToString(CultureInfo.InvariantCulture);
    }
}
