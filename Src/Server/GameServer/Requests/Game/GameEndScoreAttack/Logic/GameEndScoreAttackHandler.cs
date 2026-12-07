using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.Logic;
using Puniemu.Src.Server.GameServer.Requests.GameEndScoreAttack.DataClasses;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using Puniemu.Src.Utils.GeneralUtils;
using System.Buffers;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Requests.GameEndScoreAttack.Logic
{
    public static class GameEndScoreAttackHandler
    {
        public static async Task HandleAsync(HttpContext ctx)
        {
            ctx.Response.ContentType = "application/json";
            ctx.Request.EnableBuffering();
            var buffer = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(buffer);
            buffer.Seek(0, SeekOrigin.Begin);

            string? requestJsonString;
            using (var reader = new StreamReader(buffer, Encoding.UTF8))
            {
                var readResult = await reader.ReadToEndAsync();
                requestJsonString = NHNCrypt.Logic.NHNCrypt.DecryptRequest(readResult);
            }

            GameEndScoreAttackRequest? deserialized;
            try
            {
                deserialized =
                    JsonConvert.DeserializeObject<GameEndScoreAttackRequest>(
                        requestJsonString!);
            }
            catch (JsonException exception)
            {
                Console.WriteLine(
                    "[ScoreAttackAntiCheat] Rejected malformed result: " +
                    exception.Message);
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }
            if (deserialized == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            if (string.IsNullOrWhiteSpace(deserialized.Level5UserId) ||
                string.IsNullOrWhiteSpace(deserialized.RequestId))
            {
                var errSession = new MsgBoxResponse("This session is invalid", "INVALID SESSION");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }

            await using var battleSession =
                await BattleSessionManager.AcquireAsync(deserialized.Level5UserId);
            if (battleSession.TryGetCompletedResponse(
                    deserialized.RequestId, out string completedResponseJson))
            {
                await ctx.Response.WriteAsync(
                    NHNCrypt.Logic.NHNCrypt.EncryptResponse(completedResponseJson));
                return;
            }

            // Vérifier la session
            bool isRegisteredSession = battleSession.IsActive(
                deserialized.RequestId,
                BattleSessionManager.ScoreAttackBattle);
            if (!isRegisteredSession)
            {
                var errSession = new MsgBoxResponse("This session is invalid", "INVALID SESSION");
                await ctx.Response.WriteAsync(NHNCrypt.Logic.NHNCrypt.EncryptResponse(JsonConvert.SerializeObject(errSession)));
                return;
            }

            var userData = await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<YwpUserData>(deserialized.Level5UserId!, "ywp_user_data");
            if (userData == null)
            {
                await GeneralUtils.SendBadRequest(ctx);
                return;
            }

            await ScoreAttackSeasonManager.EnsureCurrentPeriodAsync(
                deserialized.Level5UserId!);

            using var globuleEdit = GlobalGlobuleEvent.Enabled ? new Puniemu.Src.UserDataManager.Logic.AccountTableEdit(
                await UserDataManager.Logic.UserDataManager.GetAccountFromGdkeyAsync(deserialized.Level5UserId!)) : null;

            var selectedItemIds = string.IsNullOrWhiteSpace(
                deserialized.RequestId)
                ? []
                : await UserDataManager.Logic.UserDataManager
                    .GetYwpUserAsync<List<int>>(
                        deserialized.Level5UserId!,
                        $"sa_items_{deserialized.RequestId}") ?? [];
            long submittedScore = deserialized.Score;
            bool validSubmission = ScoreAttackAntiCheat.TryValidateSubmission(
                    deserialized,
                    out long verifiedBaseScore,
                    out string rejectionReason);
            if (!validSubmission)
            {
                await ScoreAttackAntiCheat.RecordRejectedSubmissionAsync(
                    deserialized.Level5UserId!,
                    userData,
                    deserialized,
                    deserialized.Score,
                    rejectionReason);

                // Finish the battle normally so the original APK does not
                // crash, but do not grant score, ranking, mission or Y-money
                // progress from a forged result.
                deserialized.Score = 0;
                verifiedBaseScore = 0;
            }
            else
            {
                deserialized.Score = verifiedBaseScore;
            }

            // Apply the passive only after validating the native score log,
            // using the team saved at battle start rather than a submitted deck.
            if (GlobalGlobuleEvent.Enabled && validSubmission)
            {
                var team = battleSession.GetScoreAttackTeamYoukaiIds(deserialized.RequestId);
                var bonuses = await GlobalGlobuleCombat.ReconcileAsync(deserialized.Level5UserId!);
                verifiedBaseScore = GlobalGlobuleCombat.ApplyScore(verifiedBaseScore, team, bonuses);
            }

            long itemScoreBonus = selectedItemIds.Contains(40001)
                ? verifiedBaseScore / 10
                : 0L;
            long finalScore = checked(verifiedBaseScore + itemScoreBonus);

            var res = new GameEndScoreAttackResponse();

            // Calculer les données de résultat du score attack
            // Never echo a forged client value back to the result screen.
            // A valid run includes the server-side passive bonus; a rejected
            // run remains zero and cannot feed rewards or ranking.
            res.UserGameResultData.Score = verifiedBaseScore;
            res.UserGameResultData.ItemScoreBonus =
                (int)Math.Clamp(itemScoreBonus, 0, int.MaxValue);
            res.UserGameResultData.ItemScoreBonusPctg =
                itemScoreBonus > 0 ? 10 : 0;
            res.UserGameResultData.Exp = Math.Min(finalScore / 400, 500);
            res.UserGameResultData.Money = Math.Min(finalScore / 2000, 100);




            // Edit the all-time best score. Some old saves have a missing or
            // truncated history table, so repair it from the normal default
            // before accessing the Score Attack columns (21/22).
            var histTotalRaw =
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Level5UserId!, "ywp_user_hist_total");
            var hist_total = CreateHistoryTable(
                histTotalRaw,
                "ywp_user_hist_total_def",
                minimumRows: 1,
                minimumColumns: 23);
            long.TryParse(hist_total.Table[0][22], out var total_bestScore);
            bool isNewRecord = false;
            if (finalScore > total_bestScore)
            {
                isNewRecord = true;
                hist_total.Table[0][22] = finalScore.ToString();
                hist_total.Table[0][21] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                total_bestScore = finalScore;
            }
            res.UserGameResultData.TotalHighScore = total_bestScore;

            // Edit weekly best score. Row 3 is the Score Attack history row.
            var histWeeklyRaw =
                await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                    deserialized.Level5UserId!, "ywp_user_hist_puzzle_weekly");
            var hist_weekly = CreateHistoryTable(
                histWeeklyRaw,
                "ywp_user_hist_puzzle_weekly_def",
                minimumRows: 4,
                minimumColumns: 2);
            long.TryParse(hist_weekly.Table[3][0], out var weekly_bestScore);
            if (finalScore > weekly_bestScore)
            {
                hist_weekly.Table[3][0] = finalScore.ToString();
                weekly_bestScore = finalScore;
            }
            res.UserGameResultData.WeekHighScore = weekly_bestScore;

            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, "ywp_user_hist_puzzle_weekly", hist_weekly.ToString());
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, "ywp_user_hist_total", hist_total.ToString());

            // Score Attack missions are high-score milestones, not a sum of
            // every attempt. Keep the largest submitted score.
            try
            {
                await MissionManager.UpdateProgress(
                    deserialized.Level5UserId!,
                    MissionType.TotalScoreInScoreAttack,
                    (int)Math.Clamp(finalScore, 0, int.MaxValue),
                    replaceValue: true);
            }
            catch (Exception missionException)
            {
                // A malformed mission table must never invalidate a completed
                // Score Attack run.
                Console.WriteLine(
                    $"[GameEndScoreAttack] Mission update skipped for {deserialized.Level5UserId}: {missionException.Message}");
            }

            SelfRank selfRank;
            try
            {
                selfRank =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<SelfRank>(
                        deserialized.Level5UserId!, "ywp_user_self_rank") ??
                    new SelfRank(userData);
            }
            catch (Exception selfRankException)
            {
                Console.WriteLine(
                    $"[GameEndScoreAttack] Repairing self rank for {deserialized.Level5UserId}: {selfRankException.Message}");
                selfRank = new SelfRank(userData);
            }

            selfRank.UserId = string.IsNullOrWhiteSpace(selfRank.UserId)
                ? userData.UserID
                : selfRank.UserId;
            selfRank.RankStart = selfRank.RankStart <= 0 ? 1 : selfRank.RankStart;
            selfRank.Score = weekly_bestScore;
            selfRank.Rank = selfRank.Rank <= 0 ? 1 : selfRank.Rank;
            selfRank.GroupNo = selfRank.GroupNo <= 0 ? 1 : selfRank.GroupNo;
            selfRank.LeagueId = selfRank.LeagueId <= 0 ? 5 : selfRank.LeagueId;
            selfRank.RemainSec = ScoreAttackSeasonManager.GetRemainSeconds();
            await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                deserialized.Level5UserId!, "ywp_user_self_rank", selfRank);

            res.UserGameResultData.Rank = selfRank.Rank;
            res.UserGameResultData.GroupNo = selfRank.GroupNo;
            res.UserGameResultData.LeagueId = selfRank.LeagueId;

            try
            {

                // Marquer qu'il y a un nouveau score à traiter pour GetRanking
                var pendingScore = new Dictionary<string, object>
                {
                    ["score"] = finalScore,
                    ["best_score"] = total_bestScore,
                    ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["is_new_record"] = isNewRecord,
                    ["use_current_score"] = isNewRecord // Si c'est un nouveau record, on l'affiche dans le classement
                };
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, "ywp_pending_score", pendingScore);

                // Mettre à jour res.UserGameResultData
                res.UserGameResultData.ScoreUpdateFlg = isNewRecord ? 1 : 0;
                // Gestion des yokai utilisés (code existant)


                var userYoukai =
                    await UserDataManager.Logic.UserDataManager.GetYwpUserAsync<string>(
                        deserialized.Level5UserId!,
                        "ywp_user_youkai");
                var userYoukaiTable = new TableParser<YwpUserYoukai>(userYoukai!);
                var youkaiMstTable = new TableParser<YwpMstYoukai>(
                    DataManager.Logic.DataManager.GameDataManager
                        .GetTableStringFromJson("ywp_mst_youkai"));

                // Score Attack now uses the exact same EXP and level-lock path
                // as a normal battle. This prevents it from crossing gates at
                // levels 10, 20, 30, etc. while retaining its own EXP reward.
                foreach (var yokaiResult in deserialized.UserYoukaiResultList)
                {
                    int youkaiIndex = userYoukaiTable.Items.FindIndex(item =>
                        item.YoukaiId == yokaiResult.YoukaiId);
                    int masterIndex = MstYoukaiManager.GetYoukaiIndex(
                        youkaiMstTable,
                        yokaiResult.YoukaiId);
                    if (youkaiIndex == -1 || masterIndex == -1)
                    {
                        continue;
                    }

                    var ownedYoukai = userYoukaiTable.Items[youkaiIndex];
                    var masterYoukai = youkaiMstTable.Items[masterIndex];
                    var sharedResult = new UserYoukaiResultListRes(
                        ownedYoukai,
                        masterYoukai,
                        offerEvolution: false);
                    int expGain = Math.Clamp(
                        yokaiResult.DamageTotal / 10,
                        0,
                        200);

                    await MoneyExpManager.GiveYoukaiExp(
                        sharedResult,
                        ownedYoukai,
                        yokaiResult.YoukaiId,
                        expGain,
                        masterYoukai,
                        deserialized.Level5UserId!);

                    res.UserYoukaiResultList.Add(
                        ToScoreAttackResult(sharedResult));
                }

                // Ajouter l'argent et l'exp à l'utilisateur
                userData.YMoney += (int)res.UserGameResultData.Money;

                // Nettoyer le requestId et sauvegarder les données
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, "ywp_user_youkai", userYoukaiTable.ToString());
                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, "ywp_user_data", userData);

                // Nettoyer le compteur de continues pour ce score attack
                string scoreAttackKey = $"sa_continues_{deserialized.RequestId}";
                try
                {
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, scoreAttackKey, 0);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                        deserialized.Level5UserId!,
                        $"sa_items_{deserialized.RequestId}",
                        new List<int>());
                }
                catch
                {
                    // Ignorer si la clé n'existe pas
                }

                var resDict = JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(res));
                if (resDict == null)
                {
                    await GeneralUtils.SendBadRequest(ctx);
                    return;
                }

                // Tables requises pour le score attack end
                List<string> tables = new()
                {
                    "ywp_user_youkai",
                    "ywp_user_tutorial_list",
                    "ywp_user_youkai_bonus_effect",
                    "ywp_user_event",
                    "ywp_user_hist_youkai_daily",
                    "ywp_user_youkai_strong_skill",
                    "ywp_user_hist_youkai_total",
                    "ywp_user_hist_puzzle_weekly",
                    "ywp_user_league_rank",
                    "ywp_user_dictionary",
                    "ywp_user_map",
                    "ywp_user_hist_total",
                    "ywp_user_self_rank",
                    "ywp_user_hist_puzzle_daily",
                    "ywp_user_stage_relation_progress",
                    "ywp_user_youkai_skill",
                    "ywp_user_icon_budge",
                    "ywp_mst_event",
                    "ywp_user_stage",
                    "ywp_user_steal_progress",
                    "ywp_user_data",
                    "ywp_user_score_attack_reward",
                    "ywp_user_shop_item_unlock",
                    "ywp_user_event_ranking_reward",
                    "ywp_user_friend_star_rank",
                    "ywp_user_friend_rank",
                    "ywp_user_mission"
                };

                // Global rankings are assembled from all account saves.
                // Persist this run immediately so every player sees the new
                // weekly score, even after a server restart.
                if (globuleEdit == null)
                    await UserDataManager.Logic.UserDataManager.FlushAccountNowAsync(deserialized.Level5UserId!);
                else if (validSubmission)
                {
                    var progress = await GlobalGlobuleProgress.ReadAsync(deserialized.Level5UserId!);
                    var members = deserialized.UserYoukaiResultList ?? [];
                    progress.Add("scoreAttackAttempts", 1);
                    progress.Add("score", finalScore);
                    progress.Add("soultimates", deserialized.SkillNumTotal);
                    progress.Add("bonusBalls", deserialized.BonusBlockNum);
                    progress.Add("healing", members.Sum(member => (long)Math.Max(0, member.RecoveryActual)));
                    progress.Add("damage", deserialized.DamageTotal);
                    progress.Add("tanking", deserialized.RecvDamageTotal);
                    progress.Add("fever", deserialized.FeverTimeNum);
                    progress.Add("pops", deserialized.EraseNumTotal);
                    progress.Add("wibblekomaSoultimates", members.Where(member => member.YoukaiId == GlobalGlobuleCatalog.Punikoma)
                        .Sum(member => (long)Math.Max(0, member.SkillUseNum)));
                    if (members.Any(member => member.YoukaiId == GlobalGlobuleCatalog.MegaPuninyan))
                        progress.Counts["dekaBestScore"] = Math.Max(progress.Counts.GetValueOrDefault("dekaBestScore"), finalScore);
                    await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(deserialized.Level5UserId!, GlobalGlobuleProgress.Table, progress);
                }

                await GeneralUtils.AddTablesToResponse(tables, resDict!, true, deserialized.Level5UserId!);

                string responseJson = JsonConvert.SerializeObject(resDict);
                if (globuleEdit == null) await battleSession.CompleteAsync(deserialized.RequestId, responseJson);
                else await battleSession.CompleteDurableAsync(deserialized.RequestId, responseJson, globuleEdit);
                var encryptedRes = NHNCrypt.Logic.NHNCrypt.EncryptResponse(responseJson);
                await ctx.Response.WriteAsync(encryptedRes);

                Console.WriteLine($"[GameEndScoreAttack] User {deserialized.Level5UserId} finished score attack with score {finalScore} (verified base: {verifiedBaseScore}, submitted: {submittedScore}, best: {total_bestScore}, new record: {isNewRecord})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameEndScoreAttack] Error for user {deserialized.Level5UserId}: {ex}");
                await GeneralUtils.SendBadRequest(ctx);
            }
        }

        private static UserYoukaiScoreAttackResultRes ToScoreAttackResult(
            UserYoukaiResultListRes source)
        {
            return new UserYoukaiScoreAttackResultRes
            {
                HaveFlg = source.HaveFlg,
                IsMaxLevel = source.IsMaxLevel,
                IsLockLevel = source.IsLockLevel,
                YoukaiId = source.YoukaiId,
                CanEvolve = false,
                Before = ToScoreAttackExp(source.Before),
                After = ToScoreAttackExp(source.After),
            };
        }

        private static UserYoukaiScoreAttackResultExp ToScoreAttackExp(
            ExpInfo source)
        {
            return new UserYoukaiScoreAttackResultExp
            {
                Level = source.Level,
                Exp = source.Exp,
                ExpBar = new UserYoukaiScoreAttackResultExpBar
                {
                    Denominator = source.ExpBar.Denominator,
                    Numerator = source.ExpBar.Numerator,
                    Percentage = source.ExpBar.Percentage,
                },
            };
        }

        private static TableParser.Logic.TableParser CreateHistoryTable(
            string? currentValue,
            string defaultTableName,
            int minimumRows,
            int minimumColumns)
        {
            var table = new TableParser.Logic.TableParser(currentValue);
            if (table.Table.Count < minimumRows ||
                table.Table.Any(row => row.Length < minimumColumns))
            {
                var defaultValue = DataManager.Logic.DataManager.GameDataManager!
                    .GamedataCache[defaultTableName];
                table = new TableParser.Logic.TableParser(defaultValue);
            }

            while (table.Table.Count < minimumRows)
            {
                table.AddRow(Enumerable.Repeat("0", minimumColumns).ToArray());
            }

            for (int rowIndex = 0; rowIndex < table.Table.Count; rowIndex++)
            {
                if (table.Table[rowIndex].Length >= minimumColumns)
                {
                    continue;
                }

                table.Table[rowIndex] = table.Table[rowIndex]
                    .Concat(Enumerable.Repeat(
                        "0",
                        minimumColumns - table.Table[rowIndex].Length))
                    .ToArray();
            }

            return table;
        }
    }
}
