using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>
/// Builds detached wallet/inventory changes. No table is published here. Commit
/// the returned patch together with its private Scramble receipt in one write.
/// </summary>
public static class ScrambleRewardApplication
{
    public static async Task<Dictionary<string, object?>> BuildPatchAsync(string gdkey,
        IReadOnlyDictionary<string, object?> source, ScrambleSave save, IReadOnlyList<ScrambleGrant> grants)
    {
        var committedSave = save.Copy();
        var patch = new Dictionary<string, object?> { [ScrambleSave.StorageTable] = committedSave };
        var priorSave = ScrambleRuntimeRepository.ReadSave(source);
        var experienceTrips = committedSave.Expeditions.Values.Where(t => t.Claimed && !t.Cancelled && t.ExperiencePerMember > 0 &&
            !priorSave.Receipts.ContainsKey("expedition:" + t.Id)).ToArray();
        if (grants.Count == 0 && experienceTrips.Length == 0) return patch;
        string Packed(string key)
        {
            if (!source.TryGetValue(key, out var value) || value == null) return "";
            JToken token = JToken.FromObject(value);
            if (token.Type != JTokenType.String) throw new InvalidDataException("Unexpected packed account table: " + key);
            return token.Value<string>() ?? "";
        }
        // Preserve even imported fields unknown to today's YwpUserData class.
        JObject? wallet = source.TryGetValue("ywp_user_data", out var raw) && raw != null
            ? JToken.FromObject(raw) as JObject : null;
        if (wallet == null) throw new ScrambleException("Account wallet is missing.");
        var items = new TableParser<YwpUserItem>(Packed("ywp_user_item"));
        var youkai = new TableParser<YwpUserYoukai>(Packed("ywp_user_youkai"));
        var skills = new TableParser<YwpUserYoukaiSkill>(Packed("ywp_user_youkai_skill"));
        var bonuses = new TableParser<YwpUserYoukaiBonusEffect>(Packed("ywp_user_youkai_bonus_effect"));
        var missions = new TableParser<YwpUserMission>(Packed("ywp_user_mission"));
        var dictionary = new TableParser.Logic.TableParser(Packed("ywp_user_dictionary"));
        var icons = new TableParser.Logic.TableParser(Packed("ywp_user_player_icon"));
        var titles = new TableParser.Logic.TableParser(Packed("ywp_user_player_title"));
        bool walletChanged = false, itemsChanged = false, youkaiChanged = false, iconsChanged = false, titlesChanged = false;
        foreach (var trip in experienceTrips)
        {
            if (!committedSave.Receipts.ContainsKey("expedition:" + trip.Id) || trip.ExperiencePerMember > 1000000 ||
                trip.YoukaiIds.Length is < 1 or > 5 || trip.YoukaiIds.Distinct().Count() != trip.YoukaiIds.Length)
                throw new ScrambleException("Invalid expedition experience reward.");
            trip.BeforeYoukai = new(); trip.YoukaiResults = new();
            var masters = DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai");
            foreach (long id in trip.YoukaiIds)
            {
                var owned = youkai.Items.SingleOrDefault(y => y.YoukaiId == id)
                    ?? throw new ScrambleException("A returning expedition member is missing.");
                var master = masters.Items.SingleOrDefault(y => y.YoukaiId == id)
                    ?? throw new ScrambleException("Unknown returning expedition member.");
                if (owned.Exp < 0 || owned.Exp > int.MaxValue - trip.ExperiencePerMember)
                    throw new ScrambleException("Invalid stored experience for an expedition member.");
                var soul = skills.Items.SingleOrDefault(y => y.YoukaiId == id)
                    ?? throw new ScrambleException("A returning expedition member has no Soultimate data.");
                // ResponseStealEnd decodes GameStartUserYoukai here: exactly
                // these four fields, rather than the PascalCase saved-table DTO.
                trip.BeforeYoukai.Add(new JObject { ["youkaiId"] = id, ["hp"] = owned.Hp,
                    ["atkPower"] = owned.Atk, ["skillLv"] = soul.Level });
                var result = new UserYoukaiResultListRes(owned, master, offerEvolution: false);
                await MoneyExpManager.GiveYoukaiExp(result, owned, id, trip.ExperiencePerMember, master, gdkey,
                    manualMissions: missions, manualMissionSave: true);
                trip.YoukaiResults.Add(JObject.FromObject(result));
            }
            youkaiChanged = true;
        }
        foreach (var grant in grants)
        {
            if (grant.Count <= 0 || (grant.Type is 1 or 2 or 12 or 13 && grant.Id <= 0))
                throw new ScrambleException("Invalid reward in the server catalog.");
            switch (grant.Type)
            {
                case 1:
                    var item = items.Items.SingleOrDefault(i => i.ItemId == grant.Id);
                    if (item == null) items.AddItem(new YwpUserItem { ItemId = grant.Id, Count = grant.Count });
                    else item.Count = checked(item.Count + grant.Count);
                    itemsChanged = true;
                    break;
                case 2:
                    if (grant.Count > 100) throw new ScrambleException("Invalid Yo-kai reward count.");
                    for (int i = 0; i < grant.Count; i++)
                    {
                        var master = DataManager.Logic.DataManager.GameDataManager
                            .GetMasterTable<YwpMstYoukai>("ywp_mst_youkai").Items.SingleOrDefault(y => y.YoukaiId == grant.Id)
                            ?? throw new ScrambleException("Unknown Yo-kai reward in the server catalog.");
                        var existing = youkai.Items.SingleOrDefault(y => y.YoukaiId == grant.Id);
                        var soul = skills.Items.SingleOrDefault(y => y.YoukaiId == grant.Id);
                        if (existing != null && soul == null)
                            throw new ScrambleException("The owned Yo-kai has no Soultimate data.");
                        var popup = new YokaiWonPopup(grant.Id, youkai, skills);
                        if (existing != null && soul!.Level >= 7)
                        {
                            popup.ExchgYmoney = ScrambleYMoney.Boost(
                                YokaiWonPopup.GetMaxSoultimateExchangeYMoney(master.YoukaiRarity));
                            wallet["ymoney"] = checked(wallet.Value<int>("ymoney") + popup.ExchgYmoney);
                            walletChanged = true;
                        }
                        // Existing duplicate/Soultimate behavior, with manual-save
                        // mission updates to keep every change inside this patch.
                        await YoukaiManager.AddYoukai(youkai, grant.Id, skills, bonuses, gdkey, missions, manualMissionSave: true);
                        var receipt = committedSave.Receipts.Values.FirstOrDefault(r => !priorSave.Receipts.ContainsKey(r.Id) &&
                            r.Grants.Any(g => g.Type == 2 && g.Id == grant.Id) &&
                            r.YoukaiPopups.Count(p => p.Value<long>("youkaiId") == grant.Id) < r.Grants.Where(g => g.Type == 2 && g.Id == grant.Id).Sum(g => g.Count));
                        receipt?.YoukaiPopups.Add(JObject.FromObject(popup));
                        dictionary = DictionaryManager.EditDictionary(dictionary, grant.Id, false, true);
                    }
                    youkaiChanged = true;
                    break;
                case 3:
                    wallet["ymoney"] = checked(wallet.Value<int>("ymoney") + grant.Count);
                    walletChanged = true;
                    break;
                case 4:
                    wallet["hitodama"] = checked(wallet.Value<int>("hitodama") + grant.Count);
                    walletChanged = true;
                    break;
                case 12:
                    icons = PlayerIconManager.AddIcon(icons, checked((int)grant.Id));
                    iconsChanged = true;
                    break;
                case 13:
                    titles = PlayerIconManager.AddIcon(titles, checked((int)grant.Id));
                    titlesChanged = true;
                    break;
                default:
                    throw new ScrambleException("Unsupported Scramble reward type.");
            }
        }
        if (walletChanged) patch["ywp_user_data"] = wallet;
        if (itemsChanged) patch["ywp_user_item"] = items.ToString();
        if (youkaiChanged)
        {
            patch["ywp_user_youkai"] = youkai.ToString();
            patch["ywp_user_youkai_skill"] = skills.ToString();
            patch["ywp_user_youkai_bonus_effect"] = bonuses.ToString();
            patch["ywp_user_dictionary"] = dictionary.ToString();
            patch["ywp_user_mission"] = missions.ToString();
        }
        if (iconsChanged) patch["ywp_user_player_icon"] = icons.ToString();
        if (titlesChanged) patch["ywp_user_player_title"] = titles.ToString();
        return patch;
    }
}
