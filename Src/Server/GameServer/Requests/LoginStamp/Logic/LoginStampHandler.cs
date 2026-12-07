using Newtonsoft.Json;
using Puniemu.Src.DataManager.Logic;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.LoginStamp.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.UserDataManager;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.LoginStamp.Logic
{
    public class LoginStampHandler
    {
        private const int DailyResetHourInFrance = 19;
        private static readonly TimeZoneInfo FranceTimeZone = ResolveFranceTimeZone();
        // The current APK's stamp renderer supports reward types 1..13,
        // without profile plates. This display-only item uses the plate's
        // original thumbnail; claiming it unlocks the plate, not an inventory item.
        private const int SpookilliaPlateDisplayItemId = 90058;
        private const int SpookilliaPlateId = 91;

        private readonly record struct LoginStampSchedule(
            DateTimeOffset CurrentWindowStartUtc,
            DateTimeOffset NextResetUtc,
            DateTimeOffset NowInFrance);

        private static TimeZoneInfo ResolveFranceTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
            }
        }

        private static LoginStampSchedule GetLoginStampSchedule(DateTimeOffset nowUtc)
        {
            DateTimeOffset nowInFrance = TimeZoneInfo.ConvertTime(nowUtc, FranceTimeZone);
            DateTime resetTodayInFrance = new(
                nowInFrance.Year,
                nowInFrance.Month,
                nowInFrance.Day,
                DailyResetHourInFrance,
                0,
                0,
                DateTimeKind.Unspecified);

            DateTime currentWindowStartInFrance = nowInFrance.TimeOfDay >= TimeSpan.FromHours(DailyResetHourInFrance)
                ? resetTodayInFrance
                : resetTodayInFrance.AddDays(-1);
            DateTime nextResetInFrance = currentWindowStartInFrance.AddDays(1);

            return new LoginStampSchedule(
                new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(currentWindowStartInFrance, FranceTimeZone)),
                new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(nextResetInFrance, FranceTimeZone)),
                nowInFrance);
        }

        private static int PickStampId(TableParser.Logic.TableParser loginStamp, Random random)
        {
            int[] stampIds = loginStamp.Table
                .Select(row => int.TryParse(row.ElementAtOrDefault(0), out int stampId) ? stampId : 0)
                .Where(stampId => stampId > 0)
                .Distinct()
                .ToArray();

            return stampIds.Length == 0 ? 1 : stampIds[random.Next(stampIds.Length)];
        }

        private static int GetStampDayCount(TableParser.Logic.TableParser loginStamp, int stampId)
        {
            string[]? stamp = loginStamp.Table.FirstOrDefault(row =>
                int.TryParse(row.ElementAtOrDefault(0), out int rowStampId) && rowStampId == stampId);

            return stamp != null && int.TryParse(stamp.ElementAtOrDefault(2), out int dayCount)
                ? Math.Max(dayCount, 1)
                : 1;
        }

        private static string FormatRemainingTime(TimeSpan remaining)
        {
            long totalHours = Math.Max(0, (long)remaining.TotalHours);
            return $"{totalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
        }

        //randomly choose stamp for avoiding need to edit it manually
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Request.EnableBuffering();
            var readResult = await ctx.Request.BodyReader.ReadAsync();
            var encRequest = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
            ctx.Request.BodyReader.AdvanceTo(readResult.Buffer.End);
            var requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(encRequest);
            var deserialized = JsonConvert.DeserializeObject<LoginStampRequest>(requestJsonString!);
            await using var accountLock = await BattleSessionManager.AcquireAsync(deserialized.Level5UserID);
            ctx.Response.ContentType = "application/json";
            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserID, "ywp_user_data");
            List<string> LOGIN_STAMP_TABLES = new();

            var res = new LoginStampResponse();

            var userBonus = new TableParser<YwpUserYoukaiBonusEffect>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_youkai_bonus_effect"));
            // used to define variable
            var playerIconTable = new TableParser.Logic.TableParser("");
            var userYoukaiTable = new TableParser<YwpUserYoukai>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "ywp_user_youkai")!);
            var userYoukaiSkillTable = new TableParser<YwpUserYoukaiSkill>(await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "ywp_user_youkai_skill")!);
            var dictionaryYoukaiTable = new TableParser.Logic.TableParser("");

            var inbox = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<List<PresentBoxList>>(deserialized.Level5UserID, "ywp_user_present_box_list");

            var LoginStamp = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager!.GamedataCache["ywp_mst_login_stamp"]!)!["tableData"]);
            var LoginStampReward = new TableParser.Logic.TableParser(JsonConvert.DeserializeObject<Dictionary<string, string>>(DataManager.Logic.DataManager.GameDataManager!.GamedataCache["ywp_mst_login_stamp_reward"]!)!["tableData"]);

            var LoginUserStamp = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "login_stamp");
            var LoginUserStampTable = new TableParser.Logic.TableParser(LoginUserStamp!);
            if (LoginUserStampTable.Table.Count == 0) LoginUserStampTable.Table.Add(new[] { "0", "0", "0" });

            // random when choosing new stamp
            Random random = Random.Shared;

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            LoginStampSchedule schedule = GetLoginStampSchedule(nowUtc);
            long nowUnix = nowUtc.ToUnixTimeSeconds();
            long currentWindowStartUnix = schedule.CurrentWindowStartUtc.ToUnixTimeSeconds();

            // if walk == 1, it means the login stamp has been updated
            var walk = 0;

            // add new stamp is not defined already
            if (LoginUserStampTable.Table[0][0] == "0" || LoginUserStampTable.Table[0][1] == "0" || LoginUserStampTable.Table[0][2] == "0")
            {
                int number = PickStampId(LoginStamp, random);
                LoginUserStampTable.Table[0][0] = nowUnix.ToString();
                LoginUserStampTable.Table[0][1] = number.ToString();
                LoginUserStampTable.Table[0][2] = "1";
                walk = 1;
            }
            int day = int.Parse(LoginUserStampTable.Table[0][2]);
            var StampId = int.Parse(LoginUserStampTable.Table[0][1]);

            long lastStampUnix = long.TryParse(LoginUserStampTable.Table[0][0], out long parsedLastStampUnix)
                ? parsedLastStampUnix
                : 0;

            // A Login Stamp day changes every day at 19:00 in France. Comparing
            // against the beginning of the current window also handles daylight
            // saving time without making players wait 23 or 25 hours.
            if (walk == 0 && lastStampUnix < currentWindowStartUnix)
            {
                await MissionManager.UpdateProgress(deserialized.Level5UserID, GameServer.DataClasses.Mission.MissionType.TotalLoginDays, 1);
                walk = 1;
                LoginUserStampTable.Table[0][0] = nowUnix.ToString();

                if (day >= GetStampDayCount(LoginStamp, StampId))
                {
                    StampId = PickStampId(LoginStamp, random);
                    LoginUserStampTable.Table[0][1] = StampId.ToString();
                    day = 1;
                }
                else
                {
                    day += 1;
                }

                LoginUserStampTable.Table[0][2] = day.ToString();
            }

            TimeSpan remainingUntilNextStamp = schedule.NextResetUtc - nowUtc;
            string remainingText = FormatRemainingTime(remainingUntilNextStamp);

            // set ywp_mst_login_stamp_reward
            var current_item_count = 0;
            var currentRewardId = 0;
            var currentRewardType = RewardType.None;
            res.LoginStampReward = new();
            foreach (string[] elements in LoginStampReward.Table)
            {
                if (int.Parse(elements[0]) == StampId)
                {
                    LoginStampReward entry = new LoginStampReward();
                    entry.StampId = StampId;
                    entry.RewardDayCnt = int.Parse(elements[1]);
                    entry.RewardItemType = (RewardType)int.Parse(elements[2]);
                    entry.RewardItemId = int.Parse(elements[3]);
                    entry.RewardItemCnt = int.Parse(elements[4]);
                    if (entry.RewardDayCnt == day)
                    {
                        current_item_count = entry.RewardItemCnt;
                        currentRewardId = entry.RewardItemId;
                        currentRewardType = entry.RewardItemType;
                    }
                    res.LoginStampReward.Add(entry);
                }
            }

            // set ywp_mst_login_stamp
            res.LoginStampRes = new();
            foreach (string[] elements in LoginStamp.Table)
            {
                if (int.Parse(elements[0]) == StampId)
                {
                    LoginStampType entry = new LoginStampType();
                    entry.StampId = StampId;
                    if (elements[8] != "null")
                    {
                        entry.CautionResName = elements[8];
                    }
                    entry.FooterResName = elements[7];
                    entry.Description = elements[1];
                    entry.TitleResName = elements[5];
                    entry.MainResName = elements[4];
                    entry.HeaderResName = elements[6];
                    res.LoginStampRes.Add(entry);
                }
            }

            // add won youkai, money, item... (in the future we might create a signle function to add item/youkai for the whole server)
            if (walk == 1)
            {
                if (currentRewardType == RewardType.Item)
                {
                    if (currentRewardId == SpookilliaPlateDisplayItemId)
                    {
                        var ownedPlates = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized.Level5UserID, "ywp_user_player_plate");
                        // Profile cosmetics use the same one-column ownership
                        // format. AddIcon appends only when the ID is absent.
                        var plates = PlayerIconManager.AddIcon(new TableParser.Logic.TableParser(ownedPlates ?? ""), SpookilliaPlateId);
                        await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_player_plate", plates.ToString());
                        LOGIN_STAMP_TABLES.Add("ywp_user_player_plate");
                    }
                    else
                    {
                        var itemsList = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "ywp_user_item");
                        var userItemTable = new TableParser<YwpUserItem>(itemsList!);
                        userItemTable = ItemManager.AddItem(userItemTable, currentRewardId, current_item_count);
                        await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_item", userItemTable.ToString());
                        LOGIN_STAMP_TABLES.Add("ywp_user_item");
                    }
                    res.ItemPopupResult = new();
                    res.ItemPopupResult.IsLimitOver = 0;
                    res.ItemPopupResult.Count = current_item_count;
                    res.ItemPopupResult.ItemId = currentRewardId;
                }
                if (currentRewardType == RewardType.Yokai)
                {
                    var dictionaryYoukai = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "ywp_user_dictionary");
                    dictionaryYoukaiTable = DictionaryManager.EditDictionary(new TableParser.Logic.TableParser(dictionaryYoukai!), currentRewardId, false, true);
                    await YoukaiManager.AddYoukai(userYoukaiTable, currentRewardId, userYoukaiSkillTable, userBonus, deserialized.Level5UserID);
                    res.YoukaiPopupResult = new(currentRewardId, userYoukaiTable, userYoukaiSkillTable);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_dictionary", dictionaryYoukaiTable.ToString());
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_youkai", userYoukaiTable.ToString());
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_youkai_skill", userYoukaiSkillTable!.ToString());
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_youkai_bonus_effect", userBonus!.ToString());
                    LOGIN_STAMP_TABLES.Add("ywp_user_youkai");
                    LOGIN_STAMP_TABLES.Add("ywp_user_dictionary");
                    LOGIN_STAMP_TABLES.Add("ywp_user_youkai_skill");
                    LOGIN_STAMP_TABLES.Add("ywp_user_youkai_bonus_effect");
                }
                if (currentRewardType == RewardType.YMoney)
                {
                    userData!.YMoney += current_item_count;
                }
                if (currentRewardType == RewardType.Hitodama)
                {
                    userData!.Hitodama += current_item_count;
                }
                if (currentRewardType == RewardType.Icon)
                {
                    var playerIcon = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(deserialized!.Level5UserID!, "ywp_user_player_icon");
                    playerIconTable = PlayerIconManager.AddIcon(new TableParser.Logic.TableParser(playerIcon!), (int)currentRewardId);
                    
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "ywp_user_player_icon", playerIconTable.ToString());
                    LOGIN_STAMP_TABLES.Add("ywp_user_player_icon");
                }
            }
            res.UserLoginStamp = new();
            UserLoginStamp entry_res = new();
            entry_res.UserId = userData!.UserID;
            entry_res.StampId = StampId;
            entry_res.LoginDayCnt = day;
            entry_res.IsStep = walk;
            res.UserLoginStamp.Add(entry_res);
            res.StampDt = schedule.NowInFrance.ToString("yyyy-MM-dd");
            res.NextStampDt = schedule.NextResetUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            res.NextStampUnixTime = schedule.NextResetUtc.ToUnixTimeSeconds();
            res.LoginStampRemainingSec = Math.Max(0, (long)Math.Ceiling(remainingUntilNextStamp.TotalSeconds));
            res.LoginStampRemainingText = remainingText;

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserID, "ywp_user_data", userData);
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized!.Level5UserID!, "login_stamp", LoginUserStampTable.ToString());
            res.UserData = userData;
            var resdict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res));
            // actually it's not const but we use this to dont send youkai, item, dictionary... tables if not modified
            await GeneralUtils.AddTablesToResponse(LOGIN_STAMP_TABLES.Distinct().ToArray(), resdict!, true, deserialized!.Level5UserID!);
            var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(resdict));
            ctx.Response.Headers.ContentType = "application/json";
            await ctx.Response.WriteAsync(encryptedRes);
        }
    }
}
