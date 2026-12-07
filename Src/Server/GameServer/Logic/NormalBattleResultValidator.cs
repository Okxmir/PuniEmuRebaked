using Puniemu.Src.Server.GameServer.Requests.GameEnd.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class NormalBattleResultValidator
{
    // Temporarily paused at the operator's request: native telemetry rejects
    // legitimate players. Keep the verifier available for later reactivation.
    public static bool EnforcementEnabled { get; } = false;

    // Normal-mode coefficients from ywp_mst_game_const, distinct from Score Attack.
    // This is a consistency check on native telemetry, not proof of execution on an unmodified client.
    public static bool TryValidate(GameEndRequest request, IReadOnlyCollection<long> team, long startedAtUnixMs, bool victory, out string reason)
    {
        reason = "invalid battle statistics";
        if (request.Score < 0 || request.Score > int.MaxValue - 10000 || request.DamageTotal < 0 ||
            request.ComboMax < 0 || request.FeverTimeNum < 0 || request.ClearTimeSec < 0 || request.ClearTimeLongSec < 0 ||
            request.BonusBlockNum < 0 || request.EraseNumTotal < 0 || request.EraseSizeMax < 0 ||
            request.RecivedDamageTotal < 0 || request.ResultYoukaiHP < 0 || request.CheatFlg != 0)
            return false;
        var results = request.UserYoukaiResultList;
        if (results == null || results.Count > 5 || ((victory || request.Score > 0 || request.DamageTotal > 0) && results.Count == 0) || results.Select(x => x.YoukaiId).Distinct().Count() != results.Count ||
            results.Any(x => !team.Contains(x.YoukaiId) || x.DamageTotal < 0 || x.DamageMax < 0 ||
                x.SkillUseNum < 0 || x.SSkillUseNum < 0 || x.RecoveryActual < 0 || x.RecoveryMax < 0))
        { reason = "result team does not match the started battle"; return false; }

        long elapsedSeconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startedAtUnixMs) / 1000;
        if (startedAtUnixMs <= 0 || elapsedSeconds < 0 || request.ClearTimeSec > elapsedSeconds + 10)
        { reason = "invalid server battle duration"; return false; }

        if (!victory && request.Score == 0 && request.DamageTotal == 0 && string.IsNullOrWhiteSpace(request.ScoreLog))
        { reason = ""; return true; }
        if (!ScoreAttackAntiCheat.TryDecodeScoreLog(request.ScoreLog, out var entries, out reason))
            return false;
        // Native incrementCombo saves comboMax before incrementing the running
        // combo; damageToEnemyData then logs the incremented value. A legitimate
        // damage entry can therefore be exactly comboMax + 1 (x86 and ARM32).
        // Use long arithmetic so the compatibility allowance cannot overflow.
        long maximumLoggedCombo = (long)request.ComboMax + 1;
        long totalDamage = 0, maximumScore = 0;
        try
        {
            foreach (var entry in entries)
            {
                if (entry.YoukaiId != 0 && !team.Contains(entry.YoukaiId))
                { reason = $"scoreLog source is outside the started team (youkaiId={entry.YoukaiId})"; return false; }
                if (entry.Combo > maximumLoggedCombo)
                { reason = $"scoreLog combo exceeds native bound (logged={entry.Combo}, comboMax={request.ComboMax}, allowed={maximumLoggedCombo})"; return false; }
                if (entry.FeverCount > request.FeverTimeNum)
                { reason = $"scoreLog fever exceeds battle count (logged={entry.FeverCount}, feverTimeNum={request.FeverTimeNum})"; return false; }
                totalDamage = checked(totalDamage + entry.Damage);
                float combo = 0.0518f * MathF.Log(entry.Combo) + 0.9955f;
                float fever = entry.FeverCount > 0 ? 0.1f * entry.FeverCount + 0.1f : 0;
                float score = 11.223f * MathF.Pow(entry.Damage, 0.0477f) * (combo + fever + entry.SkillRatio) * entry.Damage;
                if (!float.IsFinite(score) || score < 0 || score >= long.MaxValue) throw new OverflowException();
                maximumScore = checked(maximumScore + (long)MathF.Ceiling(score));
            }
            maximumScore = checked(maximumScore + Math.Max(2, entries.Count));
        }
        catch (OverflowException) { reason = "scoreLog arithmetic overflow"; return false; }
        if (totalDamage != request.DamageTotal)
        { reason = "damage does not match scoreLog"; return false; }
        if (request.Score > maximumScore)
        { reason = "score exceeds replayed normal scoreLog"; return false; }
        reason = "";
        return true;
    }
}
