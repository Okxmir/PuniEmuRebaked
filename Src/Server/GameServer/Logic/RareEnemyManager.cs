using Newtonsoft.Json;
using Puniemu.Src.Server.GameServer.DataClasses;

namespace Puniemu.Src.Server.GameServer.Logic
{
    public class RareEnemyManager
    {
        private static List<RareEnemyEntry> _rareEnemies = null;

        private static void EnsureLoaded()
        {
            if (_rareEnemies == null)
                _rareEnemies = JsonConvert.DeserializeObject<List<RareEnemyEntry>>(
                    DataManager.Logic.DataManager.GameDataManager.GamedataCache["rare_enemy"]) ?? new();
        }

        private static IReadOnlyList<long> GetEnemyIds(RareEnemyEntry entry)
        {
            if (entry.RandomEnemyIDs != null && entry.RandomEnemyIDs.Length > 0)
            {
                var candidates = entry.RandomEnemyIDs.Where(x => x > 0).Distinct().ToArray();
                return candidates.Length > 0
                    ? new[] { candidates[Random.Shared.Next(candidates.Length)] }
                    : Array.Empty<long>();
            }

            if (entry.EnemyIDs != null && entry.EnemyIDs.Length > 0)
                return entry.EnemyIDs.Where(x => x > 0).Distinct().ToArray();

            return entry.EnemyID > 0 ? new[] { entry.EnemyID } : Array.Empty<long>();
        }

        private static bool Roll(RareEnemyEntry entry)
        {
            return entry.Rate > 0 &&
                Random.Shared.NextDouble() * 100d < Math.Min(entry.Rate, 100d);
        }

        // Returns an empty list when the stage has no rare encounter.
        public static IReadOnlyList<long> GetEncounter(int stageId)
        {
            EnsureLoaded();
            var mstStageItem = MasterStageData.StageItems.FirstOrDefault(x => x.StageId == stageId);
            if (mstStageItem == null || mstStageItem.BossFlag != 0)
                return Array.Empty<long>();

            // Stage-specific encounters have priority over map-wide encounters.
            var stageEntries = _rareEnemies.Where(x =>
                x.Scope == RareYokaiScope.StagesWide &&
                x.Params != null &&
                x.Params.Contains(stageId));

            foreach (var entry in stageEntries)
            {
                if (Roll(entry))
                    return GetEnemyIds(entry);
            }

            int mapId = stageId / 1000;
            var mapEntries = _rareEnemies.Where(x =>
                x.Scope == RareYokaiScope.MapsWide &&
                x.Params != null &&
                x.Params.Contains(mapId) &&
                (x.ExceptionParams == null || !x.ExceptionParams.Contains(stageId)) &&
                (!x.ExcludeHiddenStages || mstStageItem.StageType != 2));

            foreach (var entry in mapEntries)
            {
                if (Roll(entry))
                    return GetEnemyIds(entry);
            }

            return Array.Empty<long>();
        }
    }
}
