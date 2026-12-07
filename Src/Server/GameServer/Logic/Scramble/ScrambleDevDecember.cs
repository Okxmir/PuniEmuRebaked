using System.Globalization;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Isolated, opt-in rehearsal. The normal Christmas run remains untouched.</summary>
public static class ScrambleDevDecember
{
    public const string Switch = "ScrambleChristmasDevFreshRun";
    public static bool IsEnabled { get; private set; }

    public static void Select(bool requested, bool dedicatedDev)
    {
        if (requested && !dedicatedDev) throw new InvalidOperationException("A fresh Scramble rehearsal is DEV-only.");
        IsEnabled = requested;
    }

    public static string StateDirectory(string root) => IsEnabled
        ? Path.Combine(root, "ScrambleState", "december-dev") : Path.Combine(root, "ScrambleState");

    public static bool NeedsMirrorInitialization(IReadOnlyDictionary<string, object?> tables) =>
        IsEnabled && !tables.ContainsKey(ScrambleSave.StorageTable);

    public static IReadOnlyDictionary<string, object?> PrepareAccountMirrors(IReadOnlyDictionary<string, object?> tables, ScrambleSave save)
    {
        if (!NeedsMirrorInitialization(tables)) return tables;
        var clean = tables.ToDictionary(p => p.Key, p => p.Value);
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        void Archive(string name, Func<long, bool> isScramble)
        {
            string packed = tables.TryGetValue(name, out var raw) && raw != null ? JToken.FromObject(raw).Value<string>() ?? "" : "";
            var old = new List<string>();
            var kept = new List<string>();
            foreach (string row in packed.Split('*', StringSplitOptions.RemoveEmptyEntries))
            {
                string id = row.Split('|', 2)[0];
                (long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && isScramble(parsed) ? old : kept).Add(row);
            }
            previous[name] = string.Join('*', old);
            clean[name] = string.Join('*', kept);
        }
        Archive("ywp_user_stage", id => id is >= 3901001 and <= 3915030);
        Archive("ywp_user_map", id => id is >= 3901 and <= 3915);
        Archive("ywp_user_event", id => id == ScrambleRoundTransition.EventId);
        save.DevPreviousEventRows = previous;
        return clean;
    }

    public static bool NeedsStoryReturn(IReadOnlyDictionary<string, object?> tables, ScrambleSave save)
    {
        if (!IsEnabled || !tables.TryGetValue("ywp_user_data", out var raw) || raw == null) return false;
        int stage = JToken.FromObject(raw).Value<int?>("nowStageId") ?? 0;
        int map = stage / 1000;
        if (!GlobalGlobuleEvent.Enabled && (GlobalGlobuleCatalog.IsStage(stage) || map == GlobalGlobuleCatalog.MapId)) return true;
        if (!ScrambleStageCatalog.IsMap(map)) return false;
        int round = (map - 3901) / 3 + 1, team = (map - 3901) % 3 + 1;
        return !save.Rounds.TryGetValue(round, out var progress) || progress.Team != team;
    }
}
