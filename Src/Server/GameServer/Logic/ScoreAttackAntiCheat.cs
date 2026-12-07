using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.Requests.GameEndScoreAttack.DataClasses;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Puniemu.Src.Server.GameServer.Logic
{
    /// <summary>
    /// Server-side verifier for Score Attack submissions. The original client
    /// sends a GZip/Base64 scoreLog containing every damage event. Replaying
    /// that log prevents a player from changing only the final score in memory.
    /// </summary>
    public static class ScoreAttackAntiCheat
    {
        private const int MaximumAuditEntries = 50;
        private const int MaximumEncodedLogLength = 4 * 1024 * 1024;
        private const int MaximumDecodedLogLength = 4 * 1024 * 1024;
        private const int MaximumScoreLogEntries = 100_000;
        private const string AuditTable = "server_score_attack_anticheat";

        // These are the coefficients sent by gameStartScoreAttack.nhn. The
        // formula below mirrors PuzzleScene::damageToEnemyData in libSGF.so.
        private const float AddScoreCorrectA = 18.406f;
        private const float AddScoreCorrectB = 0.0741f;
        private const float ComboCorrectA = 0.016f;
        private const float ComboCorrectB = 0.9973f;
        private const float FeverCorrectA = 0.1f;
        private const float FeverCorrectB = 0.1f;

        // Rankings no longer use an arbitrary ceiling. Validity is established
        // when the run is submitted, by replaying its scoreLog.
        public static bool IsAcceptedStoredScore(long score) =>
            score >= 0;

        public static bool TryValidateSubmission(
            GameEndScoreAttackRequest request,
            out long verifiedScore,
            out string rejectionReason)
        {
            verifiedScore = 0;

            if (request.Score < 0)
            {
                rejectionReason = "negative score";
                return false;
            }

            if (request.DamageTotal < 0 ||
                request.ComboMax < 0 ||
                request.EraseNumTotal < 0 ||
                request.EraseSizeMax < 0 ||
                request.FeverTimeNum < 0 ||
                request.SkillNumTotal < 0 ||
                request.BonusBlockNum < 0 ||
                request.RecvDamageTotal < 0 ||
                request.RemainHp < 0)
            {
                rejectionReason = "negative battle statistic";
                return false;
            }

            if (request.UserYoukaiResultList.Any(result =>
                    result.DamageMax < 0 ||
                    result.DamageTotal < 0 ||
                    result.RecoveryActual < 0 ||
                    result.RecoveryMax < 0 ||
                    result.SSkillUseNum < 0 ||
                    result.SkillUseNum < 0))
            {
                rejectionReason = "negative Yo-kai battle statistic";
                return false;
            }

            if (request.Score == 0 && string.IsNullOrWhiteSpace(request.ScoreLog))
            {
                rejectionReason = string.Empty;
                return true;
            }

            if (!TryDecodeScoreLog(
                    request.ScoreLog,
                    out List<ScoreLogEntry> entries,
                    out rejectionReason,
                    ignoreZeroDamage: true))
            {
                return false;
            }

            long loggedDamage = 0;
            long calculatedScore = 0;
            try
            {
                foreach (ScoreLogEntry entry in entries)
                {
                    loggedDamage = checked(loggedDamage + entry.Damage);
                    calculatedScore = checked(
                        calculatedScore + CalculateEntryScore(entry));
                }
            }
            catch (OverflowException)
            {
                rejectionReason = "scoreLog arithmetic overflow";
                return false;
            }

            // The per-Yo-kai result list deliberately excludes damage caused
            // by some bonus blocks and battle effects. The authoritative
            // aggregate is therefore scoreLog versus damageTotal; requiring
            // the per-Yo-kai sum to match rejects legitimate battles.
            if (loggedDamage != request.DamageTotal)
            {
                rejectionReason =
                    $"damage mismatch (log={loggedDamage}, " +
                    $"request={request.DamageTotal})";
                return false;
            }

            if (entries.Count == 0 && request.Score > 0)
            {
                rejectionReason = "positive score without any damaging scoreLog entry";
                return false;
            }

            // The native client applies a few deductions that are not present
            // in scoreLog (observed on real Wib Wob runs). Consequently our
            // replay is an upper bound, not an exact score: legitimate client
            // scores are commonly 0.5% to 6% below calculatedScore. Requiring
            // equality made every such run finish with Score 0.
            //
            // A forged score above the replayed maximum is still rejected.
            // The small per-entry allowance only covers ARM/.NET float
            // rounding and cannot turn a normal run into an extreme score.
            long roundingTolerance = Math.Max(2L, entries.Count);
            long maximumAllowedScore = calculatedScore >
                long.MaxValue - roundingTolerance
                ? long.MaxValue
                : calculatedScore + roundingTolerance;
            if (request.Score > maximumAllowedScore)
            {
                rejectionReason =
                    $"score exceeds scoreLog maximum (submitted={request.Score}, " +
                    $"maximum={maximumAllowedScore}, replayed={calculatedScore})";
                return false;
            }

            // Store the client value after it has been proven. This preserves
            // exact parity with the result screen while rejecting memory edits.
            verifiedScore = request.Score;

            rejectionReason = string.Empty;
            return true;
        }

        internal static bool TryDecodeScoreLog(
            string? encodedLog,
            out List<ScoreLogEntry> entries,
            out string rejectionReason,
            bool ignoreZeroDamage = false)
        {
            entries = [];
            if (string.IsNullOrWhiteSpace(encodedLog))
            {
                rejectionReason = "missing scoreLog";
                return false;
            }

            if (encodedLog.Length > MaximumEncodedLogLength)
            {
                rejectionReason = "scoreLog is too large";
                return false;
            }

            try
            {
                string normalized = encodedLog.Trim()
                    .Replace('-', '+')
                    .Replace('_', '/');
                normalized = normalized.PadRight(
                    normalized.Length + ((4 - normalized.Length % 4) % 4),
                    '=');

                byte[] compressed = Convert.FromBase64String(normalized);
                using var compressedStream = new MemoryStream(compressed);
                using var gzip = new GZipStream(
                    compressedStream,
                    CompressionMode.Decompress);
                using var decodedStream = new MemoryStream();
                byte[] buffer = new byte[8192];
                int decodedLength = 0;
                while (true)
                {
                    int read = gzip.Read(buffer, 0, buffer.Length);
                    if (read == 0)
                    {
                        break;
                    }

                    decodedLength += read;
                    if (decodedLength > MaximumDecodedLogLength)
                    {
                        rejectionReason = "decoded scoreLog is too large";
                        return false;
                    }
                    decodedStream.Write(buffer, 0, read);
                }

                string decoded = new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false,
                    throwOnInvalidBytes: true).GetString(
                        decodedStream.ToArray());
                string[] rawEntries = decoded.Split(
                    '*',
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);
                if (rawEntries.Length == 0 ||
                    rawEntries.Length > MaximumScoreLogEntries)
                {
                    rejectionReason = "scoreLog has an invalid entry count";
                    return false;
                }

                for (int entryIndex = 0; entryIndex < rawEntries.Length;
                    entryIndex++)
                {
                    string rawEntry = rawEntries[entryIndex];
                    string[] fields = rawEntry.Split('|');
                    if (fields.Length != 5 ||
                        !long.TryParse(
                            fields[0],
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out long youkaiId) ||
                        !int.TryParse(
                            fields[1],
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int damage) ||
                        !int.TryParse(
                            fields[2],
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int feverCount) ||
                        !int.TryParse(
                            fields[3],
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int combo) ||
                        !float.TryParse(
                            fields[4],
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out float skillRatio))
                    {
                        rejectionReason = "malformed scoreLog entry";
                        return false;
                    }

                    // libSGF records 0 as the source ID for damage not tied to
                    // a specific Yo-kai (for example some bonus effects), and
                    // the score-assist ratio starts at 0.0 when no assist is
                    // active. Both values are legitimate native output.
                    if (youkaiId < 0 || damage < 0 || (damage == 0 && !ignoreZeroDamage) || feverCount < 0 ||
                        combo <= 0 || !float.IsFinite(skillRatio) ||
                        skillRatio < 0f || skillRatio > 100f)
                    {
                        rejectionReason =
                            $"invalid value in scoreLog entry {entryIndex} " +
                            $"(youkaiId={youkaiId}, damage={damage}, " +
                            $"fever={feverCount}, combo={combo}, " +
                            $"assist={skillRatio.ToString(CultureInfo.InvariantCulture)})";
                        return false;
                    }

                    // Score Attack can report a real attack that dealt zero
                    // damage. Do not count it as a scoring entry or grant it any
                    // rounding tolerance, but keep the raw log limits above.
                    if (damage == 0)
                        continue;

                    entries.Add(new ScoreLogEntry(
                        youkaiId,
                        damage,
                        feverCount,
                        combo,
                        skillRatio));
                }

                rejectionReason = string.Empty;
                return true;
            }
            catch (Exception exception) when (
                exception is FormatException or InvalidDataException or
                DecoderFallbackException or IOException)
            {
                rejectionReason = "invalid scoreLog encoding";
                return false;
            }
        }

        private static long CalculateEntryScore(ScoreLogEntry entry)
        {
            float comboRatio =
                ComboCorrectA * MathF.Log(entry.Combo) + ComboCorrectB;
            float feverRatio = entry.FeverCount > 0
                ? FeverCorrectA * entry.FeverCount + FeverCorrectB
                : 0f;
            float addScoreRatio = AddScoreCorrectA *
                MathF.Pow(entry.Damage, AddScoreCorrectB);
            float score = addScoreRatio *
                (comboRatio + feverRatio + entry.SkillRatio) *
                entry.Damage;

            if (!float.IsFinite(score) || score < 0f || score > long.MaxValue)
            {
                throw new OverflowException();
            }

            return checked((long)MathF.Ceiling(score));
        }

        public static async Task RecordRejectedSubmissionAsync(
            string gdkey,
            YwpUserData userData,
            GameEndScoreAttackRequest request,
            long finalScore,
            string reason)
        {
            Console.WriteLine(
                "[ScoreAttackAntiCheat] REJECTED " +
                $"gdkey={gdkey}, characterId={userData.CharacterID}, " +
                $"playerName={userData.PlayerName}, score={request.Score}, " +
                $"finalScore={finalScore}, reason={reason}");

            try
            {
                List<ScoreAttackRejectedSubmission> audit =
                    await UserDataManager.Logic.UserDataManager
                        .GetYwpUserAsync<List<ScoreAttackRejectedSubmission>>(
                            gdkey,
                            AuditTable) ?? [];

                audit.Add(new ScoreAttackRejectedSubmission
                {
                    RejectedAtUnixMs =
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    RequestId = request.RequestId ?? string.Empty,
                    PlayerName = userData.PlayerName,
                    CharacterId = userData.CharacterID,
                    SubmittedScore = request.Score,
                    FinalScore = finalScore,
                    DamageTotal = request.DamageTotal,
                    ComboMax = request.ComboMax,
                    EraseNumTotal = request.EraseNumTotal,
                    Reason = reason,
                });

                if (audit.Count > MaximumAuditEntries)
                {
                    audit = audit
                        .OrderByDescending(entry => entry.RejectedAtUnixMs)
                        .Take(MaximumAuditEntries)
                        .OrderBy(entry => entry.RejectedAtUnixMs)
                        .ToList();
                }

                await UserDataManager.Logic.UserDataManager.SetYwpUserAsync(
                    gdkey,
                    AuditTable,
                    audit);
            }
            catch (Exception exception)
            {
                Console.WriteLine(
                    "[ScoreAttackAntiCheat] Could not persist audit entry " +
                    $"for {gdkey}: {exception.Message}");
            }
        }

        private sealed class ScoreAttackRejectedSubmission
        {
            [JsonProperty("rejectedAtUnixMs")]
            public long RejectedAtUnixMs { get; set; }

            [JsonProperty("requestId")]
            public string RequestId { get; set; } = string.Empty;

            [JsonProperty("playerName")]
            public string PlayerName { get; set; } = string.Empty;

            [JsonProperty("characterId")]
            public string CharacterId { get; set; } = string.Empty;

            [JsonProperty("submittedScore")]
            public long SubmittedScore { get; set; }

            [JsonProperty("finalScore")]
            public long FinalScore { get; set; }

            [JsonProperty("damageTotal")]
            public int DamageTotal { get; set; }

            [JsonProperty("comboMax")]
            public int ComboMax { get; set; }

            [JsonProperty("eraseNumTotal")]
            public int EraseNumTotal { get; set; }

            [JsonProperty("reason")]
            public string Reason { get; set; } = string.Empty;
        }

        internal readonly record struct ScoreLogEntry(
            long YoukaiId,
            int Damage,
            int FeverCount,
            int Combo,
            float SkillRatio);
    }
}
