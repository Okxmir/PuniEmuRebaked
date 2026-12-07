using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Puniemu.Src.Server.GameServer.Logic.Scramble;

/// <summary>Advertise the missing native Christmas layout and event-specific Plunder artwork.</summary>
public static class ScrambleVisualResources
{
    public const int ResourceId = 9803001;
    public const int ResourceVersion = 2026103003;
    public const string PackageVersion = "4.0.7";
    public const string LayoutName = "e_map_ef_top_sodatsusen01.dat";
    public const string NativeGaugeSlot = "map_ui_graph01_1";
    public const string NativeRankingButtonSlot = "e045_map_btn_orb01_1";
    public const string ChristmasRankingButtonImage = "e013_map_btn_orb01.png";
    public const int PlunderStageResourceId = 9803002;
    public const int PlunderLabelResourceId = 9803003;
    public const int PlunderResourceVersion = 2026110101;
    public const string ChristmasPlunderStageImage = "e013_map_icon_stage_norukasoruka01.png";
    public const string ChristmasPlunderLabelImage = "e013_map_icon_sword_yokodori01.png";
    public const int DefenseRouteVersion = 2026120201;
    public const int ResourceMasterVersion = 2055000695;

    public static string Master(string source)
    {
        var table = JObject.Parse(source);
        var rows = (table.Value<string>("tableData") ?? throw new InvalidDataException("Missing resource manifest."))
            .Split('*', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('|')).ToList();
        AddResource(rows, ResourceId, LayoutName, ResourceVersion, "ChristmasScramble.MapLayout");
        // Steal_SP_BD already requests the Plunder artwork through
        // EventPrefixUtility. With prefix e013, absent Christmas aliases fall
        // back to the generic red/blue pedestal and English Capture badge.
        // Advertise the original US Plunder art under the two expected names;
        // normal Capture uses unprefixed images and remains untouched.
        AddResource(rows, PlunderStageResourceId, ChristmasPlunderStageImage, PlunderResourceVersion, "ChristmasScramble.PlunderStage");
        AddResource(rows, PlunderLabelResourceId, ChristmasPlunderLabelImage, PlunderResourceVersion, "ChristmasScramble.PlunderLabel");
        // Keep the original route identity. This revision only adds the
        // stage-22 flag anchor missing on the red team's shared route.
        AddResource(rows, 13932, "map_e_063.ez", DefenseRouteVersion, "ChristmasScramble.DefenseRoute", "map/");
        table["tableData"] = string.Join('*', rows.Select(r => string.Join('|', r)));
        table["version"] = Math.Max(ResourceMasterVersion, table.Value<int>("version"));
        return table.ToString(Formatting.None);
    }

    private static void AddResource(List<string[]> rows, int resourceId, string name, int version, string embeddedName,
        string directory = "image/map/")
    {
        string id = resourceId.ToString(CultureInfo.InvariantCulture);
        if (rows.Any(r => r.Length < 6 || (r[0] == id || r[1] == name) && (r[0] != id || r[1] != name)))
            throw new InvalidDataException("Christmas visual resource identity collision: " + name);
        using var asset = typeof(ScrambleVisualResources).Assembly.GetManifestResourceStream(embeddedName)
            ?? throw new InvalidDataException("Missing embedded Christmas visual: " + name);
        rows.RemoveAll(r => r[0] == id);
        rows.Add([id, name, directory, version.ToString(CultureInfo.InvariantCulture), "1", PackageVersion,
            asset.Length.ToString(CultureInfo.InvariantCulture)]);
    }
}
