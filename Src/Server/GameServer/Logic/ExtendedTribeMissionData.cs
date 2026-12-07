using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.Server.GameServer.DataClasses.Mission.CustomMissionCfg;
using System.Collections.Concurrent;
using System.Globalization;

namespace Puniemu.Src.Server.GameServer.Logic;

/// <summary>
/// Adds normal missions that continue beyond the original master data.
/// These rows must be made available both to the client master table and to
/// the server mission config.
/// </summary>
public static class ExtendedTribeMissionData
{
    private const int FirstMissionId = 121001;
    private const int BossCount = 8;
    // The client resolves mission text from the physical, numerically sorted
    // master-table position. Inserting 121xxx rows between the original
    // 118xxx rows shifts every following label (Mysterious can appear as
    // Brave 9, for example). The extra version step also forces clients to
    // download the Normal mission master containing Betrayal.
    private const int MissionMasterVersionOffset = 8;
    public const int FirstExtendedScoreAttackMissionId = 100046;
    public const int LastExtendedScoreAttackMissionId = 100070;
    public const int FirstExtendedMedalliumMissionId = 107041;
    public const int LastExtendedMedalliumMissionId = 107054;

    private sealed record MedalliumMilestone(
        int Target,
        string RewardName,
        int RewardType,
        int RewardId,
        int RewardAmount,
        int SupplementalYMoney = 0);

    private static readonly MedalliumMilestone[] MedalliumMilestones =
    [
        new(270, "1500y", 3, 0, 1500),
        new(280, "Holy Exporb", 1, 20505, 2),
        new(290, "Mini Soul Secrets", 1, 29002, 3),
        new(300, "Five-Star Coin", 1, 25007, 1),
        new(310, "2000y", 3, 0, 2000),
        new(320, "Mystery Coin", 1, 25009, 1),
        new(330, "2500y", 3, 0, 2500),
        new(340, "Red Coin G", 1, 24009, 1),
        new(350, "Five-Star Coin", 1, 25007, 2),
        new(360, "3000y", 3, 0, 3000),
        new(370, "Holy Exporb", 1, 20505, 3),
        new(380, "Thrill Coin", 1, 25019, 4),
        new(390, "Soul Secrets", 1, 20703, 2),
        // The mission master supports one visible reward. The Special Coin
        // is shown by the client and the additional 5,000 Y-Money is granted
        // by both reward handlers.
        new(400, "Special Coin + 5000y", 1, 25008, 1, 5000),
    ];

    private sealed record BossChallenge(
        int StageId,
        string BossName,
        string Ordinal,
        int Reward);

    private static readonly string[] TribeNames =
    [
        "Brave",
        "Mysterious",
        "Tough",
        "Charming",
        "Heartful",
        "Shady",
        "Eerie",
        "Slippery",
    ];

    private static readonly BossChallenge[] Bosses =
    [
        new(1009023, "Cap'n Crash", "⑨", 1100),
        new(1010023, "Meganyan", "⑩", 1200),
        new(1011028, "Arachnus", "⑪", 1300),
        new(1012013, "Kin", "⑫", 1400),
        new(1012032, "Dame Dedtime", "⑬", 1500),
        new(1013023, "Junkernaut", "⑭", 1600),
        new(1014023, "Supermanager", "⑮", 1700),
        new(1015028, "Yopple-Bot", "⑯", 1800),
    ];

    public static int GetFirstMissionId(int tribe) =>
        FirstMissionId + ((tribe - 1) * BossCount);

    public static int GetScoreAttackTarget(int missionId) =>
        500000 + ((missionId - 100045) * 20000);

    public static int GetMedalliumTarget(int missionId)
    {
        int index = missionId - FirstExtendedMedalliumMissionId;
        return index >= 0 && index < MedalliumMilestones.Length
            ? MedalliumMilestones[index].Target
            : 0;
    }

    public static int GetSupplementalYMoney(int missionId)
    {
        int index = missionId - FirstExtendedMedalliumMissionId;
        return index >= 0 && index < MedalliumMilestones.Length
            ? MedalliumMilestones[index].SupplementalYMoney
            : 0;
    }

    public static bool TryGetChallenge(
        int missionId,
        out int stageId,
        out int tribe)
    {
        int offset = missionId - FirstMissionId;
        if (offset < 0 || offset >= TribeNames.Length * BossCount)
        {
            stageId = 0;
            tribe = 0;
            return false;
        }

        tribe = (offset / BossCount) + 1;
        stageId = Bosses[offset % BossCount].StageId;
        return true;
    }

    public static void AppendToMissionConfig(List<SeriesCfgItem> seriesConfig)
    {
        AppendScoreAttackMissionConfig(seriesConfig);
        AppendMedalliumMissionConfig(seriesConfig);

        for (int tribe = 1; tribe <= TribeNames.Length; tribe++)
        {
            var series = seriesConfig.FirstOrDefault(
                item => item.SeriesID == 21 + tribe);
            if (series == null)
            {
                continue;
            }

            series.Missions ??= [];
            for (int bossIndex = 0; bossIndex < Bosses.Length; bossIndex++)
            {
                int missionId = GetFirstMissionId(tribe) + bossIndex;
                if (series.Missions.Any(item => item.MissionID == missionId))
                {
                    continue;
                }

                var boss = Bosses[bossIndex];
                series.Missions.Add(new MissionCfgItem
                {
                    MissionID = missionId,
                    MissionName =
                        $"{TribeNames[tribe - 1]} Yo-kai Challenge {boss.Ordinal}",
                    MissionType = MissionType.DefeatBossWithTribe,
                    Params = [tribe],
                });
            }
        }
    }

    private static void AppendMedalliumMissionConfig(
        List<SeriesCfgItem> seriesConfig)
    {
        var series = seriesConfig.FirstOrDefault(item => item.SeriesID == 8);
        if (series == null)
        {
            return;
        }

        series.Missions ??= [];
        for (int index = 0; index < MedalliumMilestones.Length; index++)
        {
            int missionId = FirstExtendedMedalliumMissionId + index;
            if (series.Missions.Any(item => item.MissionID == missionId))
            {
                continue;
            }

            int target = MedalliumMilestones[index].Target;
            series.Missions.Add(new MissionCfgItem
            {
                MissionID = missionId,
                MissionName = $"Add {target} Yo-kai to the Medallium",
                MissionType = MissionType.AddTotalYokaiToMedallium,
                Params = [target],
            });
        }
    }

    private static void AppendScoreAttackMissionConfig(
        List<SeriesCfgItem> seriesConfig)
    {
        var series = seriesConfig.FirstOrDefault(item => item.SeriesID == 1);
        if (series == null)
        {
            return;
        }

        series.Missions ??= [];
        for (int missionId = FirstExtendedScoreAttackMissionId;
             missionId <= LastExtendedScoreAttackMissionId;
             missionId++)
        {
            if (series.Missions.Any(item => item.MissionID == missionId))
            {
                continue;
            }

            int target = GetScoreAttackTarget(missionId);
            series.Missions.Add(new MissionCfgItem
            {
                MissionID = missionId,
                MissionName =
                    $"Score {target.ToString("N0", CultureInfo.InvariantCulture)} in Score Attack",
                MissionType = MissionType.TotalScoreInScoreAttack,
                Params = [target],
            });
        }
    }

    public static void AppendToMasterCache(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        const string tableName = "ywp_mst_mission";
        if (!gamedataCache.TryGetValue(tableName, out string? rawJson))
        {
            return;
        }

        var json = JsonConvert.DeserializeObject<Dictionary<string, string>>(
            rawJson);
        if (json == null ||
            !json.TryGetValue("tableData", out string? tableData))
        {
            return;
        }

        var tableRows = tableData
            .Split('*', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        var existingMissionIds = tableRows
            .Select(row => row.Split('|')[0])
            .ToHashSet(StringComparer.Ordinal);
        string[] missingRows = BuildMasterRows()
            .Where(row => !existingMissionIds.Contains(row.Split('|')[0]))
            .ToArray();
        if (missingRows.Length == 0)
        {
            return;
        }

        tableRows.AddRange(missingRows);
        tableRows = tableRows
            .OrderBy(row => int.Parse(row.Split('|')[0]))
            .ToList();
        json["tableData"] = string.Join('*', tableRows);
        if (json.TryGetValue("version", out string? missionPayloadVersion) &&
            int.TryParse(missionPayloadVersion, out int parsedPayloadVersion))
        {
            // The version embedded in the table payload must match the newer
            // version advertised by ywp_mst_version_master. Otherwise the
            // client downloads the table but discards it as the old version.
            json["version"] = (parsedPayloadVersion +
                MissionMasterVersionOffset).ToString();
        }
        gamedataCache[tableName] = JsonConvert.SerializeObject(json);
        BumpMissionMasterVersion(gamedataCache);
    }

    private static void BumpMissionMasterVersion(
        ConcurrentDictionary<string, string> gamedataCache)
    {
        if (gamedataCache.TryGetValue(
                "mstVersionMaster",
                out string? masterVersion) &&
            int.TryParse(masterVersion, out int parsedMasterVersion))
        {
            gamedataCache["mstVersionMaster"] =
                (parsedMasterVersion + MissionMasterVersionOffset).ToString();
        }

        foreach (string versionTable in new[]
                 {
                     "ywp_mst_version_master",
                     "ywp_mst_version_master_unchecked",
                 })
        {
            if (!gamedataCache.TryGetValue(
                    versionTable,
                    out string? rawVersionJson))
            {
                continue;
            }

            var versionJson = JsonConvert.DeserializeObject<
                Dictionary<string, string>>(rawVersionJson);
            if (versionJson == null ||
                !versionJson.TryGetValue(
                    "tableData",
                    out string? rawVersionRows))
            {
                continue;
            }

            string[] rows = rawVersionRows.Split('*');
            for (int index = 0; index < rows.Length; index++)
            {
                string[] fields = rows[index].Split('|');
                if (fields.Length >= 2 &&
                    fields[0] == "ywp_mst_mission" &&
                    int.TryParse(fields[1], out int missionVersion))
                {
                    fields[1] = (missionVersion +
                        MissionMasterVersionOffset).ToString();
                    rows[index] = string.Join('|', fields);
                    break;
                }
            }

            versionJson["tableData"] = string.Join('*', rows);
            if (versionJson.TryGetValue(
                    "version",
                    out string? versionPayloadVersion) &&
                int.TryParse(
                    versionPayloadVersion,
                    out int parsedVersionPayload))
            {
                versionJson["version"] = (parsedVersionPayload +
                    MissionMasterVersionOffset).ToString();
            }
            gamedataCache[versionTable] =
                JsonConvert.SerializeObject(versionJson);
        }
    }

    private static IEnumerable<string> BuildMasterRows()
    {
        foreach (string row in BuildScoreAttackMasterRows())
        {
            yield return row;
        }

        foreach (string row in BuildMedalliumMasterRows())
        {
            yield return row;
        }

        for (int tribe = 1; tribe <= TribeNames.Length; tribe++)
        {
            string tribeName = TribeNames[tribe - 1];
            for (int bossIndex = 0; bossIndex < Bosses.Length; bossIndex++)
            {
                var boss = Bosses[bossIndex];
                int missionId = GetFirstMissionId(tribe) + bossIndex;
                string missionName =
                    $"{tribeName} Yo-kai Challenge {boss.Ordinal}";
                string description =
                    $"Defeat <R>{boss.BossName}</R> using only \n" +
                    $"<R>{tribeName}</R> Yo-kai.";

                yield return string.Join('|',
                    missionId,
                    1,
                    missionName,
                    description,
                    "",
                    "",
                    4,
                    0,
                    0,
                    0,
                    0,
                    (int)MissionType.DefeatBossWithTribe,
                    0,
                    0,
                    0,
                    $"{boss.Reward}y",
                    3,
                    0,
                    boss.Reward,
                    9);
            }
        }
    }

    private static IEnumerable<string> BuildMedalliumMasterRows()
    {
        for (int index = 0; index < MedalliumMilestones.Length; index++)
        {
            int missionId = FirstExtendedMedalliumMissionId + index;
            var milestone = MedalliumMilestones[index];

            yield return string.Join('|',
                missionId,
                1,
                $"Add {milestone.Target} Yo-kai to the Medallium",
                $"Add <R>{milestone.Target}</R> Yo-kai to your Medallium.",
                "",
                "",
                4,
                0,
                0,
                0,
                0,
                (int)MissionType.AddTotalYokaiToMedallium,
                0,
                0,
                0,
                milestone.RewardName,
                milestone.RewardType,
                milestone.RewardId,
                milestone.RewardAmount,
                0);
        }
    }

    private static IEnumerable<string> BuildScoreAttackMasterRows()
    {
        for (int missionId = FirstExtendedScoreAttackMissionId;
             missionId <= LastExtendedScoreAttackMissionId;
             missionId++)
        {
            int target = GetScoreAttackTarget(missionId);
            string formattedTarget = target.ToString(
                "N0",
                CultureInfo.InvariantCulture);
            int stepInCycle =
                (missionId - FirstExtendedScoreAttackMissionId) % 5;
            int rewardCycle =
                (missionId - FirstExtendedScoreAttackMissionId) / 5;

            string rewardName;
            int rewardType;
            int rewardId;
            int rewardAmount;
            switch (stepInCycle)
            {
                case 0:
                    rewardAmount = 1100 + (rewardCycle * 100);
                    rewardName = $"{rewardAmount}y";
                    rewardType = 3;
                    rewardId = 0;
                    break;
                case 1:
                    rewardName = "Five-Star Coin";
                    rewardType = 1;
                    rewardId = 25007;
                    rewardAmount = 1;
                    break;
                case 2:
                    rewardName = "Mega Exporb";
                    rewardType = 1;
                    rewardId = 20504;
                    rewardAmount = 1;
                    break;
                case 3:
                    rewardAmount = 1200 + (rewardCycle * 100);
                    rewardName = $"{rewardAmount}y";
                    rewardType = 3;
                    rewardId = 0;
                    break;
                default:
                    bool isFinalMission =
                        missionId == LastExtendedScoreAttackMissionId;
                    rewardName = isFinalMission
                        ? "Soul Secrets"
                        : "Mini Soul Secrets";
                    rewardType = 1;
                    rewardId = isFinalMission ? 20703 : 29002;
                    rewardAmount = 1;
                    break;
            }

            yield return string.Join('|',
                missionId,
                1,
                $"Score {formattedTarget} in Score Attack",
                $"Score <R>{formattedTarget}</R> or more in Score Attack.",
                "",
                "",
                1,
                0,
                0,
                0,
                0,
                (int)MissionType.TotalScoreInScoreAttack,
                0,
                0,
                0,
                rewardName,
                rewardType,
                rewardId,
                rewardAmount,
                0);
        }
    }
}
