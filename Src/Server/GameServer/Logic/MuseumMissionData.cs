using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Puniemu.Src.Server.GameServer.DataClasses;
using Puniemu.Src.Server.GameServer.DataClasses.Mission;
using Puniemu.Src.TableParser.DataClasses;
using Puniemu.Src.TableParser.Logic;
using System.Collections.Concurrent;

namespace Puniemu.Src.Server.GameServer.Logic;

public static class MuseumMissionData
{
    public const int NyanderthalMasteryId = 978001;
    public const int AllStarsMuseumId = 978002;
    public const int MasterVersion = 2055000663;
    public const int DinoDnaId = 20971;
    public const int SkillSecretId = 28001;
    public const int StarTarget = 48;
    private const long FirstStage = MuseumMapData.MapId * 1000 + 1;

    private static readonly Lazy<Dictionary<long, RarityType>> Ranks = new(() =>
        DataManager.Logic.DataManager.GameDataManager.GetMasterTable<YwpMstYoukai>("ywp_mst_youkai").Items
            .GroupBy(y => (long)y.YoukaiId).ToDictionary(g => g.Key, g => g.First().YoukaiRarity));

    public static bool IsMission(int id) => id is NyanderthalMasteryId or AllStarsMuseumId;

    public static void AppendToMasterCache(ConcurrentDictionary<string, string> cache)
    {
        const string key = "ywp_mst_mission";
        var table = JObject.Parse(cache[key]);
        var rows = table.Value<string>("tableData")!.Split('*', StringSplitOptions.RemoveEmptyEntries)
            .Where(row => !IsMission(int.Parse(row.Split('|', 2)[0])))
            .ToList();
        rows.Add(BuildRow(NyanderthalMasteryId, "Nyanderthal Mastery",
            "Defeat <R>Nyanderthal</R> using only <R>Rank B or lower</R> Yo-kai, without continuing.",
            MissionType.ClearStageWithRank, "Dino DNA", DinoDnaId));
        rows.Add(BuildRow(AllStarsMuseumId, "All Stars Museum",
            "Earn all <R>48 stars</R> in Gourd Pond Museum, including both hidden stages.",
            MissionType.CollectStarsInMap, "Skill Secret", SkillSecretId));
        table["tableData"] = string.Join('*', rows);
        cache[key] = table.ToString(Formatting.None);
    }

    private static string BuildRow(int id, string title, string description,
        MissionType type, string reward, int itemId) =>
        string.Join('|', id, 1, title, description, "", "", 1, 0, 0, 0, 0, (int)type,
            0, 0, 0, reward, (int)RewardType.Item, itemId, 1, 0);

    public static bool EnsureUserMissions(TableParser<YwpUserMission> missions)
    {
        bool changed = AddIfMissing(NyanderthalMasteryId, 1);
        return AddIfMissing(AllStarsMuseumId, StarTarget) || changed;

        bool AddIfMissing(int id, int target)
        {
            if (missions.Items.Any(m => m.MissionID == id)) return false;
            missions.Items.Add(new YwpUserMission
            {
                MissionID = id, SeqNo = 1000000 + id, IsAppear = 1,
                MissionParamTarget = target, NewStatus = MissionNewStatus.None,
            });
            return true;
        }
    }

    public static void UpdateMastery(TableParser<YwpUserMission> missions, long stageId, bool won,
        IReadOnlyList<long> teamAtStart, int continues)
    {
        if (stageId != MuseumMapData.FirstSecretStageId || !won || continues != 0 ||
            teamAtStart.Count is < 1 or > 5 || teamAtStart.Distinct().Count() != teamAtStart.Count)
            return;
        var mission = Active(missions, NyanderthalMasteryId);
        if (mission != null && teamAtStart.All(id =>
                Ranks.Value.GetValueOrDefault(id) is >= RarityType.RarityE and <= RarityType.RarityB))
            SetProgress(mission, 1);
    }

    public static void RefreshStars(TableParser<YwpUserMission> missions, TableParser<YwpUserStage> stages)
    {
        var mission = Active(missions, AllStarsMuseumId);
        if (mission == null) return;
        int stars = stages.Items
            .Where(s => s.StageId >= FirstStage && s.StageId <= MuseumMapData.SecondSecretStageId &&
                (s.StageStatus == 1 || s.NumClear > 0))
            .GroupBy(s => s.StageId)
            .Sum(g => (g.Any(s => s.Star1 > 0) ? 1 : 0) +
                (g.Any(s => s.Star2 > 0) ? 1 : 0) + (g.Any(s => s.Star3 > 0) ? 1 : 0));
        SetProgress(mission, stars);
    }

    private static YwpUserMission? Active(TableParser<YwpUserMission> missions, int id) =>
        missions.Items.FirstOrDefault(m => m.MissionID == id && m.IsAppear == 1 &&
            m.MissionCompleteStatus == MissionCompleteStatus.NotComplete);

    private static void SetProgress(YwpUserMission mission, int progress)
    {
        mission.MissionParamProgress = Math.Min(progress, mission.MissionParamTarget);
        if (mission.MissionParamProgress == mission.MissionParamTarget)
            mission.MissionCompleteStatus = MissionCompleteStatus.CompletePendingReward;
    }
}
